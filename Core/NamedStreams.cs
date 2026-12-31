using static TimeBackup.Storage;

namespace TimeBackup;

public sealed partial class Engine
{
    // Use only names enumerated by NTFS for path construction, never paths from a manifest.
    bool MatchesStreams(string readPath,string logicalPath,StreamPart[] actual,StreamPart[]? saved)
    {
        if(actual.Length!=(saved?.Length??0))return false;
        for(int i=0;i<actual.Length;i++){
            var part=actual[i];
            if(part.Name!=saved![i].Name||part.Length!=saved[i].Length)return false;
            FileStream source;
            try{source=new FileStream(readPath+":"+part.Name,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1,FileOptions.SequentialScan);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}
            using(source){
                if(Transfer(source,logicalPath,null,sourceInput:true)!=saved[i].Hash)return false;
            }
        }
        return true;
    }

    void BackupStreams(string readPath,string logicalPath,string dest,StreamPart[] parts,string target)
    {
        for(int i=0;i<parts.Length;i++){
            var part=parts[i];
            Space(target,part.Length);
            FileStream input;
            try{input=new FileStream(readPath+":"+part.Name,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1,FileOptions.SequentialScan);}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}
            using(input){
                var path=dest+":"+part.Name;
                var hash=Transfer(input,logicalPath,path,sourceInput:true);
                using var check=File.OpenRead(path);
                if(input.Position!=part.Length)
                    throw new SourceFileException("持续写入","备份期间附加数据流长度发生变化",retryable:true);
                if(check.Length!=part.Length||Transfer(check,dest,null)!=hash)
                    throw new IOException("附加数据流写入校验失败："+logicalPath+":"+part.Name);
                parts[i]=part with {Hash=hash};
                written+=part.Length;
            }
        }
    }

    void CheckOrCopyStreams(string file,string? to,StreamPart[]? saved)
    {
        var actual=Streams(file);
        if(actual.Length!=(saved?.Length??0))throw new IOException("历史文件附加数据流数量异常："+file);
        if(actual.Length==0)return;
        if(to!=null&&new DriveInfo(to[..3]).DriveFormat!="NTFS")
            throw new IOException("该文件包含附加数据流。请选择 NTFS 复制目标，以保留全部内容："+file);
        for(int i=0;i<actual.Length;i++){
            var part=actual[i];
            if(part.Name!=saved![i].Name||part.Length!=saved[i].Length)
                throw new IOException("附加数据流名称或长度不一致："+file);
            using var input=File.OpenRead(file+":"+part.Name);
            var output=to==null?null:to+":"+part.Name;
            if(Transfer(input,file,output)!=saved[i].Hash)
                throw new IOException("附加数据流校验失败："+file+":"+part.Name);
            if(output==null)continue;
            using var verify=File.OpenRead(output);
            if(Transfer(verify,to!,null)!=saved[i].Hash)throw new IOException("复制后附加数据流校验失败："+output);
        }
    }
}
