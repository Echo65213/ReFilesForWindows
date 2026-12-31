using static TimeBackup.Storage;

namespace TimeBackup;

public sealed partial class Engine
{
    // Use only names enumerated by NTFS for path construction, never paths from a manifest.
    bool MatchesStreams(string path,StreamPart[] actual,StreamPart[]? saved)
    {
        if(actual.Length!=(saved?.Length??0))return false;
        for(int i=0;i<actual.Length;i++){
            var part=actual[i];
            if(part.Name!=saved![i].Name||part.Length!=saved[i].Length)return false;
            using var source=File.OpenRead(path+":"+part.Name);
            if(Transfer(source,path,null)!=saved[i].Hash)return false;
        }
        return true;
    }

    void BackupStreams(string source,string dest,StreamPart[] parts,string target)
    {
        for(int i=0;i<parts.Length;i++){
            var part=parts[i];
            Space(target,part.Length);
            using var input=File.OpenRead(source+":"+part.Name);
            var path=dest+":"+part.Name;
            var hash=Transfer(input,source,path);
            using var check=File.OpenRead(path);
            if(input.Position!=part.Length||check.Length!=part.Length||Transfer(check,dest,null)!=hash)
                throw new IOException("附加数据流写入校验失败："+source+":"+part.Name);
            parts[i]=part with {Hash=hash};
            written+=part.Length;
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
