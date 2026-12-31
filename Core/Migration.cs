using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using static TimeBackup.Storage;

namespace TimeBackup;

public sealed partial class Engine
{
    public Plan Migrate(Plan current,string newTarget)
    {
        buffer=ArrayPool<byte>.Shared.Rent(BufferSize);
        try{return MigrateCore(current,newTarget);}
        finally{ArrayPool<byte>.Shared.Return(buffer);buffer=[];}
    }

    Plan MigrateCore(Plan current,string newTarget)
    {
        preference=current.Speed;
        CheckRepo(current);
        var dest=CheckDir(newTarget);
        if(new DriveInfo(dest[..3]).DriveFormat!="NTFS")
            throw new IOException(L10n.T("请选择 NTFS 备份盘","Please choose an NTFS drive for the new backup location"));
        if(Overlap(current.Target,dest)||Overlap(dest,Home)||current.Sources.Any(s=>Overlap(dest,s.Path)))
            throw new IOException(L10n.T("新备份位置不能与原备份目录、来源目录或程序配置目录重叠","New backup location cannot overlap the current repository, any source folder, or application settings"));
        if(Directory.EnumerateFileSystemEntries(dest).Any())
            throw new IOException(L10n.T("请新建一个专用的空文件夹作为迁移目标","Please select a dedicated empty folder as the migration target"));

        using var oldPin=Open(current.Target,true);
        using var oldGuard=WriterLock(current.Target);
        using var newPin=Open(dest,true);

        progress(L10n.T("正在检查原备份仓库…","Checking current backup repository…"));
        var oldVersionsDir=Path.Combine(current.Target,"versions");
        string[] snapIds=[];
        if(Directory.Exists(oldVersionsDir)){
            using(var oldCatalog=new DirectoryIndex(current.Target,true)){
                oldCatalog.Recover(current,token);
                oldCatalog.Collect(current);
            }
            snapIds=Directory.EnumerateDirectories(oldVersionsDir,"v3_*")
                .Where(x=>File.Exists(Path.Combine(x,"snapshot.json")))
                .Select(x=>Path.GetFileName(x))
                .Order(StringComparer.Ordinal)
                .ToArray();
        }

        // Gather all stored object files across ALL v3_* folders (including pruned snapshot dirs that still hold shared files).
        var objects=new List<(string SnapId,string Bucket,string GuidName,string OldPath,long Length)>();
        long totalBytes=0;
        if(Directory.Exists(oldVersionsDir)){
            foreach(var verDir in Directory.EnumerateDirectories(oldVersionsDir,"v3_*").Order(StringComparer.Ordinal)){
                token.ThrowIfCancellationRequested();
                var snapId=Path.GetFileName(verDir);
                var filesDir=Path.Combine(verDir,"files");
                if(!Directory.Exists(filesDir))continue;
                foreach(var bucketDir in Directory.EnumerateDirectories(filesDir)){
                    var bucket=Path.GetFileName(bucketDir);
                    foreach(var filePath in Directory.EnumerateFiles(bucketDir)){
                        token.ThrowIfCancellationRequested();
                        var fi=new FileInfo(filePath);
                        long len=fi.Length;
                        foreach(var st in Streams(filePath))len=checked(len+st.Length);
                        objects.Add((snapId,bucket,fi.Name,filePath,len));
                        totalBytes=checked(totalBytes+len);
                    }
                }
            }
        }

        // Verify destination disk has enough space (plus a 10% metadata cushion + reserve).
        var destDrive=new DriveInfo(dest[..3]);
        var reserve=Math.Clamp(destDrive.TotalSize/50,1L<<30,10L<<30);
        long needed=checked(totalBytes+Math.Max(64L<<20,totalBytes/20));
        if(destDrive.AvailableFreeSpace-needed<reserve)
            throw new IOException(L10n.T(
                $"目标磁盘空间不足：迁移约需 {needed/1073741824d:N2} GiB（含索引与安全余量）。",
                $"Insufficient space on destination drive: migration requires approximately {needed/1073741824d:N2} GiB (including index and safety margin)."));

        var newIdentity=DirId(dest);
        var newPlan=current with {Target=dest,Identity=newIdentity};
        bool committed=false;
        try{
            if(snapIds.Length>0){
                var newVersionsDir=Path.Combine(dest,"versions");
                Directory.CreateDirectory(newVersionsDir);
                var objectIdMap=new Dictionary<string,string>(objects.Count,StringComparer.Ordinal);
                long migratedBytes=0;

                // Phase 1: Copy all immutable object payloads + NTFS alternate data streams.
                foreach(var obj in objects){
                    token.ThrowIfCancellationRequested();
                    var targetBucket=Path.Combine(newVersionsDir,obj.SnapId,"files",obj.Bucket);
                    Directory.CreateDirectory(targetBucket);
                    var destFile=Path.Combine(targetBucket,obj.GuidName);
                    var streams=Streams(obj.OldPath);
                    DateTime modified;
                    using(var srcPin=Open(obj.OldPath,true)){
                        Stat(srcPin);
                        modified=File.GetLastWriteTimeUtc(srcPin);
                        using var input=new FileStream(obj.OldPath,FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.SequentialScan);
                        using var output=new FileStream(destFile,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.SequentialScan);
                        while(true){
                            long t0=Stopwatch.GetTimestamp();
                            int n=input.Read(buffer,0,BufferSize);
                            if(n<=0)break;
                            output.Write(buffer,0,n);
                            Measure(t0);
                            migratedBytes+=n;
                            Limit(obj.GuidName,n,migratedBytes,Math.Max(1,totalBytes));
                        }
                        output.Flush(true);
                    }
                    foreach(var st in streams){
                        token.ThrowIfCancellationRequested();
                        using var sIn=new FileStream(obj.OldPath+":"+st.Name,FileMode.Open,FileAccess.Read,FileShare.Read,1,FileOptions.SequentialScan);
                        using var sOut=new FileStream(destFile+":"+st.Name,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.SequentialScan);
                        while(true){
                            int n=sIn.Read(buffer,0,BufferSize);
                            if(n<=0)break;
                            sOut.Write(buffer,0,n);
                            migratedBytes+=n;
                            Limit(obj.GuidName,n,migratedBytes,Math.Max(1,totalBytes));
                        }
                        sOut.Flush(true);
                    }
                    File.SetLastWriteTimeUtc(destFile,modified);
                    File.SetAttributes(destFile,FileAttributes.ReadOnly);
                    using var created=Open(destFile);
                    objectIdMap[obj.SnapId+"."+obj.GuidName]=Stat(created).Id;
                }

                // Phase 2: Rewrite baseline/delta logs with new NTFS file IDs and updated hashes.
                progress(L10n.T("正在更新快照元数据…","Updating snapshot metadata…"));
                var baseMap=new Dictionary<string,(string Hash,long Bytes)>(StringComparer.Ordinal);
                Entry RewriteEntry(Entry e)
                {
                    if(e.Folder)return e;
                    if(!objectIdMap.TryGetValue(e.ObjectKey,out var newFileId))
                        throw new IOException(L10n.T("迁移时缺少历史文件对象：","Missing historical file object during migration: ")+e.ObjectKey);
                    return e with {Index=newFileId};
                }
                string RewriteDeltaFile(string srcFile,string dstFile)
                {
                    using(var fs=new FileStream(dstFile,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                    using(var writer=new StreamWriter(fs)){
                        foreach(var line in File.ReadLines(srcFile)){
                            token.ThrowIfCancellationRequested();
                            if(string.IsNullOrWhiteSpace(line))continue;
                            var delta=JsonSerializer.Deserialize<DirectoryIndex.Delta>(line)
                                ??throw new IOException(L10n.T("增量日志内容为空","Empty delta log record"));
                            var updated=delta.Item==null?delta:delta with {Item=RewriteEntry(delta.Item)};
                            writer.WriteLine(JsonSerializer.Serialize(updated));
                        }
                        writer.Flush();
                        fs.Flush(true);
                    }
                    using var f=File.OpenRead(dstFile);
                    return Convert.ToHexString(SHA256.HashData(f));
                }

                foreach(var snapId in snapIds){
                    token.ThrowIfCancellationRequested();
                    var oldSnapDir=Path.Combine(oldVersionsDir,snapId);
                    var newSnapDir=Path.Combine(newVersionsDir,snapId);
                    Directory.CreateDirectory(newSnapDir);
                    var oldSnap=Read<Snapshot>(Path.Combine(oldSnapDir,"snapshot.json"));

                    var oldBase=Path.Combine(oldSnapDir,"baseline.jsonl");
                    if(File.Exists(oldBase)){
                        var newBase=Path.Combine(newSnapDir,"baseline.jsonl");
                        var baseHash=RewriteDeltaFile(oldBase,newBase);
                        baseMap[snapId]=(baseHash,new FileInfo(newBase).Length);
                    }

                    var newRootHash=RewriteDeltaFile(Path.Combine(oldSnapDir,"changes.jsonl"),Path.Combine(newSnapDir,"changes.jsonl"));

                    var oldIssues=Path.Combine(oldSnapDir,"issues.jsonl");
                    if(File.Exists(oldIssues))File.Copy(oldIssues,Path.Combine(newSnapDir,"issues.jsonl"),false);

                    string baseHashVal=oldSnap.BaseHash;
                    long baseBytesVal=oldSnap.BaseBytes;
                    if(oldSnap.BaseId.Length>0&&baseMap.TryGetValue(oldSnap.BaseId,out var mappedBase)){
                        baseHashVal=mappedBase.Hash;
                        baseBytesVal=mappedBase.Bytes;
                    }

                    var updatedSnap=oldSnap with {
                        Plan=oldSnap.Plan with {Target=dest,Identity=newIdentity},
                        RootHash=newRootHash,
                        BaseHash=baseHashVal,
                        BaseBytes=baseBytesVal
                    };
                    Save(Path.Combine(newSnapDir,"snapshot.json"),updatedSnap);
                }
            }

            // Phase 3: Write repository identity marker and rebuild SQLite catalog at destination.
            progress(L10n.T("正在重建新位置 SQLite 索引…","Rebuilding SQLite index at destination…"));
            var marker=Path.Combine(dest,"repository.json");
            using(var mf=new FileStream(marker,FileMode.CreateNew)){
                JsonSerializer.Serialize(mf,newIdentity);
                mf.Flush(true);
            }
            if(snapIds.Length>0){
                using var newCatalog=new DirectoryIndex(dest,true);
                newCatalog.Recover(newPlan,token);
            }
            committed=true;
            return newPlan;
        }finally{
            if(!committed){
                // Clean up partially written files in destination folder without touching the original repo.
                try{
                    foreach(var entry in Directory.EnumerateFileSystemEntries(dest))
                        TemporaryTree.Remove(entry);
                }catch{}
            }
        }
    }
}
