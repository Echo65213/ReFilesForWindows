using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace TimeBackup;

// Only used for unique, freshly allocated staging paths. Never clear shared read-only attributes.
internal sealed class TemporaryTree(string parent) : IDisposable
{
    public string Location {get;}=Path.Combine(parent,".timebackup-"+Guid.NewGuid().ToString("N")+".partial");
    bool published;
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle handle,int type,ref uint flags,uint size);
    public void Publish(string path,bool folder)
    {
        // Indexers may briefly hold a handle without FILE_SHARE_DELETE after a write.
        // Retry only sharing/access errors. Never replace an existing destination.
        for(int attempt=0;;attempt++){
            try{
                if(folder)Directory.Move(Location,path);else File.Move(Location,path);
                published=true;
                return;
            }catch(Exception ex) when(attempt<5 && ex is IOException or UnauthorizedAccessException &&
                (ex.HResult & 0xffff) is 5 or 32 or 33 && !Directory.Exists(path) && !File.Exists(path)){
                Thread.Sleep(100<<attempt);
            }
        }
    }
    public void Dispose()
    {
        if(!published&&(Directory.Exists(Location)||File.Exists(Location)))Remove(Location);
    }
    internal static void Remove(string path,string? expectedFileId=null)
    {
        var attributes=File.GetAttributes(path);
        if(attributes.HasFlag(FileAttributes.ReparsePoint)||expectedFileId!=null&&attributes.HasFlag(FileAttributes.Directory))
            throw new IOException(L10n.T("临时路径发生变化，已停止清理：","Temporary path changed unexpectedly; cleanup aborted: ")+path);
        if(attributes.HasFlag(FileAttributes.Directory)){
            using(var h=Storage.Open(path,true)){
                Storage.Stat(h);
                foreach(var child in Directory.EnumerateFileSystemEntries(path))Remove(child);
            }
            Directory.Delete(path,false);
        }else{
            using var f=CreateFileW(Storage.NativePath(path),0x10000|128,7,IntPtr.Zero,3,0x00200000,IntPtr.Zero);
            if(!f.IsInvalid&&expectedFileId!=null&&Storage.Stat(f).Id!=expectedFileId)
                throw new IOException(L10n.T("临时文件身份发生变化，已停止清理：","Temporary file identity changed; cleanup aborted: ")+path);
            uint flags=1|2|16;
            if(!f.IsInvalid&&SetFileInformationByHandle(f,21,ref flags,4))return;
            int error=Marshal.GetLastWin32Error();
            if(!f.IsInvalid&&error is (1 or 50 or 87)&&!attributes.HasFlag(FileAttributes.ReadOnly)){
                // Older file systems support FileDispositionInfo without POSIX flags.
                uint delete=1;
                if(SetFileInformationByHandle(f,4,ref delete,4))return;
                error=Marshal.GetLastWin32Error();
            }
            throw new IOException(L10n.T($"临时文件清理失败 ({error})：{path}",$"Failed to remove temporary file ({error}): {path}"));
        }
    }
}
