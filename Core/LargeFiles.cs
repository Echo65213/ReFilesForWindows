using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using static TimeBackup.Storage;

namespace TimeBackup;

public sealed partial class Engine
{
    const long Block=64L<<20;
    sealed record Checkpoint(string Source,string Data,long Size,long Position,string Digest);
    readonly List<string> finished=[];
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
        cachePath=cache;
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

    string? cachePath;
    void FinishCache()
    {
        if(cachePath==null)return;
        try{
            using var pin=Open(CheckDir(cachePath),true);
            foreach(var key in finished){
                TemporaryTree.Remove(Path.Combine(cachePath,key+".data"));
                File.Delete(Path.Combine(cachePath,key+".json.bak"));
                File.Delete(Path.Combine(cachePath,key+".json"));
            }
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
            AddWarning(L10n.T("快照已提交，续传缓存未完全清理：","Snapshot committed; resume cache could not be fully cleared: ")+ex.Message);
        }
    }
    void AddWarning(string warning)
    {
        CacheWarning=CacheWarning==null?warning:CacheWarning+Environment.NewLine+warning;
    }

    public string? CacheWarning {get;private set;}
}
