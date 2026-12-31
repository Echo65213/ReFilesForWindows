using static TimeBackup.Storage;

namespace TimeBackup;

public sealed partial class Engine
{
    internal static string PreviewRoot=>Path.Combine(Path.GetTempPath(),"ReFilesForWindows-Preview");

    public string PreparePreview(Plan plan,Snapshot snapshot,string[] parts,Entry item)
    {
        if(item.Folder)throw new IOException(L10n.T("请选择单个文件","Select a single file"));
        var name=Name(item.Name);
        var root=CheckDir(Directory.CreateDirectory(PreviewRoot).FullName);
        using var pin=Open(root,true);
        var folder=Path.Combine(root,Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try{
            var result=Export(plan,snapshot,parts,[item],folder);
            if(result.Done!=1)throw new IOException(L10n.T("无法创建临时副本","Unable to create temporary copy"));
            var file=Path.Combine(folder,name);
            File.SetAttributes(file,File.GetAttributes(file)|FileAttributes.ReadOnly);
            // Store the NTFS identity in the directory name so cleanup can ignore unrelated files.
            var ready=folder+"-"+DirId(file);
            Directory.Move(folder,ready);
            return Path.Combine(ready,name);
        }catch{
            try{
                var file=Path.Combine(folder,name);
                if(File.Exists(file))TemporaryTree.Remove(file);
                Directory.Delete(folder,false);
            }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
            throw;
        }
    }

    // Applications can reuse an existing process, so process exit does not indicate document lifetime.
    public static void CleanPreviews()=>CleanPreviews(PreviewRoot,DateTime.UtcNow.AddDays(-1));

    internal static void CleanPreviews(string location,DateTime cutoff)
    {
        if(!Directory.Exists(location))return;
        try{
            var root=CheckDir(location);
            using var pin=Open(root,true);
            foreach(var folder in new DirectoryInfo(root).EnumerateDirectories()){
                if(folder.Name.Length<34||folder.Name[32]!='-'||!Guid.TryParseExact(folder.Name[..32],"N",out _)||
                   folder.CreationTimeUtc>cutoff||
                   folder.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                try{
                    using(var held=Open(folder.FullName,true)){
                        Stat(held);
                        foreach(var file in folder.EnumerateFiles()){
                            if(!file.Attributes.HasFlag(FileAttributes.ReadOnly)||file.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                            if(DirId(file.FullName)!=folder.Name[33..])continue;
                            TemporaryTree.Remove(file.FullName);
                            break;
                        }
                    }
                    Directory.Delete(folder.FullName,false);
                }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
            }
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
    }
}
