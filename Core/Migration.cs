using System.Buffers;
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
        using var source=new DirectoryIndex(current.Target,true);
        source.Recover(current,token);
        var inventory=source.Inventory();
        var drive=new DriveInfo(dest[..3]);
        var reserve=Math.Clamp(drive.TotalSize/50,1L<<30,10L<<30);
        if(drive.AvailableFreeSpace-reserve<inventory.Bytes+Math.Max(64L<<20,inventory.Bytes/20))
            throw new IOException(L10n.T("目标磁盘空间不足","Insufficient destination space"));

        var next=current with {Target=dest,Identity=DirId(dest)};
        using var stage=new TemporaryTree(dest);
        Directory.CreateDirectory(stage.Location);
        var staged=next with {Target=stage.Location};
        using var guard=WriterLock(stage.Location);
        var latest=source.History(0).FirstOrDefault();
        long transferred=0;
        var verifiedObjects=new List<(string ObjectKey,long Change)>();
        string baseHash="";
        long baseBytes=0;
        if(latest!=null&&latest.BaseId.Length>0){
            var dir=CheckDir(Root(current,latest.BaseId));
            string newDir=Directory.CreateDirectory(Root(staged,latest.BaseId)).FullName;
            baseHash=Rewrite(dir,newDir,"baseline.jsonl",latest.BaseHash);
            baseBytes=new FileInfo(Path.Combine(newDir,"baseline.jsonl")).Length;
        }
        foreach(var snap in source.History(0)){
            Limit(snap.Id);
            string dir=CheckDir(Root(current,snap.Id));
            var header=Read<Snapshot>(Path.Combine(dir,"snapshot.json"));
            if(JsonSerializer.Serialize(header)!=JsonSerializer.Serialize(snap))
                throw new IOException(L10n.T("快照头与索引不一致：","Snapshot header differs from index: ")+snap.Id);
            var newDir=Directory.CreateDirectory(Root(staged,snap.Id)).FullName;
            var hash=Rewrite(dir,newDir,"changes.jsonl",snap.RootHash);
            if(snap.IssuesHash.Length>0){
                string issues=Path.Combine(dir,"issues.jsonl");
                using var held=Open(issues,true);
                Stat(held);
                using var srcIssues=File.OpenRead(issues);
                string dstIssues=Path.Combine(newDir,"issues.jsonl");
                if(Transfer(srcIssues,"issues.jsonl",dstIssues)!=snap.IssuesHash)
                    throw new IOException(L10n.T("异常明细日志校验失败：","Issue log checksum mismatch: ")+issues);
            }
            bool usesBase=baseHash.Length>0&&snap.BaseId==latest!.BaseId;
            Save(Path.Combine(newDir,"snapshot.json"),snap with {
                Plan=snap.Plan with {Target=dest,Identity=next.Identity}, RootHash=hash,
                BaseHash=usesBase?baseHash:snap.BaseHash,BaseBytes=usesBase?baseBytes:snap.BaseBytes
            });
        }

        progress(L10n.T("正在重建并核对新索引…","Rebuilding and checking the destination index…"));
        using(var rebuilt=new DirectoryIndex(stage.Location,true,next.Identity)){
            rebuilt.Recover(staged,token);
            if(rebuilt.Inventory()!=inventory)
                throw new IOException(L10n.T("迁移前后索引统计不一致","Repository inventory mismatch after migration"));
            rebuilt.RecordVerifiedBatch(verifiedObjects);
        }
        Save(Path.Combine(stage.Location,"repository.json"),next.Identity);
        Limit(L10n.T("正在完成迁移","Finishing migration"));
        guard.Dispose();
        // Publish without replacing any concurrent arrivals. Move only our own directories back on failure.
        var moved=new Stack<(string Path,string Original,string Id)>();
        try{
            foreach(var name in new[]{"versions","database"}){
                var from=Path.Combine(stage.Location,name);
                var to=Path.Combine(dest,name);
                var id=DirId(from);
                Directory.Move(from,to);
                moved.Push((to,from,id));
            }
            File.Move(Path.Combine(stage.Location,"repository.json"),Path.Combine(dest,"repository.json"));
        }catch{
            foreach(var item in moved)
                if(Directory.Exists(item.Path)&&DirId(item.Path)==item.Id)Directory.Move(item.Path,item.Original);
            throw;
        }
        return next;

        string Rewrite(string dir,string newDir,string name,string expected)
        {
            var path=Path.Combine(dir,name);
            using var pin=Open(path,true);
            Stat(pin);
            using var input=File.OpenRead(path);
            if(Transfer(input,name,null)!=expected)
                throw new IOException(L10n.T("原始日志校验失败：","Source log checksum mismatch: ")+path);
            input.Position=0;
            using var reader=new StreamReader(input);
            using var file=new FileStream(Path.Combine(newDir,name),FileMode.CreateNew,FileAccess.ReadWrite);
            using(var writer=new StreamWriter(file,leaveOpen:true)){
                while(reader.ReadLine() is string line){
                    token.ThrowIfCancellationRequested();
                    var change=JsonSerializer.Deserialize<DirectoryIndex.Delta>(line)
                        ??throw new IOException(L10n.T("无效的增量记录","Invalid delta record"));
                    if(change.Item is {Folder:false} entry)change=change with {Item=CopyObject(entry)};
                    writer.WriteLine(JsonSerializer.Serialize(change));
                }
            }
            file.Flush(true);
            file.Position=0;
            return Transfer(file,name,null);
        }

        Entry CopyObject(Entry entry)
        {
            Limit(entry.Name,0,transferred,inventory.Bytes);
            string original=ObjectFile(current.Target,entry);
            CheckDir(Path.GetDirectoryName(original)!);
            using var pin=Open(original,true);
            if(Stat(pin).Id!=entry.Index)throw new IOException(L10n.T("历史对象身份异常：","Object identity mismatch: ")+original);
            string copy=ObjectFile(stage.Location,entry);
            Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
            using(var input=File.OpenRead(original)){
                if(input.Length!=entry.Length||Transfer(input,entry.Name,copy)!=entry.Hash)
                    throw new IOException(L10n.T("原文件校验失败：","Source checksum mismatch: ")+original);
            }
            CheckOrCopyStreams(original,copy,entry.Streams);
            using(var check=File.OpenRead(copy)){
                if(check.Length!=entry.Length||Transfer(check,entry.Name,null)!=entry.Hash)
                    throw new IOException(L10n.T("目标文件校验失败：","Destination checksum mismatch: ")+copy);
            }
            File.SetLastWriteTimeUtc(copy,entry.Modified);
            File.SetAttributes(copy,FileAttributes.ReadOnly);
            using var copiedHandle=Open(copy);
            var copiedStat=Stat(copiedHandle);
            if(entry.Length>65536&&entry.ObjectKey.Length>0)verifiedObjects.Add((entry.ObjectKey,copiedStat.Change));
            transferred+=entry.Length+(entry.Streams?.Sum(x=>x.Length)??0);
            return entry with {Index=copiedStat.Id};
        }
    }
}
