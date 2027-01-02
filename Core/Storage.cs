using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;

namespace TimeBackup;

public record Source(string Path,string Alias,string Identity);
public record Plan(string Target,string Identity,Source[] Sources,int Minutes=60,int Hour=20,bool Login=false,int Speed=0,long QuotaBytes=0,bool UseVss=false,string[]? Excludes=null,string[]? ExcludedFolders=null);
public record Snapshot(string Id,DateTime Start,DateTime End,Plan Plan,long Copied,long Linked,long Written,string RootHash,long First=1,string BaseId="",string BaseHash="",long BaseBytes=0,long Carried=0,long Skipped=0,string IssuesHash="",bool UsedVss=false)
{
    const string EmptyChangesHash="E3B0C44298FC1C149AFBF4C8996FB92427AE41E4649B934CA495991B7852B855";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Label=>Start.ToLocalTime().ToString("MM/dd   HH:mm:ss.fff");
    [System.Text.Json.Serialization.JsonIgnore]
    public long IssueCount=>Carried+Skipped;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool Partial=>IssueCount>0;
    [System.Text.Json.Serialization.JsonIgnore]
    public bool HasChanges=>Copied>0||Partial||!string.Equals(RootHash,EmptyChangesHash,StringComparison.OrdinalIgnoreCase);
    [System.Text.Json.Serialization.JsonIgnore]
    public long Scanned=>Copied+Linked+Carried+Skipped;
    [System.Text.Json.Serialization.JsonIgnore]
    public string StatusText=>Partial
        ?L10n.T($"部分文件未更新（沿用历史 {Carried}，未能备份 {Skipped}）",$"Partial backup ({Carried} kept previous, {Skipped} skipped)")
        :L10n.T("完整备份成功","Full backup succeeded");
}
public record BackupIssue(string Path,string SourceAlias,string Kind,string Action,string Reason,bool KeptHistory)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string KindDisplay=>L10n.IssueKind(Kind);
    [System.Text.Json.Serialization.JsonIgnore]
    public string ActionDisplay=>L10n.IssueAction(Action,KeptHistory);
}
public record RunRecord(DateTime Start,DateTime End,string Target,string Status,string SnapshotId,long Scanned,long Copied,long Linked,long Carried,long Skipped,long Written,bool UsedVss,string Message)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string TimeText=>Start.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss");
    [System.Text.Json.Serialization.JsonIgnore]
    public string StatusLabel=>Status switch {
        "Partial"=>L10n.T("部分未更新","Partial"),
        "Failed"=>L10n.T("备份失败","Failed"),
        _=>L10n.T("完整成功","Succeeded")
    };
    [System.Text.Json.Serialization.JsonIgnore]
    public string DurationText=>L10n.FormatDuration(End-Start);
    [System.Text.Json.Serialization.JsonIgnore]
    public string WrittenText=>L10n.FormatWritten(Written);
    [System.Text.Json.Serialization.JsonIgnore]
    public string CountsText=>Status=="Failed"?"—":$"{Scanned:N0} / {Copied:N0} / {Linked:N0}";
    [System.Text.Json.Serialization.JsonIgnore]
    public string IssueSummaryText=>Status=="Failed"
        ?L10n.T("失败","Failed")
        :Carried==0&&Skipped==0
            ?L10n.T("无","None")
            :L10n.T($"沿用 {Carried} / 跳过 {Skipped}",$"{Carried} kept / {Skipped} skipped");
}
public record StreamPart(string Name,long Length,string Hash);
public record Entry(string Name,bool Folder,long Length,DateTime Modified,string Identity,string Hash,string Index="",[property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] StreamPart[]? Streams=null,string ObjectKey="")
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Size=>Folder?"—":Length<1024?$"{Length} B":Length<1048576?$"{Length/1024d:N1} KB":Length<1073741824?$"{Length/1048576d:N1} MB":$"{Length/1073741824d:N2} GB";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Time=>Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
}
public static partial class Storage
{
    [GeneratedRegex(@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",RegexOptions.IgnoreCase)]
    private static partial Regex ReservedDosNameRegex();
    static readonly char[] InvalidNameChars=Path.GetInvalidFileNameChars();
    internal sealed class ExcludeMatcher
    {
        readonly HashSet<string>? exactAll,exactDir,exactFullDirs;
        readonly string[] wildAll,wildDir;
        readonly string[][] multiAll,multiDir;
        public bool IsEmpty {get;}
        public bool HasFolderPaths=>exactFullDirs!=null;
        public bool NeedsFullPathForFiles=>multiAll.Length>0;
        public ExcludeMatcher(string[]? excludes,string[]? excludedFolders=null)
        {
            List<string>? wAll=null,wDir=null;
            List<string[]>? mAll=null,mDir=null;
            if(excludes!=null){
                foreach(var raw in excludes){
                    if(!TryParseExcludePattern(raw,out var segments,out bool dirOnly))continue;
                    if(segments.Length>1){
                        if(dirOnly)(mDir??=[]).Add(segments);
                        else (mAll??=[]).Add(segments);
                        continue;
                    }
                    string pat=segments[0];
                    bool hasWild=pat.IndexOfAny(['*','?'])>=0;
                    if(dirOnly){
                        if(hasWild)(wDir??=[]).Add(pat);
                        else (exactDir??=new(StringComparer.OrdinalIgnoreCase)).Add(pat);
                    }else{
                        if(hasWild)(wAll??=[]).Add(pat);
                        else (exactAll??=new(StringComparer.OrdinalIgnoreCase)).Add(pat);
                    }
                }
            }
            if(excludedFolders!=null){
                foreach(var raw in excludedFolders){
                    if(NormalizeExcludedFolder(raw) is string folder)
                        (exactFullDirs??=new(StringComparer.OrdinalIgnoreCase)).Add(folder);
                }
            }
            wildAll=wAll?.ToArray()??[];
            wildDir=wDir?.ToArray()??[];
            multiAll=mAll?.ToArray()??[];
            multiDir=mDir?.ToArray()??[];
            IsEmpty=exactAll==null&&exactDir==null&&exactFullDirs==null&&
                    wildAll.Length==0&&wildDir.Length==0&&multiAll.Length==0&&multiDir.Length==0;
        }
        public bool Matches(string name,bool isDirectory,string? fullPath=null)
        {
            if(IsEmpty)return false;
            if(isDirectory&&exactFullDirs!=null&&!string.IsNullOrEmpty(fullPath)){
                var probe=fullPath.Length>3&&fullPath.EndsWith('\\')?fullPath.TrimEnd('\\'):fullPath;
                if(exactFullDirs.Contains(probe))return true;
            }
            if(exactAll!=null&&exactAll.Contains(name))return true;
            if(isDirectory&&exactDir!=null&&exactDir.Contains(name))return true;
            foreach(var pat in wildAll)
                if(System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pat,name,ignoreCase:true))return true;
            if(isDirectory){
                foreach(var pat in wildDir)
                    if(System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pat,name,ignoreCase:true))return true;
            }
            if(!string.IsNullOrEmpty(fullPath)){
                foreach(var segs in multiAll)
                    if(MatchesPathSegments(segs,fullPath))return true;
                if(isDirectory){
                    foreach(var segs in multiDir)
                        if(MatchesPathSegments(segs,fullPath))return true;
                }
            }
            return false;
        }
    }
    public static bool SameSource(Source a,Source b)=>
        (!string.IsNullOrEmpty(a.Identity)&&!string.IsNullOrEmpty(b.Identity)&&a.Identity==b.Identity)||
        string.Equals(a.Path,b.Path,StringComparison.OrdinalIgnoreCase);
    internal static long StreamsLength(StreamPart[]? streams)
    {
        if(streams==null||streams.Length==0)return 0;
        long total=0;
        for(int i=0;i<streams.Length;i++)total=checked(total+streams[i].Length);
        return total;
    }
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle handle,out Info info);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle handle,int type,out Basic info,uint size);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern bool CreateHardLinkW(string to,string from,IntPtr security);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle,System.Text.StringBuilder path,uint size,uint flags);
    [DllImport("kernel32.dll",SetLastError=true,CharSet=CharSet.Unicode)]
    static extern uint GetLongPathNameW(string shortPath,System.Text.StringBuilder longPath,uint size);
    [StructLayout(LayoutKind.Sequential)]
    struct Info {public uint Attr,CL,CH,AL,AH,WL,WH,Serial,High,Low,Links,IdH,IdL;}
    [StructLayout(LayoutKind.Sequential)]
    struct Basic {public long Created,Access,Write,Change;public uint Attr;}
    static Exception Error(string p)
    {
        int code=Marshal.GetLastWin32Error();
        return new IOException(p+" · "+new Win32Exception(code).Message,unchecked((int)(0x80070000u|(uint)code)));
    }
    internal static string NativePath(string path)=>
        path.Length>=248&&Path.IsPathFullyQualified(path)&&!path.StartsWith(@"\\",StringComparison.Ordinal)
            ?@"\\?\"+path:path;
    internal static string ExpandLongPath(string path)
    {
        if(string.IsNullOrWhiteSpace(path))return path;
        string native=NativePath(path);
        var sb=new StringBuilder(Math.Max(260,native.Length+16));
        uint written=GetLongPathNameW(native,sb,(uint)sb.Capacity);
        if(written==0)return path;
        if(written>=sb.Capacity){
            sb.EnsureCapacity((int)written+1);
            written=GetLongPathNameW(native,sb,(uint)sb.Capacity);
            if(written==0||written>=sb.Capacity)return path;
        }
        string result=sb.ToString();
        if(result.StartsWith(@"\\?\",StringComparison.Ordinal)&&!path.StartsWith(@"\\?\",StringComparison.Ordinal))
            result=result[4..];
        return result;
    }

    public static SafeFileHandle Open(string path,bool pin=false)=>Open(path,128,pin?3u:7u);

    internal static SafeFileHandle OpenReadAllowDelete(string path)=>
        Open(path,0x80000000,(uint)(FileShare.Read|FileShare.Delete));

    static SafeFileHandle Open(string path,uint access,uint share)
    {
        var h=CreateFileW(NativePath(path),access,share,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
        if(h.IsInvalid){
            var ex=Error(path);
            h.Dispose();
            throw ex;
        }
        return h;
    }
    public static (string Id,long Change,uint Links) Stat(SafeFileHandle h)
    {
        if(!GetFileInformationByHandle(h,out var i)||!GetFileInformationByHandleEx(h,0,out var b,(uint)Marshal.SizeOf<Basic>()))throw Error(L10n.T("读取文件信息","Read file information"));
        if((i.Attr & 0x400)!=0)throw new IOException(L10n.T("不支持链接或联接目录","Symbolic links and junctions are not supported"));
        return ($"{i.Serial:X8}-{i.IdH:X8}{i.IdL:X8}",b.Change,i.Links);
    }
    public static string DirId(string p){using var h=Open(p);return Stat(h).Id;}
    public static void Link(string to,string from)
    {
        if(!CreateHardLinkW(NativePath(to),NativePath(from),IntPtr.Zero))throw Error(to);
    }
    public static string Name(string n)
    {
        if(string.IsNullOrWhiteSpace(n)||n.IndexOfAny(InvalidNameChars)>=0||n.EndsWith('.')||n.EndsWith(' ')||
            ReservedDosNameRegex().IsMatch(n))
            throw new IOException(L10n.T("不安全的文件名：","Unsafe file name: ")+n);
        return n;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct StreamInfo {public long Size; [MarshalAs(UnmanagedType.ByValTStr,SizeConst=296)]public string Name;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern IntPtr FindFirstStreamW(string path,int level,out StreamInfo data,int flags);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool FindNextStreamW(IntPtr handle,out StreamInfo data);
    [DllImport("kernel32.dll")]
    static extern bool FindClose(IntPtr handle);
    public static StreamPart[] Streams(string path)
    {
        List<StreamPart>? parts=null;
        var handle=FindFirstStreamW(NativePath(path),0,out var stream,0);
        if(handle==new IntPtr(-1)||handle==IntPtr.Zero)throw Error(path);
        try{
            do{
                if(stream.Name=="::$DATA")continue;
                if(!stream.Name.StartsWith(':')||!stream.Name.EndsWith(":$DATA",StringComparison.Ordinal))
                    throw new IOException(L10n.T("不支持的 NTFS 数据流：","Unsupported NTFS data stream: ")+path);
                var name=stream.Name[1..^6];
                if(name.Length==0||name.IndexOfAny(InvalidNameChars)>=0||name.EndsWith('.')||name.EndsWith(' '))
                    throw new IOException(L10n.T("不支持的附加数据流名称：","Unsupported alternate data stream name: ")+path);
                (parts??=[]).Add(new(name,stream.Size,""));
            }while(FindNextStreamW(handle,out stream));
            if(Marshal.GetLastWin32Error()!=38)throw Error(path);
        }finally{FindClose(handle);}
        return parts==null?[]:parts.OrderBy(x=>x.Name,StringComparer.Ordinal).ToArray();
    }
    public static string CheckDir(string path)
    {
        if(path.Length<3||!char.IsAsciiLetter(path[0])||path[1]!=':'||path[2]!='\\'||path.Contains('/'))
            throw new IOException(L10n.T("请选择本地磁盘下的文件夹","Please select a folder on a local drive"));
        if(path.Length<=3)throw new IOException(L10n.T("请选择磁盘下的子目录","Please select a subfolder rather than a drive root"));
        string current=path[..3];
        var drive=new DriveInfo(current);
        if(drive.DriveType is not (DriveType.Fixed or DriveType.Removable))throw new IOException(L10n.T("不支持网络盘","Network drives are not supported"));
        foreach(var n in path.TrimEnd('\\')[3..].Split('\\')){
            current=Path.Combine(current,Name(n));
            if((File.GetAttributes(current)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new IOException(L10n.T("目录不可用或为链接：","Folder is unavailable or is a symbolic link: ")+current);
        }
        using var h=Open(current);
        var b=new StringBuilder(Math.Min(32768,current.Length+16));
        if(GetFinalPathNameByHandleW(h,b,(uint)b.Capacity,0)==0||!string.Equals(b.ToString(),@"\\?\"+current,StringComparison.OrdinalIgnoreCase))
            throw new IOException(L10n.T("请使用真实完整路径：","Please use the real canonical path: ")+current);
        return current;
    }
    public static readonly string[] DefaultFileExcludes=[
        // Downloads & general temporary files
        "*.tmp","*.temp","*.crdownload","*.part","*.partial","*.download","*.!ut","*.bc!","*.td","*.td.cfg","*.aria2","*.cache",
        // Office / WPS / LibreOffice / CAD / Creative lock & swap files
        "~$*","*.~lock.*","*.dwl","*.dwl2","*.ac$","*.idlk","*.lrcat.lock","*.lrcat-wal","*.lrcat-shm","*.swp","*.swo",
        // OS metadata files
        "Thumbs.db","ehthumbs.db","desktop.ini",".DS_Store","._*",
        // Common compiled intermediate / object file extensions
        "*.pyc","*.pyo","*.class","*.o","*.pch","*.ipch","*.ilk","*.tlog","*.idb","*.suo"
    ];
    public static readonly string[] DefaultDirExcludes=[
        // OS recycle & metadata folders
        "/$RECYCLE.BIN/","/System Volume Information/","/__MACOSX/",
        // Dev dependencies, VCS & IDE/build caches (leaves /target/ and /out/ opt-in so user data folders aren't unexpectedly skipped)
        "/node_modules/","/.pnpm-store/","/.git/","/.svn/","/.hg/",
        "/__pycache__/","/.venv/","/.pytest_cache/","/.mypy_cache/","/.ruff_cache/","/.tox/",
        "/.vs/","/.idea/","/.gradle/","/.next/","/.nuxt/","/.vite/","/.angular/","/.turbo/","/.parcel-cache/","/.cache/","/obj/",
        // Video, photo & 3D render caches
        "/Adobe Premiere Pro Video Previews/","/Adobe Premiere Pro Audio Previews/",
        "/Media Cache/","/Media Cache Files/","/Peak Files/","/CacheClip/","/*Previews.lrdata/","/DerivedDataCache/","/ShaderCache/"
    ];
    public static readonly string[] DefaultExcludes=[..DefaultFileExcludes,..DefaultDirExcludes];
    static readonly char[] InvalidExcludeChars=['<','>','"','|',':'];
    static bool HasBadExcludeChars(string s)=>s.IndexOfAny(InvalidExcludeChars)>=0||s.Any(c=>c<32);
    public static bool IsDirNameExclude(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return false;
        var span=raw.AsSpan().Trim();
        if(span.EndsWith('/')||span.EndsWith('\\'))return true;
        if(span.StartsWith('/')||span.StartsWith('\\')){
            var inner=span.TrimStart(['/','\\']);
            return !inner.IsEmpty&&inner.IndexOfAny(['/','\\','.','*','?'])<0;
        }
        return false;
    }
    public static (string? Normalized,string? Error) ValidateDirNameExclude(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))
            return (null,L10n.T("目录规则不能为空","Folder rule cannot be empty"));
        var trimmed=raw.Trim();
        if(Path.IsPathFullyQualified(trimmed))
            return (null,L10n.T("绝对路径请使用「指定路径」标签页选择","Use the Specific Paths tab for absolute folder paths"));
        if(HasBadExcludeChars(trimmed))
            return (null,L10n.T("目录名包含无效字符（不能包含 < > \" | : 等字符，也不要加引号）","Folder name contains invalid characters (< > \" | : or quotes are not allowed)"));
        if(trimmed.Contains("**",StringComparison.Ordinal))
            return (null,L10n.T("不支持 ** 跨多层通配；请写具体目录名或层级，如 /target/ 或 /a/b/","\"**\" is not supported; enter a folder name or nested path such as /target/ or /a/b/"));
        var inner=trimmed.Trim('/','\\');
        if(inner.Length==0)
            return (null,L10n.T("请填写目录名称，如 /target/ 或 /a/b/","Enter a folder name, e.g. /target/ or /a/b/"));
        var rawParts=inner.Split(['/','\\']);
        if(rawParts.Any(p=>string.IsNullOrWhiteSpace(p)))
            return (null,L10n.T("路径中包含空的目录层级（例如连续斜杠 //），请检查格式","Path contains an empty segment (such as //); please check the format"));
        var parts=new string[rawParts.Length];
        for(int i=0;i<rawParts.Length;i++){
            var p=rawParts[i].Trim();
            if(p is "." or "..")
                return (null,L10n.T("不支持 . 或 .. 相对目录跳转，请直接写目录名（如 /a/b/）","Relative segments (. or ..) are not supported; write folder names directly (e.g. /a/b/)"));
            parts[i]=p;
        }
        if(parts.All(p=>p.Trim('*','?').Length==0))
            return (null,L10n.T("不能使用纯通配符（如 /*/），这会跳过所有子文件夹","Pure wildcards (such as /*/) are blocked because they would skip all folders"));
        return ("/"+string.Join('/',parts)+"/",null);
    }
    public static (string? Normalized,string? Error) ValidateFileExclude(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))
            return (null,L10n.T("规则不能为空","Rule cannot be empty"));
        var trimmed=raw.Trim();
        if(Path.IsPathFullyQualified(trimmed))
            return (null,L10n.T("绝对路径请使用「指定路径」标签页选择","Use the Specific Paths tab for absolute paths"));
        if(HasBadExcludeChars(trimmed))
            return (null,L10n.T("规则包含无效字符（不能包含 < > \" | : 等字符，也不要加引号）","Rule contains invalid characters (< > \" | : or quotes are not allowed)"));
        if(trimmed.Contains("**",StringComparison.Ordinal))
            return (null,L10n.T("不支持 ** 跨多层通配；全局匹配请写 *.txt 或 wos.*，限定目录请写 /mydb/wos.*","\"**\" is not supported; use *.txt or wos.* globally, or /mydb/wos.* for a specific folder"));
        if(IsDirNameExclude(trimmed))
            return (null,L10n.T("以 / 结尾的文件夹规则请在「文件夹（全局）」标签页设置","Use the Global Folders tab for folder rules ending with /"));
        var inner=trimmed.TrimStart('/','\\');
        if(inner.Length==0)
            return (null,L10n.T("规则格式不完整，请输入如 *.tmp 或 /src/*.txt","Incomplete rule; enter a pattern such as *.tmp or /src/*.txt"));
        var rawParts=inner.Split(['/','\\']);
        if(rawParts.Any(p=>string.IsNullOrWhiteSpace(p)))
            return (null,L10n.T("路径中包含空层级（例如连续斜杠 //），请检查格式","Path contains an empty segment (such as //); please check the format"));
        var parts=new string[rawParts.Length];
        for(int i=0;i<rawParts.Length;i++){
            var p=rawParts[i].Trim();
            if(p is "." or "..")
                return (null,L10n.T("不支持 . 或 .. 相对路径跳转，请写如 /src/*.txt","Relative segments (. or ..) are not supported; write e.g. /src/*.txt"));
            parts[i]=p;
        }
        var leaf=parts[^1];
        if(leaf.EndsWith(".*",StringComparison.Ordinal)==false&&leaf.EndsWith('.')&&leaf.Contains('*'))
            return (null,L10n.T("后缀不完整（例如 *. 无法匹配常规文件），请补充扩展名如 *.tmp","Incomplete extension (such as *.); include an extension like *.tmp"));
        if(parts.Length==1&&(leaf=="*"||leaf=="*.*"||leaf.Trim('*','?').Length==0))
            return (null,L10n.T("不能使用 * 或 *.*，这会排除全部文件导致备份为空","* or *.* is blocked because it would exclude all files"));
        return (parts.Length==1?parts[0]:"/"+string.Join('/',parts),null);
    }
    public static string? NormalizeDirNameExclude(string? raw)=>ValidateDirNameExclude(raw).Normalized;
    public static string? NormalizeFileExclude(string? raw)=>ValidateFileExclude(raw).Normalized;
    static bool TryParseExcludePattern(string? raw,out string[] segments,out bool dirOnly)
    {
        segments=[];dirOnly=false;
        if(string.IsNullOrWhiteSpace(raw))return false;
        var trimmed=raw.Trim();
        dirOnly=IsDirNameExclude(trimmed);
        var parts=trimmed.Split(['/','\\'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries);
        if(parts.Length==0||parts.Any(p=>p is "." or ".."))return false;
        segments=parts;
        return true;
    }
    static bool MatchesPathSegments(string[] segments,string fullPath)
    {
        var span=fullPath.AsSpan().TrimEnd(['\\','/']);
        for(int i=segments.Length-1;i>=0;i--){
            if(span.IsEmpty)return false;
            int sep=span.LastIndexOfAny('\\','/');
            ReadOnlySpan<char> part;
            if(sep>=0){
                part=span[(sep+1)..];
                span=span[..sep].TrimEnd(['\\','/']);
            }else{
                part=span;
                span=ReadOnlySpan<char>.Empty;
            }
            if(part.Length==2&&part[1]==':')return false;
            if(!System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(segments[i],part,ignoreCase:true))
                return false;
        }
        return true;
    }
    public static string[] ParseExcludes(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return [];
        return raw.Split([';',',','\r','\n','；','，'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public static string? NormalizeExcludedFolder(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return null;
        var trimmed=raw.Trim();
        if(!Path.IsPathFullyQualified(trimmed))return null;
        try{
            var full=Path.GetFullPath(trimmed).Replace('/','\\');
            var root=Path.GetPathRoot(full);
            if(root!=null&&full.Length>root.Length)full=full.TrimEnd('\\');
            return full;
        }catch{return null;}
    }
    public static string[] NormalizeExcludedFolders(IEnumerable<string>? raw)
    {
        if(raw==null)return [];
        return raw.Select(NormalizeExcludedFolder)
            .Where(x=>!string.IsNullOrEmpty(x))
            .Select(x=>x!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }
    public static bool IsExcluded(string name,bool isDirectory,string[]? excludes)=>
        IsExcluded(name,isDirectory,excludes,null,null);
    public static bool IsExcluded(string name,bool isDirectory,string[]? excludes,string[]? excludedFolders,string? fullPath)
    {
        if(isDirectory&&excludedFolders!=null&&excludedFolders.Length>0&&!string.IsNullOrEmpty(fullPath)){
            var normProbe=NormalizeExcludedFolder(fullPath);
            if(normProbe!=null){
                foreach(var rawFolder in excludedFolders){
                    var normRule=NormalizeExcludedFolder(rawFolder);
                    if(normRule!=null&&string.Equals(normProbe,normRule,StringComparison.OrdinalIgnoreCase))return true;
                }
            }
        }
        if(excludes==null||excludes.Length==0)return false;
        var nameSpan=name.AsSpan();
        foreach(var raw in excludes){
            if(!TryParseExcludePattern(raw,out var segments,out bool dirOnly))continue;
            if(dirOnly&&!isDirectory)continue;
            if(segments.Length>1){
                if(!string.IsNullOrEmpty(fullPath)&&MatchesPathSegments(segments,fullPath))return true;
            }else if(System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(segments[0],nameSpan,ignoreCase:true)){
                return true;
            }
        }
        return false;
    }
    public static bool Overlap(string a,string b)=>(a+"\\").StartsWith(b+"\\",StringComparison.OrdinalIgnoreCase)||(b+"\\").StartsWith(a+"\\",StringComparison.OrdinalIgnoreCase);
    public static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"TimeBackup");
    public static string RunLogFile=>Path.Combine(Home,"runs-v3.jsonl");
    static readonly object RunLogGate=new();
    public static void RecordRun(RunRecord record,string? logPath=null)
    {
        var path=logPath??RunLogFile;
        lock(RunLogGate){
            var dir=Path.GetDirectoryName(path);
            if(!string.IsNullOrEmpty(dir))Directory.CreateDirectory(dir);
            if(File.Exists(path)&&File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(L10n.T("运行日志路径异常：","Invalid run log path: ")+path);
            var line=JsonSerializer.Serialize(record)+Environment.NewLine;
            File.AppendAllText(path,line);
            if(new FileInfo(path).Length>64_000){
                var lines=File.ReadAllLines(path);
                if(lines.Length>600){
                    var kept=lines[^500..];
                    var tmp=path+"."+Guid.NewGuid().ToString("N");
                    try{
                        File.WriteAllLines(tmp,kept);
                        File.Replace(tmp,path,null);
                    }catch{
                        if(File.Exists(tmp))try{File.Delete(tmp);}catch{}
                        throw;
                    }
                }
            }
        }
    }
    public static RunRecord[] LoadRuns(string? target=null,string? logPath=null)
    {
        var path=logPath??RunLogFile;
        lock(RunLogGate){
            if(!File.Exists(path)||File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))return [];
            var list=new List<RunRecord>();
            foreach(var line in File.ReadLines(path)){
                if(string.IsNullOrWhiteSpace(line))continue;
                try{
                    var item=JsonSerializer.Deserialize<RunRecord>(line);
                    if(item==null)continue;
                    if(target!=null&&!string.Equals(item.Target,target,StringComparison.OrdinalIgnoreCase))continue;
                    list.Add(item);
                }catch(JsonException){}
            }
            list.Reverse();
            return list.ToArray();
        }
    }
    public static Plan Configure(string target,IEnumerable<string> paths,int minutes,int hour,bool login)
    {
        var t=CheckDir(target);
        if(new DriveInfo(t[..3]).DriveFormat!="NTFS")throw new IOException(L10n.T("请选择 NTFS 备份盘","Please choose an NTFS backup drive"));
        var list=new List<Source>();
        if(Overlap(t,Home))throw new IOException(L10n.T("不能使用程序配置目录","Cannot use the application settings directory"));
        foreach(var raw in paths){
            var p=CheckDir(raw);
            if(Overlap(t,p)||Overlap(p,Home)||list.Any(x=>Overlap(p,x.Path)))throw new IOException(L10n.T("文件夹重复或相互包含：","Duplicate or overlapping folders: ")+p);
            if(new DriveInfo(p[..3]).DriveFormat!="NTFS")throw new IOException(L10n.T("目前仅支持 NTFS 来源目录","Only NTFS source folders are currently supported"));
            string alias=Path.GetFileName(p);
            for(int i=2;list.Any(x=>x.Alias.Equals(alias,StringComparison.OrdinalIgnoreCase));i++)alias=Path.GetFileName(p)+" ("+i+")";
            list.Add(new(p,alias,DirId(p)));
        }
        if(list.Count==0)throw new IOException(L10n.T("请至少添加一个来源","Please add at least one source folder"));
        var plan=new Plan(t,DirId(t),list.ToArray(),minutes,hour,login,Excludes:DefaultExcludes.ToArray());
        var marker=Path.Combine(t,"repository.json");
        if(File.Exists(marker))CheckRepo(plan);
        else {
            if(Directory.EnumerateFileSystemEntries(t).Any())throw new IOException(L10n.T("请新建一个专用空文件夹","Please create a dedicated empty folder for backups"));
            using var file=new FileStream(marker,FileMode.CreateNew);
            JsonSerializer.Serialize(file,plan.Identity);
            file.Flush(true);
        }
        return plan;
    }
    public static Plan OpenExisting(string target)
    {
        var t=CheckDir(target);
        if(new DriveInfo(t[..3]).DriveFormat!="NTFS")throw new IOException(L10n.T("请选择 NTFS 备份盘","Please choose an NTFS backup drive"));
        if(Overlap(t,Home))throw new IOException(L10n.T("不能使用程序配置目录","Cannot use the application settings directory"));
        var marker=Path.Combine(t,"repository.json");
        if(!File.Exists(marker))throw new IOException(L10n.T("该文件夹不是 ReFilesForWindows 备份仓库（未找到 repository.json）","This folder is not a ReFilesForWindows repository (repository.json not found)"));
        var plan=new Plan(t,DirId(t),[],Minutes:0,Hour:20,Login:false);
        CheckRepo(plan);
        return plan;
    }
    public static void CheckRepo(Plan p)
    {
        if(DirId(CheckDir(p.Target))!=p.Identity||Read<string>(Path.Combine(p.Target,"repository.json"))!=p.Identity)
            throw new IOException(L10n.T("备份目录身份不匹配，请检查磁盘","Backup repository identity mismatch; please check the drive"));
    }
    public static T Read<T>(string path)
    {
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)||new FileInfo(path).Length>4*1024*1024)throw new IOException(L10n.T("无效元数据：","Invalid metadata: ")+path);
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path))??throw new IOException(L10n.T("空元数据","Empty metadata"));
    }
    public static void Save<T>(string path,T data)
    {
        var tmp=path+"."+Guid.NewGuid().ToString("N");
        using(var f=new FileStream(tmp,FileMode.CreateNew)){JsonSerializer.Serialize(f,data);f.Flush(true);}
        if(File.Exists(path))File.Replace(tmp,path,path+".bak");else File.Move(tmp,path);
    }
    public static string Root(Plan p,string id)=>Path.Combine(p.Target,"versions",Name(id));
    public static string ObjectFile(string target,Entry entry)
    {
        string[] key=entry.ObjectKey.Split('.');
        if(key.Length!=2||!key[0].StartsWith("v3_",StringComparison.Ordinal)||!Guid.TryParseExact(key[1],"N",out _))
            throw new IOException(L10n.T("无效的文件对象编号","Invalid file object key"));
        var parent=Path.Combine(target,"versions",Name(key[0]),"files",key[1][..2]);
        return Path.Combine(parent,key[1]);
    }
    internal static FileStream WriterLock(string target)
    {
        var path=Path.Combine(target,"writer.lock");
        if(File.Exists(path)&&File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException(L10n.T("锁文件异常","Invalid lock file"));
        return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    public static long UsedBytes(Plan p)=>DirectoryIndex.Usage(p);
    public static IEnumerable<Snapshot> History(Plan p,int skip=0)
    {
        CheckRepo(p);
        var path=DirectoryIndex.Database(p.Target);
        if(!File.Exists(path)||File.Exists(DirectoryIndex.Pending(p.Target))){
            if(!Directory.Exists(Path.Combine(p.Target,"versions")))yield break;
            if(!File.Exists(path)&&(File.Exists(path+"-wal")||File.Exists(path+"-shm")))throw new IOException(L10n.T("数据库缺失且存在未合并的日志，请先保留原始数据库目录","Database file is missing while WAL/SHM logs remain; keep the original database folder intact"));
            using var guard=WriterLock(p.Target);
            using var rebuild=new DirectoryIndex(p.Target,true);
            rebuild.Recover(p,default);
        }
        using var reader=new DirectoryIndex(p.Target);
        foreach(var snapshot in reader.History(skip))yield return snapshot;
    }
    public static Source[] HistorySources(Plan plan,CancellationToken ct)
    {
        if(!History(plan).Any())return [];
        using(var reader=new DirectoryIndex(plan.Target)){
            if(!reader.NeedsUpgrade)return reader.Sources(ct);
        }
        using var guard=WriterLock(plan.Target);
        using var upgraded=new DirectoryIndex(plan.Target,true);
        return upgraded.Sources(ct);
    }

    public static Snapshot[] HistoryPage(Plan plan,Source? source,bool changes,int offset,int count,CancellationToken ct)
    {
        CheckRepo(plan);
        if(!File.Exists(DirectoryIndex.Database(plan.Target)))return [];
        using var db=new DirectoryIndex(plan.Target);
        return db.Page(source,changes,offset,count,ct);
    }

    public static int HistoryOffset(Plan plan,Source? source,bool changes,string snapshotId,CancellationToken ct)
    {
        CheckRepo(plan);
        if(!File.Exists(DirectoryIndex.Database(plan.Target)))return -1;
        using var db=new DirectoryIndex(plan.Target);
        return db.SnapshotOffset(source,changes,snapshotId,ct);
    }

    public static BackupIssue[] Issues(Plan p,string snapshotId)
    {
        CheckRepo(p);
        var path=DirectoryIndex.Database(p.Target);
        if(!File.Exists(path)||File.Exists(DirectoryIndex.Pending(p.Target))){
            if(!Directory.Exists(Path.Combine(p.Target,"versions")))return [];
            using var guard=WriterLock(p.Target);
            using var rebuild=new DirectoryIndex(p.Target,true);
            rebuild.Recover(p,default);
        }
        using var reader=new DirectoryIndex(p.Target);
        return reader.Issues(snapshotId);
    }
}
