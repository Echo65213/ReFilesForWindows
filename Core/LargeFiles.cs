using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using static TimeBackup.Storage;

namespace TimeBackup;

public sealed partial class Engine
{
    const long Block=64L<<20;
    sealed record Checkpoint(string Source,string Data,long Size,long Position,string Digest);
    DriveInfo? drive;
    long checkedAt=-5000,checkedBytes=-Block;

    void Space(string target,long bytes)
    {
        if(bytes<Block && written-checkedBytes<Block && timer.ElapsedMilliseconds-checkedAt<5000)return;
        drive??=new DriveInfo(target[..3]);
        var reserve=Math.Clamp(drive.TotalSize/50,1L<<30,10L<<30);
        if(drive.AvailableFreeSpace-bytes<reserve)throw new IOException(L10n.T("空间不足，已保留安全余量。请释放空间后重试","Insufficient disk space (safety margin reserved). Free up space and retry."));
        checkedAt=timer.ElapsedMilliseconds;checkedBytes=written;
    }

    (string Hash,string? ResumeKey) CopySource(FileStream input,string readPath,string logicalPath,string dest,string identity,string target,StreamPart[] streams)
    {
        long length;
        try{length=input.Length;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}
        if(length<Block){
            Space(target,length);
            var hash=Transfer(input,logicalPath,dest,sourceInput:true);
            BackupStreams(readPath,logicalPath,dest,streams,target);
            written+=length;
            return (hash,null);
        }

        // The cache is never part of the visible timeline. A checkpoint is durable only
        // after the corresponding bytes are flushed. Rehash the prefix before reusing it.
        var cache=CheckDir(Directory.CreateDirectory(Path.Combine(target,".resume")).FullName);
        using var pin=Open(cache,true);
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(logicalPath)));
        var data=Path.Combine(cache,key+".data");
        var meta=Path.Combine(cache,key+".json");
        Checkpoint? state=null;
        if(File.Exists(meta)){
            using var held=Open(meta,true);
            Stat(held);
            try{
                if(new FileInfo(meta).Length<=4*1024*1024)
                    state=System.Text.Json.JsonSerializer.Deserialize<Checkpoint>(File.ReadAllBytes(meta));
            }
            catch(System.Text.Json.JsonException){state=null;}
        }
        if(File.Exists(data)){
            using var h=Open(data);
            var stat=Stat(h);
            if(state==null||stat.Id!=state.Data){
                // Never truncate a file whose ownership cannot be confirmed.
                h.Dispose();
                File.Move(data,data+"."+Guid.NewGuid().ToString("N")+".orphan");
                CacheWarning??=L10n.T("已隔离无效断点并重新备份：","Invalid checkpoint isolated, file restarted: ")+logicalPath;
                state=null;
            }else if(stat.Links>1||state.Source!=identity||state.Size!=length||Streams(data).Length>0){
                h.Dispose();
                TemporaryTree.Remove(data);
                state=null;
            }
        }else state=null;

        using var hashState=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var name=Path.GetFileName(logicalPath);
        string digest;
        if(state!=null&&File.GetAttributes(data).HasFlag(FileAttributes.ReadOnly))
            File.SetAttributes(data,FileAttributes.Normal);
        using(var output=new FileStream(data,state==null?FileMode.CreateNew:FileMode.Open,FileAccess.ReadWrite,FileShare.None,1,FileOptions.SequentialScan)){
            var fileId=Stat(output.SafeFileHandle);
            if(fileId.Links!=1||state!=null&&fileId.Id!=state.Data)throw new IOException(L10n.T("缓存文件被替换","Resume cache file was replaced"));
            var offset=state?.Position??0;
            if(offset<0||offset>length||offset>output.Length)offset=0;
            while(output.Position<offset){
                int n=output.Read(buffer,0,(int)Math.Min(BufferSize,offset-output.Position));
                if(n==0)throw new EndOfStreamException();
                hashState.AppendData(buffer,0,n);
                Limit(L10n.T("校验断点 ","Verifying checkpoint ")+name,n,output.Position,offset);
            }
            if(offset>0&&Convert.ToHexString(hashState.GetCurrentHash())!=state!.Digest){
                offset=0;
                hashState.GetHashAndReset();
            }
            output.SetLength(offset);
            output.Position=offset;
            try{input.Position=offset;}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}
            ResumedBytes+=offset;
            void Commit(){
                output.Flush(true);
                Save(meta,new Checkpoint(identity,fileId.Id,length,output.Position,Convert.ToHexString(hashState.GetCurrentHash())));
            }
            if(offset==0)Commit();
            Space(target,length-offset);
            long checkpoint=offset;
            while(input.Position<length){
                long time=Stopwatch.GetTimestamp();
                int n;
                try{n=input.Read(buffer,0,(int)Math.Min(BufferSize,length-input.Position));}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}
                if(n==0)throw new SourceFileException("持续写入",L10n.T("备份期间源文件缩短：","Source file shrank during backup: ")+name,retryable:true);
                output.Write(buffer,0,n);
                Measure(time);
                hashState.AppendData(buffer,0,n);
                written+=n;
                if(input.Position-checkpoint>=Block||input.Position==length){
                    Commit();
                    checkpoint=input.Position;
                    Space(target,0);
                }
                Limit(name,n,input.Position,length);
            }
            digest=Convert.ToHexString(hashState.GetHashAndReset());
        }
        BackupStreams(readPath,logicalPath,data,streams,target);
        DateTime modified;
        try{modified=File.GetLastWriteTimeUtc(input.SafeFileHandle);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}
        File.SetLastWriteTimeUtc(data,modified);
        File.SetAttributes(data,FileAttributes.ReadOnly);
        Link(dest,data);
        return (digest,key);
    }

    void DiscardResumeCache(string target,string logicalPath)
    {
        try{
            var cache=Path.Combine(target,".resume");
            if(!Directory.Exists(cache))return;
            using var pin=Open(CheckDir(cache),true);
            var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(logicalPath)));
            var data=Path.Combine(cache,key+".data");
            if(File.Exists(data))TemporaryTree.Remove(data);
            File.Delete(Path.Combine(cache,key+".json.bak"));
            File.Delete(Path.Combine(cache,key+".json"));
        }catch{}
    }

    static bool IsStagingMetaFile(string leaf)=>
        leaf is "changes.jsonl" or "snapshot.json" or "snapshot.json.bak" or "baseline.jsonl" or "issues.jsonl"||
        (leaf.StartsWith("snapshot.json.",StringComparison.Ordinal)&&leaf.Length==14+32&&Guid.TryParseExact(leaf.AsSpan(14,32),"N",out _));

    // Called under the repository writer lock, after replay and before retiring objects.
    void CleanInterruptedBackup(string target,string staging)
    {
        void Warn(Exception ex)=>AddWarning(L10n.T("上次备份的临时文件尚未清理：","Previous backup cleanup pending: ")+ex.Message);
        try{
            using var stagingPin=Open(staging,true);
            foreach(var dir in Directory.EnumerateDirectories(staging,".timebackup-*.partial")){
                WaitIfPaused();
                var name=Path.GetFileName(dir);
                if(name.Length!=12+32+8||!Guid.TryParseExact(name.AsSpan(12,32),"N",out _))continue;
                try{
                    using(var pin=Open(CheckDir(dir),true)){
                        // Only remove the known backup layout. Never descend into unknown trees.
                        foreach(var path in Directory.EnumerateFileSystemEntries(dir)){
                            WaitIfPaused();
                            var leaf=Path.GetFileName(path);
                            if(leaf=="files"){
                                using var filesPin=Open(CheckDir(path),true);
                                foreach(var bucket in Directory.EnumerateFileSystemEntries(path)){
                                    var prefix=Path.GetFileName(bucket);
                                    if(prefix.Length!=2||!prefix.All(Uri.IsHexDigit))continue;
                                    using(var bucketPin=Open(CheckDir(bucket),true)){
                                        foreach(var body in Directory.EnumerateFiles(bucket)){
                                            WaitIfPaused();
                                            var id=Path.GetFileName(body);
                                            if(id.StartsWith(prefix,StringComparison.Ordinal)&&Guid.TryParseExact(id,"N",out _))
                                                TemporaryTree.Remove(body,DirId(body));
                                        }
                                    }
                                    Directory.Delete(bucket,false);
                                }
                            }else if(IsStagingMetaFile(leaf)){
                                TemporaryTree.Remove(path,DirId(path));
                            }
                        }
                        var files=Path.Combine(dir,"files");
                        if(Directory.Exists(files))Directory.Delete(files,false);
                    }
                    Directory.Delete(dir,false);
                }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Warn(ex);}
            }
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Warn(ex);}

        var cache=Path.Combine(target,".resume");
        if(!Directory.Exists(cache))return;
        try{
            using var pin=Open(CheckDir(cache),true);
            foreach(var meta in Directory.EnumerateFiles(cache,"*.json")){
                WaitIfPaused();
                var key=Path.GetFileNameWithoutExtension(meta);
                if(key.Length!=64||!key.All(Uri.IsHexDigit))continue;
                try{
                    var state=Read<Checkpoint>(meta);
                    var data=Path.Combine(cache,key+".data");
                    if(state.Position!=state.Size||!File.Exists(data))continue;
                    using var held=OpenReadAllowDelete(data);
                    var info=Stat(held);
                    if(info.Id!=state.Data||info.Links<2||!File.GetAttributes(data).HasFlag(FileAttributes.ReadOnly))continue;
                    TemporaryTree.Remove(data,state.Data);
                    File.Delete(meta+".bak");
                    File.Delete(meta);
                }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException){Warn(ex);}
            }
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){Warn(ex);}
    }

    void FinishCache(DirectoryIndex catalog,string target,List<(string Key,Entry Item)> finished)
    {
        if(finished.Count==0)return;
        var refreshed=new List<(string ObjectKey,long Change)>(finished.Count);
        try{
            var cache=CheckDir(Path.Combine(target,".resume"));
            using var pin=Open(cache,true);
            foreach(var (key,item) in finished)try{
                SafeFileHandle? held=null;
                bool verified=false;
                try{
                    // Pin the published link against writes while removing the other link.
                    // Only advance a stamp that still matches the last full verification.
                    held=OpenReadAllowDelete(ObjectFile(target,item));
                    var before=Stat(held);
                    verified=before.Id==item.Index&&before.Links==2&&catalog.IsVerified(item,before.Change);
                }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                    // Cleanup can still proceed. The next reuse will check the object.
                }
                using(held){
                    TemporaryTree.Remove(Path.Combine(cache,key+".data"),expectedFileId:item.Index);
                    if(verified){
                        var after=Stat(held!);
                        if(after.Id==item.Index&&after.Links==1)
                            refreshed.Add((item.ObjectKey,after.Change));
                    }
                }
                File.Delete(Path.Combine(cache,key+".json.bak"));
                File.Delete(Path.Combine(cache,key+".json"));
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
                AddWarning(L10n.T("快照已提交，续传缓存未完全清理：","Snapshot committed; resume cache could not be fully cleared: ")+ex.Message);
            }
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
            AddWarning(L10n.T("快照已提交，续传缓存未完全清理：","Snapshot committed; resume cache could not be fully cleared: ")+ex.Message);
        }
        try{catalog.RecordVerifiedBatch(refreshed);}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
            AddWarning(L10n.T("快照已提交，部分大文件将在下次复用时重新校验：","Snapshot committed; some large files will be verified again on reuse: ")+ex.Message);
        }
    }
    void AddWarning(string warning)
    {
        CacheWarning=CacheWarning==null?warning:CacheWarning+Environment.NewLine+warning;
    }

    public string? CacheWarning {get;private set;}
}
