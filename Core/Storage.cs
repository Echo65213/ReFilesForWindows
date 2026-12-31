using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace TimeBackup;

public record Source(string Path,string Alias,string Identity);
public record Plan(string Target,string Identity,Source[] Sources,int Minutes=60,int Hour=20,bool Login=false,int Speed=0,long QuotaBytes=0,bool UseVss=false,string[]? Excludes=null);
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
    public string StatusText=>Partial?$"部分文件未更新（沿用历史 {Carried}，未能备份 {Skipped}）":"完整备份成功";
}
public record BackupIssue(string Path,string SourceAlias,string Kind,string Action,string Reason,bool KeptHistory);
public record RunRecord(DateTime Start,DateTime End,string Target,string Status,string SnapshotId,long Scanned,long Copied,long Linked,long Carried,long Skipped,long Written,bool UsedVss,string Message)
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string TimeText=>Start.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss");
    [System.Text.Json.Serialization.JsonIgnore]
    public string StatusLabel=>Status switch {"Partial"=>"部分未更新","Failed"=>"备份失败",_=>"完整成功"};
    [System.Text.Json.Serialization.JsonIgnore]
    public string DurationText
    {
        get{
            var d=End-Start;
            if(d.TotalSeconds<1)return "<1 秒";
            if(d.TotalMinutes<1)return $"{(int)Math.Round(d.TotalSeconds)} 秒";
            return $"{(int)d.TotalMinutes} 分 {d.Seconds} 秒";
        }
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public string WrittenText=>Written<1048576?$"{Written/1024d:N1} KB":Written<1073741824?$"{Written/1048576d:N2} MB":$"{Written/1073741824d:N2} GB";
    [System.Text.Json.Serialization.JsonIgnore]
    public string CountsText=>Status=="Failed"?"—":$"{Scanned:N0} / {Copied:N0} / {Linked:N0}";
    [System.Text.Json.Serialization.JsonIgnore]
    public string IssueSummaryText=>Status=="Failed"?"失败":Carried==0&&Skipped==0?"无":$"沿用 {Carried} / 跳过 {Skipped}";
}
public record StreamPart(string Name,long Length,string Hash);
public record Entry(string Name,bool Folder,long Length,DateTime Modified,string Identity,string Hash,string Index="",[property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] StreamPart[]? Streams=null,string ObjectKey="")
{
    [System.Text.Json.Serialization.JsonIgnore]
    public string Size=>Folder?"—":Length<1024?$"{Length} B":Length<1048576?$"{Length/1024d:N1} KB":$"{Length/1048576d:N1} MB";
    [System.Text.Json.Serialization.JsonIgnore]
    public string Time=>Modified.ToLocalTime().ToString("yyyy/MM/dd HH:mm");
}
public static class Storage
{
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
    [StructLayout(LayoutKind.Sequential)]
    struct Info {public uint Attr,CL,CH,AL,AH,WL,WH,Serial,High,Low,Links,IdH,IdL;}
    [StructLayout(LayoutKind.Sequential)]
    struct Basic {public long Created,Access,Write,Change;public uint Attr;}
    static Exception Error(string p)
    {
        int code=Marshal.GetLastWin32Error();
        return new IOException(p+" · "+new Win32Exception(code).Message,unchecked((int)(0x80070000u|(uint)code)));
    }
    public static SafeFileHandle Open(string path,bool pin=false)
    {
        var h=CreateFileW(path,128,pin?3u:7u,IntPtr.Zero,3,0x02200000,IntPtr.Zero);
        if(h.IsInvalid){
            var ex=Error(path);
            h.Dispose();
            throw ex;
        }
        return h;
    }
    public static (string Id,long Change,uint Links) Stat(SafeFileHandle h)
    {
        if(!GetFileInformationByHandle(h,out var i)||!GetFileInformationByHandleEx(h,0,out var b,(uint)Marshal.SizeOf<Basic>()))throw Error("读取文件信息");
        if((i.Attr & 0x400)!=0)throw new IOException("不支持链接或联接目录");
        return ($"{i.Serial:X8}-{i.IdH:X8}{i.IdL:X8}",b.Change,i.Links);
    }
    public static string DirId(string p){using var h=Open(p);return Stat(h).Id;}
    public static void Link(string to,string from)
    {
        if(!CreateHardLinkW(to,from,IntPtr.Zero))throw Error(to);
    }
    public static string Name(string n)
    {
        if(string.IsNullOrWhiteSpace(n)||n.IndexOfAny(Path.GetInvalidFileNameChars())>=0||n.EndsWith('.')||n.EndsWith(' ')||
            System.Text.RegularExpressions.Regex.IsMatch(n,@"^(CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³]) *(?:\.|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            throw new IOException("不安全的文件名："+n);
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
        var handle=FindFirstStreamW(path,0,out var stream,0);
        if(handle==new IntPtr(-1)||handle==IntPtr.Zero)throw Error(path);
        try{
            do{
                if(stream.Name=="::$DATA")continue;
                if(!stream.Name.StartsWith(':')||!stream.Name.EndsWith(":$DATA",StringComparison.Ordinal))
                    throw new IOException("不支持的 NTFS 数据流："+path);
                var name=stream.Name[1..^6];
                if(name.Length==0||name.IndexOfAny(Path.GetInvalidFileNameChars())>=0||name.EndsWith('.')||name.EndsWith(' '))
                    throw new IOException("不支持的附加数据流名称："+path);
                (parts??=[]).Add(new(name,stream.Size,""));
            }while(FindNextStreamW(handle,out stream));
            if(Marshal.GetLastWin32Error()!=38)throw Error(path);
        }finally{FindClose(handle);}
        return parts==null?[]:parts.OrderBy(x=>x.Name,StringComparer.Ordinal).ToArray();
    }
    public static string CheckDir(string path)
    {
        if(!System.Text.RegularExpressions.Regex.IsMatch(path,@"^[A-Za-z]:\\")||path.Contains('/'))throw new IOException("请选择本地磁盘下的文件夹");
        if(path.Length<=3)throw new IOException("请选择磁盘下的子目录");
        string current=path[..3];
        var drive=new DriveInfo(current);
        if(drive.DriveType is not (DriveType.Fixed or DriveType.Removable))throw new IOException("不支持网络盘");
        foreach(var n in path.TrimEnd('\\')[3..].Split('\\')){
            current=Path.Combine(current,Name(n));
            if((File.GetAttributes(current)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                throw new IOException("目录不可用或为链接："+current);
        }
        using var h=Open(current);
        var b=new System.Text.StringBuilder(Math.Min(32768,current.Length+16));
        if(GetFinalPathNameByHandleW(h,b,(uint)b.Capacity,0)==0||!string.Equals(b.ToString(),@"\\?\"+current,StringComparison.OrdinalIgnoreCase))
            throw new IOException("请使用真实完整路径："+current);
        return current;
    }
    public static string[] ParseExcludes(string? raw)
    {
        if(string.IsNullOrWhiteSpace(raw))return [];
        return raw.Split([';',',','\r','\n','；','，'],StringSplitOptions.RemoveEmptyEntries|StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
    }
    public static bool IsExcluded(string name,bool isDirectory,string[]? excludes)
    {
        if(excludes==null||excludes.Length==0)return false;
        foreach(var raw in excludes){
            if(string.IsNullOrWhiteSpace(raw))continue;
            var pat=raw.Trim();
            bool dirOnly=pat.EndsWith('/')||pat.EndsWith('\\');
            if(dirOnly){
                if(!isDirectory)continue;
                pat=pat.TrimEnd('/','\\');
                if(pat.Length==0)continue;
            }
            if(System.IO.Enumeration.FileSystemName.MatchesSimpleExpression(pat,name,ignoreCase:true))return true;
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
                throw new IOException("运行日志路径异常："+path);
            var line=JsonSerializer.Serialize(record)+Environment.NewLine;
            File.AppendAllText(path,line);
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
        if(new DriveInfo(t[..3]).DriveFormat!="NTFS")throw new IOException("请选择 NTFS 备份盘");
        var list=new List<Source>();
        if(Overlap(t,Home))throw new IOException("不能使用程序配置目录");
        foreach(var raw in paths){
            var p=CheckDir(raw);
            if(Overlap(t,p)||Overlap(p,Home)||list.Any(x=>Overlap(p,x.Path)))throw new IOException("文件夹重复或相互包含："+p);
            if(new DriveInfo(p[..3]).DriveFormat!="NTFS")throw new IOException("首版仅支持 NTFS 来源");
            string alias=Path.GetFileName(p);
            for(int i=2;list.Any(x=>x.Alias.Equals(alias,StringComparison.OrdinalIgnoreCase));i++)alias=Path.GetFileName(p)+" ("+i+")";
            list.Add(new(p,alias,DirId(p)));
        }
        if(list.Count==0)throw new IOException("请至少添加一个来源");
        var plan=new Plan(t,DirId(t),list.ToArray(),minutes,hour,login);
        var marker=Path.Combine(t,"repository.json");
        if(File.Exists(marker))CheckRepo(plan);
        else {
            if(Directory.EnumerateFileSystemEntries(t).Any())throw new IOException("请新建一个专用空文件夹");
            using var file=new FileStream(marker,FileMode.CreateNew);
            JsonSerializer.Serialize(file,plan.Identity);
            file.Flush(true);
        }
        return plan;
    }
    public static void CheckRepo(Plan p)
    {
        if(DirId(CheckDir(p.Target))!=p.Identity||Read<string>(Path.Combine(p.Target,"repository.json"))!=p.Identity)
            throw new IOException("备份目录身份不匹配，请检查磁盘");
    }
    public static T Read<T>(string path)
    {
        if(File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)||new FileInfo(path).Length>4*1024*1024)throw new IOException("无效元数据："+path);
        return JsonSerializer.Deserialize<T>(File.ReadAllBytes(path))??throw new IOException("空元数据");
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
            throw new IOException("无效的文件对象编号");
        var parent=Path.Combine(target,"versions",Name(key[0]),"files",key[1][..2]);
        return Path.Combine(parent,key[1]);
    }
    internal static FileStream WriterLock(string target)
    {
        var path=Path.Combine(target,"writer.lock");
        if(File.Exists(path)&&File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))throw new IOException("锁文件异常");
        return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
    }
    public static long UsedBytes(Plan p)=>DirectoryIndex.Usage(p);
    public static IEnumerable<Snapshot> History(Plan p,int skip=0)
    {
        CheckRepo(p);
        var path=DirectoryIndex.Database(p.Target);
        if(!File.Exists(path)||File.Exists(DirectoryIndex.Pending(p.Target))){
            if(!Directory.Exists(Path.Combine(p.Target,"versions")))yield break;
            if(!File.Exists(path)&&(File.Exists(path+"-wal")||File.Exists(path+"-shm")))throw new IOException("数据库缺失且存在未合并的日志，请先保留原始数据库目录");
            using var guard=WriterLock(p.Target);
            using var rebuild=new DirectoryIndex(p.Target,true);
            rebuild.Recover(p,default);
        }
        using var reader=new DirectoryIndex(p.Target);
        foreach(var snapshot in reader.History(skip))yield return snapshot;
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
