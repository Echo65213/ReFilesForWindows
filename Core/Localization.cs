using System.Globalization;

namespace TimeBackup;

public static class L10n
{
    public const string Auto="auto";
    public const string Chinese="zh";
    public const string English="en";

    static string preference=Auto;
    public static event Action? LanguageChanged;

    public static string Preference=>preference;

    public static bool IsEnglish=>preference switch{
        English=>true,
        Chinese=>false,
        _=>!CultureInfo.CurrentUICulture.Name.StartsWith("zh",StringComparison.OrdinalIgnoreCase)
    };

    public static string T(string zh,string en)=>IsEnglish?en:zh;

    public static string Normalize(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return Auto;
        var v=value.Trim().ToLowerInvariant();
        if(v is "en" or "en-us" or "en-gb" or "english")return English;
        if(v is "zh" or "zh-cn" or "zh-hans" or "chinese")return Chinese;
        return Auto;
    }

    public static void SetLanguage(string? value,bool persist=false,string? homeDir=null)
    {
        var normalized=Normalize(value);
        bool wasEnglish=IsEnglish;
        bool changed=preference!=normalized;
        preference=normalized;
        if(persist){
            try{
                var dir=homeDir??Storage.Home;
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir,"language-v3"),normalized);
            }catch{}
        }
        if(changed||wasEnglish!=IsEnglish)LanguageChanged?.Invoke();
    }

    public static void Load(string? homeDir=null)
    {
        try{
            var path=Path.Combine(homeDir??Storage.Home,"language-v3");
            if(File.Exists(path)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)){
                preference=Normalize(File.ReadAllText(path));
                return;
            }
        }catch{}
        preference=Auto;
    }

    public static string IssueKind(string kind)=>kind switch{
        "文件被占用" or "File in use"=>T("文件被占用","File in use"),
        "权限不足" or "Access denied"=>T("权限不足","Access denied"),
        "持续写入" or "File changing"=>T("持续写入","File changing"),
        "读取异常" or "Read error"=>T("读取异常","Read error"),
        "不支持的文件类型" or "Unsupported file type"=>T("不支持的文件类型","Unsupported file type"),
        "不支持的链接目录" or "Unsupported link folder"=>T("不支持的链接目录","Unsupported link folder"),
        "不支持的文件名" or "Unsupported file name"=>T("不支持的文件名","Unsupported file name"),
        "不支持的目录名" or "Unsupported folder name"=>T("不支持的目录名","Unsupported folder name"),
        "文件已移除" or "File removed"=>T("文件已移除","File removed"),
        _=>kind
    };

    public static string IssueAction(string action,bool keptHistory)=>keptHistory
        ?T("沿用历史版本","Kept previous")
        :action switch{
            "未能备份" or "Skipped"=>T("未能备份","Skipped"),
            "沿用历史版本" or "Kept previous"=>T("沿用历史版本","Kept previous"),
            _=>action
        };

    public static string FormatDuration(TimeSpan d)
    {
        if(d.TotalSeconds<1)return T("<1 秒","<1s");
        if(d.TotalMinutes<1)return T($"{(int)Math.Round(d.TotalSeconds)} 秒",$"{(int)Math.Round(d.TotalSeconds)}s");
        return T($"{(int)d.TotalMinutes} 分 {d.Seconds} 秒",$"{(int)d.TotalMinutes}m {d.Seconds}s");
    }

    public static string FormatWritten(long bytes)=>bytes<1048576
        ?$"{bytes/1024d:N1} KB"
        :bytes<1073741824?$"{bytes/1048576d:N2} MB"
        :$"{bytes/1073741824d:N2} GB";
}
