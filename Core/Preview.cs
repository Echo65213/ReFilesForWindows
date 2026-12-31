using static TimeBackup.Storage;

namespace TimeBackup;

public sealed partial class Engine
{
    internal static string PreviewRoot=>Path.Combine(Path.GetTempPath(),"ReFilesForWindows-Preview");

    public static bool IsBlockedPreviewExtension(string fileName)=>
        Path.GetExtension(fileName).ToLowerInvariant() is
            ".exe" or ".cmd" or ".bat" or ".com" or ".msi" or ".msp" or ".scr" or ".cpl" or ".hta" or
            ".lnk" or ".url" or ".ps1" or ".reg" or ".vbs" or ".vbe" or ".vb" or ".js" or ".jse" or
            ".wsf" or ".wsh" or ".ws" or ".msc" or ".pif" or ".jar" or ".chm" or ".scf" or ".inf" or
            ".appref-ms" or ".msh" or ".msh1" or ".msh2" or ".mshxml" or ".msh1xml" or ".msh2xml" or
            ".iso" or ".img" or ".vhd" or ".vhdx" or ".appx" or ".msix" or ".msixbundle";

    public string PreparePreview(Plan plan,Snapshot snapshot,string[] parts,Entry item)
    {
        if(item.Folder)throw new IOException(L10n.T("请选择单个文件","Select a single file"));
        var name=Name(item.Name);
        var root=CheckDir(ExpandLongPath(Directory.CreateDirectory(PreviewRoot).FullName));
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

    public static void DiscardPreview(string previewFile)=>DiscardPreview(previewFile,PreviewRoot);

    internal static void DiscardPreview(string previewFile,string location)
    {
        if(string.IsNullOrWhiteSpace(previewFile)||!Directory.Exists(location))return;
        try{
            var root=CheckDir(ExpandLongPath(location));
            using var pin=Open(root,true);
            var folderPath=Path.GetDirectoryName(ExpandLongPath(previewFile));
            if(string.IsNullOrEmpty(folderPath))return;
            var folder=new DirectoryInfo(folderPath);
            if(!string.Equals(Path.GetDirectoryName(folder.FullName),root,StringComparison.OrdinalIgnoreCase))return;
            if(folder.Name.Length<34||folder.Name[32]!='-'||!Guid.TryParseExact(folder.Name[..32],"N",out _)||
               folder.Attributes.HasFlag(FileAttributes.ReparsePoint))return;
            using(var held=Open(folder.FullName,true)){
                Stat(held);
                var filePath=Path.Combine(folder.FullName,Path.GetFileName(previewFile));
                if(File.Exists(filePath)){
                    var attr=File.GetAttributes(filePath);
                    if(attr.HasFlag(FileAttributes.ReadOnly)&&!attr.HasFlag(FileAttributes.ReparsePoint)&&
                       DirId(filePath)==folder.Name[33..]){
                        TemporaryTree.Remove(filePath);
                    }
                }
            }
            if(!Directory.EnumerateFileSystemEntries(folder.FullName).Any())
                Directory.Delete(folder.FullName,false);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
    }

    // Applications can reuse an existing process, so process exit does not indicate document lifetime.
    public static void CleanPreviews()=>CleanPreviews(PreviewRoot,DateTime.UtcNow.AddDays(-1));

    internal static void CleanPreviews(string location,DateTime cutoff)
    {
        if(!Directory.Exists(location))return;
        try{
            var root=CheckDir(ExpandLongPath(location));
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
