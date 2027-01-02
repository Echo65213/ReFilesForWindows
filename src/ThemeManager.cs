using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace TimeBackup;

public static class ThemeManager
{
    public const string Auto="auto";
    public const string Light="light";
    public const string Dark="dark";

    const int DwmwaUseImmersiveDarkMode=20;
    const int DwmwaUseImmersiveDarkModeLegacy=19;
    const string PersonalizeKey=@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd,int attr,ref int attrValue,int attrSize);
    [DllImport("user32.dll")]
    static extern bool SetWindowPos(IntPtr hwnd,IntPtr insertAfter,int x,int y,int cx,int cy,uint flags);

    static string preference=Auto;
    static bool isDark;
    static bool initialized;

    public static event Action? ThemeChanged;
    public static string Preference=>preference;
    public static bool IsDark=>isDark;

    public static string Normalize(string? value)
    {
        if(string.IsNullOrWhiteSpace(value))return Auto;
        var v=value.Trim().ToLowerInvariant();
        if(v is "dark" or "night")return Dark;
        if(v is "light" or "day")return Light;
        return Auto;
    }

    public static bool SystemPrefersDark()
    {
        try{
            using var key=Registry.CurrentUser.OpenSubKey(PersonalizeKey);
            if(key?.GetValue("AppsUseLightTheme") is int v)return v==0;
        }catch{}
        return false;
    }

    static bool ResolveDark(string mode)=>mode switch{
        Dark=>true,
        Light=>false,
        _=>SystemPrefersDark()
    };

    public static void Initialize(string? homeDir=null)
    {
        Load(homeDir);
        isDark=ResolveDark(preference);
        ApplyResources(isDark);
        if(!initialized){
            initialized=true;
            if(Application.Current is Application app){
                var shared=new ResourceDictionary{
                    Source=new Uri("pack://application:,,,/ThemeResources.xaml",UriKind.Absolute)
                };
                app.Resources.MergedDictionaries.Add(shared);
            }
            SystemEvents.UserPreferenceChanged+=OnUserPreferenceChanged;
        }
    }

    public static void Shutdown()
    {
        if(!initialized)return;
        initialized=false;
        SystemEvents.UserPreferenceChanged-=OnUserPreferenceChanged;
    }

    public static void Load(string? homeDir=null)
    {
        try{
            var path=Path.Combine(homeDir??Storage.Home,"theme-v3");
            if(File.Exists(path)&&!File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)){
                preference=Normalize(File.ReadAllText(path));
                return;
            }
        }catch{}
        preference=Auto;
    }

    public static void SetTheme(string? value,bool persist=false,string? homeDir=null)
    {
        var normalized=Normalize(value);
        bool changed=preference!=normalized;
        preference=normalized;
        if(persist){
            try{
                var dir=homeDir??Storage.Home;
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir,"theme-v3"),normalized);
            }catch{}
        }
        bool nextDark=ResolveDark(preference);
        bool visualChanged=nextDark!=isDark;
        isDark=nextDark;
        if(visualChanged)ApplyResources(isDark);
        if(changed||visualChanged)ThemeChanged?.Invoke();
    }

    static void OnUserPreferenceChanged(object sender,UserPreferenceChangedEventArgs e)
    {
        if(e.Category!=UserPreferenceCategory.General||preference!=Auto)return;
        var app=Application.Current;
        if(app==null)return;
        app.Dispatcher.InvokeAsync(()=>{
            if(preference!=Auto)return;
            bool nextDark=ResolveDark(Auto);
            if(nextDark==isDark)return;
            isDark=nextDark;
            ApplyResources(isDark);
            ThemeChanged?.Invoke();
        });
    }

    public static void Attach(Window window)
    {
        void OnSourceInitialized(object? sender,EventArgs e)=>ApplyTitleBar(window,isDark,redrawFrame:false);
        void SyncTitleBar()=>ApplyTitleBar(window,isDark,redrawFrame:true);
        window.SourceInitialized+=OnSourceInitialized;
        ThemeChanged+=SyncTitleBar;
        window.Closed+=(_,_)=>{
            window.SourceInitialized-=OnSourceInitialized;
            ThemeChanged-=SyncTitleBar;
        };
        if(window.IsLoaded)ApplyTitleBar(window,isDark,redrawFrame:window.IsVisible);
    }

    static void ApplyTitleBar(Window window,bool dark,bool redrawFrame)
    {
        try{
            var hwnd=new WindowInteropHelper(window).Handle;
            if(hwnd==IntPtr.Zero)return;
            int value=dark?1:0;
            if(DwmSetWindowAttribute(hwnd,DwmwaUseImmersiveDarkMode,ref value,sizeof(int))!=0)
                DwmSetWindowAttribute(hwnd,DwmwaUseImmersiveDarkModeLegacy,ref value,sizeof(int));
            // Avoid SWP_FRAMECHANGED before the window is visible/centered; on Windows 11 DWM
            // it flashes an unpainted black frame at the pre-center top-left position.
            if(redrawFrame&&window.IsVisible)
                SetWindowPos(hwnd,IntPtr.Zero,0,0,0,0,0x0037);
        }catch{}
    }

    static SolidColorBrush Brush(byte r,byte g,byte b)
    {
        var brush=new SolidColorBrush(Color.FromRgb(r,g,b));
        brush.Freeze();
        return brush;
    }

    static void ApplyResources(bool dark)
    {
        var res=Application.Current?.Resources;
        if(res==null)return;
        void Set(string key,byte lr,byte lg,byte lb,byte dr,byte dg,byte db)=>
            res[key]=dark?Brush(dr,dg,db):Brush(lr,lg,lb);

        Set("BgWindow",         0xF3,0xF6,0xFA,  0x11,0x16,0x1D);
        Set("BgSurface",        0xFF,0xFF,0xFF,  0x1A,0x21,0x2B);
        Set("BgSubtle",         0xF5,0xF7,0xFA,  0x21,0x2A,0x36);
        Set("BgInput",          0xFF,0xFF,0xFF,  0x14,0x1A,0x22);
        Set("BgInputReadOnly",  0xF7,0xF9,0xFC,  0x1E,0x26,0x31);
        Set("BgButton",         0xFF,0xFF,0xFF,  0x22,0x2B,0x38);
        Set("BgButtonHover",    0xFA,0xFC,0xFF,  0x2A,0x35,0x45);
        Set("BgHover",          0xED,0xF2,0xF7,  0x25,0x30,0x40);
        Set("BgSelected",       0xDC,0xEC,0xFD,  0x1D,0x3A,0x5F);
        Set("FgSelected",       0x00,0x55,0x98,  0x7C,0xC4,0xFA);
        Set("BgBadge",          0xEE,0xF2,0xF6,  0x27,0x32,0x42);

        Set("FgPrimary",        0x1B,0x26,0x35,  0xE6,0xED,0xF5);
        Set("FgSecondary",      0x40,0x52,0x69,  0xB4,0xC2,0xD4);
        Set("FgMuted",          0x5D,0x68,0x77,  0x8B,0x9B,0xB0);
        Set("FgHint",           0x8C,0x9B,0xAE,  0x64,0x74,0x8B);

        Set("BorderBase",       0xDD,0xE3,0xEB,  0x2C,0x37,0x47);
        Set("BorderControl",    0xCF,0xD8,0xE3,  0x36,0x44,0x57);
        Set("BorderHover",      0x94,0xA9,0xC2,  0x52,0x67,0x82);
        Set("DividerBrush",     0xF1,0xF5,0xF9,  0x23,0x2D,0x3B);
        Set("SeparatorBrush",   0xE5,0xEB,0xF2,  0x2C,0x37,0x47);

        Set("AccentBrush",      0x00,0x67,0xC0,  0x2B,0x86,0xDB);
        Set("AccentFg",         0xFF,0xFF,0xFF,  0xFF,0xFF,0xFF);
        Set("FileIconBrush",    0x19,0x73,0xBC,  0x5A,0xA9,0xF0);
        Set("FolderIconBrush",  0xE4,0x9F,0x00,  0xF0,0xB4,0x29);

        Set("DangerFg",         0xB9,0x1C,0x1C,  0xF8,0x71,0x71);
        Set("DangerBorder",     0xF0,0xB4,0xB4,  0x7F,0x1D,0x1D);
        Set("WarnFg",           0x92,0x40,0x0E,  0xFC,0xD3,0x4D);
        Set("WarnBg",           0xFE,0xF3,0xC7,  0x33,0x24,0x0E);
        Set("WarnBorder",       0xF5,0x9E,0x0B,  0x92,0x40,0x0E);

        Set("ToastBg",          0xEC,0xFD,0xF5,  0x0E,0x2B,0x20);
        Set("ToastBorder",      0xA7,0xF3,0xD0,  0x1E,0x56,0x41);
        Set("ToastFg",          0x06,0x5F,0x46,  0x6E,0xE7,0xB7);

        Set("ProgressBg",       0xEE,0xF6,0xFF,  0x13,0x26,0x3B);
        Set("ProgressBorder",   0xBB,0xD6,0xF7,  0x24,0x4A,0x73);
        Set("ProgressTitleFg",  0x0B,0x4F,0x8A,  0x93,0xC5,0xFD);
        Set("ProgressDetailFg", 0x36,0x55,0x73,  0xB6,0xD0,0xEC);
        Set("ProgressTrack",    0xD7,0xE7,0xFA,  0x1E,0x37,0x52);

        Set("SegmentTrackBg",   0xEA,0xEE,0xF4,  0x12,0x17,0x1F);
        Set("SegmentThumbBg",   0xFF,0xFF,0xFF,  0x27,0x32,0x42);
        Set("SegmentThumbBorder",0xD5,0xDC,0xE5, 0x3A,0x49,0x5E);

        Set("ContextMenuBg",    0xFF,0xFF,0xFF,  0x1D,0x25,0x30);
        Set("ContextMenuBorder",0xCF,0xD8,0xE3,  0x36,0x44,0x57);
        Set("ScrollThumb",      0xC1,0xCB,0xD8,  0x3D,0x4C,0x61);
        Set("ScrollThumbHover", 0x99,0xA8,0xBA,  0x53,0x66,0x80);
        Set("ScrollTrack",      0xF1,0xF4,0xF8,  0x16,0x1D,0x26);
    }
}
