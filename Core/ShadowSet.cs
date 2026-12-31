using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

[assembly: InternalsVisibleTo("Tests")]

namespace TimeBackup;

/// <summary>
/// Native Windows Volume Shadow Copy Service (VSS) wrapper via vssapi.dll COM vtables.
/// Creates a non-persistent VSS_CTX_BACKUP snapshot set across source NTFS volumes and
/// automatically releases it on Dispose without spawning external scripts.
/// </summary>
public sealed class ShadowSet : IDisposable
{
    const int CoInitMultithreaded=0x0;
    const int RpcEChangedMode=unchecked((int)0x80010106);
    const int EAccessDenied=unchecked((int)0x80070005);
    const int VssSAsyncPending=0x00042309;
    const int VssSAsyncFinished=0x0004230A;
    const int VssSAsyncCancelled=0x0004230B;
    const int VssCtxBackup=0;
    const int VssBtCopy=5;
    const int VssObjectSnapshotSet=2;

    [DllImport("ole32.dll")]
    static extern int CoInitializeEx(IntPtr reserved,int coInit);
    [DllImport("ole32.dll")]
    static extern void CoUninitialize();
    [DllImport("shell32.dll")]
    static extern bool IsUserAnAdmin();
    [DllImport("vssapi.dll",EntryPoint="CreateVssBackupComponentsInternal")]
    static extern int CreateVssBackupComponentsInternal(out IntPtr backup);
    [DllImport("vssapi.dll")]
    static extern void VssFreeSnapshotProperties(ref VssSnapshotProp prop);

    [StructLayout(LayoutKind.Sequential)]
    struct VssSnapshotProp
    {
        public Guid SnapshotId;
        public Guid SnapshotSetId;
        public int SnapshotsCount;
        public IntPtr SnapshotDeviceObject;
        public IntPtr OriginalVolumeName;
        public IntPtr OriginatingMachine;
        public IntPtr ServiceMachine;
        public IntPtr ExposedName;
        public IntPtr ExposedPath;
        public Guid ProviderId;
        public int SnapshotAttributes;
        public long CreationTimestamp;
        public int Status;
    }

    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate uint FnRelease(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnNoArg(IntPtr self);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnInit(IntPtr self,IntPtr bstrXml);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnSetBackupState(IntPtr self,[MarshalAs(UnmanagedType.I1)] bool selectComponents,[MarshalAs(UnmanagedType.I1)] bool bootable,int backupType,[MarshalAs(UnmanagedType.I1)] bool partial);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnAsync(IntPtr self,out IntPtr asyncPtr);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnSetContext(IntPtr self,int context);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnStartSet(IntPtr self,out Guid setId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnAddVol(IntPtr self,[MarshalAs(UnmanagedType.LPWStr)] string volume,Guid providerId,out Guid snapId);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnDelete(IntPtr self,Guid sourceId,int objectType,[MarshalAs(UnmanagedType.Bool)] bool force,out int deleted,out Guid nonDeleted);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnGetProps(IntPtr self,Guid snapId,out VssSnapshotProp prop);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnIsVolSupported(IntPtr self,Guid providerId,[MarshalAs(UnmanagedType.LPWStr)] string volume,[MarshalAs(UnmanagedType.Bool)] out bool supported);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnWait(IntPtr self,uint ms);
    [UnmanagedFunctionPointer(CallingConvention.StdCall)]
    delegate int FnQueryStatus(IntPtr self,out int hrResult,IntPtr reserved);

    readonly Dictionary<string,string> volumes;
    readonly int ownerThread;
    IntPtr backup;
    Guid setId;
    bool comInit,writersGathered,prepared,completed,disposed;

    internal ShadowSet(Dictionary<string,string> mappings)
    {
        volumes=new Dictionary<string,string>(mappings,StringComparer.OrdinalIgnoreCase);
        GC.SuppressFinalize(this);
    }

    ShadowSet(IntPtr backup,bool comInit)
    {
        this.backup=backup;
        this.comInit=comInit;
        ownerThread=Environment.CurrentManagedThreadId;
        volumes=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
    }

    ~ShadowSet()=>Dispose();

    public static bool IsElevated=>IsUserAnAdmin();

    public static ShadowSet Create(IEnumerable<string> sourcePaths,CancellationToken token,Action<string>? progress=null)
    {
        var roots=sourcePaths.Select(p=>Path.GetPathRoot(p)??throw new IOException("无效来源卷："+p))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(roots.Length==0)throw new IOException("没有可用于创建卷影快照的来源卷");
        if(!IsElevated)
            throw new IOException("启用 Windows 卷影快照（VSS）需要管理员权限。请右键以管理员身份运行程序，或在设置中关闭 VSS 后重试。");

        int comHr=CoInitializeEx(IntPtr.Zero,CoInitMultithreaded);
        bool initialized=comHr is 0 or 1;
        if(!initialized&&comHr!=RpcEChangedMode)
            throw new IOException($"无法初始化 COM 以启动卷影快照（0x{comHr:X8}）");

        IntPtr ptr=IntPtr.Zero;
        try{
            progress?.Invoke("正在创建卷影快照（VSS）…");
            CheckVss(CreateVssBackupComponentsInternal(out ptr),"创建 VSS 组件");
            var shadow=new ShadowSet(ptr,initialized);
            ptr=IntPtr.Zero;
            initialized=false;
            try{
                shadow.Initialize(roots,token,progress);
                return shadow;
            }catch{
                shadow.Dispose();
                throw;
            }
        }finally{
            if(ptr!=IntPtr.Zero)ReleaseCom(ptr);
            if(initialized)CoUninitialize();
        }
    }

    void Initialize(string[] roots,CancellationToken token,Action<string>? progress)
    {
        token.ThrowIfCancellationRequested();
        CheckVss(Slot<FnInit>(backup,5)(backup,IntPtr.Zero),"初始化 VSS 备份");
        CheckVss(Slot<FnSetContext>(backup,35)(backup,VssCtxBackup),"设置 VSS 上下文");
        CheckVss(Slot<FnSetBackupState>(backup,6)(backup,false,false,VssBtCopy,false),"设置 VSS 备份状态");

        progress?.Invoke("正在准备卷影快照（VSS）…");
        CheckVss(Slot<FnAsync>(backup,9)(backup,out var metaAsync),"收集 VSS 写入器信息");
        WaitAsync(metaAsync,token,"收集 VSS 写入器信息");
        writersGathered=true;

        CheckVss(Slot<FnStartSet>(backup,36)(backup,out setId),"创建 VSS 快照集");
        var snapshotIds=new List<(string Root,Guid Id)>();
        foreach(var root in roots){
            token.ThrowIfCancellationRequested();
            CheckVss(Slot<FnIsVolSupported>(backup,44)(backup,Guid.Empty,root,out var supported),$"检查卷 {root} 是否支持 VSS");
            if(!supported)throw new IOException($"卷 {root} 不支持 Windows 卷影快照（VSS）。");
            CheckVss(Slot<FnAddVol>(backup,37)(backup,root,Guid.Empty,out var snapId),$"添加卷 {root} 到快照集");
            snapshotIds.Add((root,snapId));
        }

        CheckVss(Slot<FnAsync>(backup,14)(backup,out var prepAsync),"通知 VSS 准备备份");
        WaitAsync(prepAsync,token,"通知 VSS 准备备份");
        prepared=true;

        progress?.Invoke("正在生成卷影快照（VSS）…");
        CheckVss(Slot<FnAsync>(backup,38)(backup,out var snapAsync),"生成卷影快照");
        WaitAsync(snapAsync,token,"生成卷影快照");

        foreach(var (root,snapId) in snapshotIds){
            VssSnapshotProp prop=default;
            try{
                CheckVss(Slot<FnGetProps>(backup,42)(backup,snapId,out prop),$"读取卷 {root} 快照属性");
                var device=Marshal.PtrToStringUni(prop.SnapshotDeviceObject);
                if(string.IsNullOrWhiteSpace(device))throw new IOException($"卷 {root} 未返回有效的卷影设备路径");
                volumes[root]=device.TrimEnd('\\');
            }finally{
                VssFreeSnapshotProperties(ref prop);
            }
        }
    }

    public string Map(string path)
    {
        var root=Path.GetPathRoot(path);
        if(string.IsNullOrEmpty(root)||!volumes.TryGetValue(root,out var device))return path;
        var relative=path[root.Length..].TrimStart('\\');
        return relative.Length==0?device+"\\":device+"\\"+relative;
    }

    public void Complete(CancellationToken token)
    {
        if(disposed||backup==IntPtr.Zero||!prepared||completed)return;
        completed=true;
        try{
            int hr=Slot<FnAsync>(backup,27)(backup,out var doneAsync);
            if(hr>=0&&doneAsync!=IntPtr.Zero)WaitAsync(doneAsync,token,"完成 VSS 备份");
        }catch{}
    }

    public void Dispose()
    {
        if(disposed)return;
        disposed=true;
        GC.SuppressFinalize(this);
        try{
            if(backup!=IntPtr.Zero){
                if(prepared&&!completed){
                    try{Slot<FnNoArg>(backup,15)(backup);}catch{}
                }
                if(setId!=Guid.Empty){
                    try{Slot<FnDelete>(backup,39)(backup,setId,VssObjectSnapshotSet,true,out _,out _);}catch{}
                    setId=Guid.Empty;
                }
                if(writersGathered){
                    try{Slot<FnNoArg>(backup,12)(backup);}catch{}
                    writersGathered=false;
                }
                ReleaseCom(backup);
                backup=IntPtr.Zero;
            }
        }finally{
            if(comInit){
                comInit=false;
                if(Environment.CurrentManagedThreadId==ownerThread)CoUninitialize();
            }
        }
    }

    static T Slot<T>(IntPtr obj,int index) where T : Delegate
    {
        var vtbl=Marshal.ReadIntPtr(obj);
        var fn=Marshal.ReadIntPtr(vtbl,index*IntPtr.Size);
        return Marshal.GetDelegateForFunctionPointer<T>(fn);
    }

    static void ReleaseCom(IntPtr obj)
    {
        if(obj!=IntPtr.Zero)Slot<FnRelease>(obj,2)(obj);
    }

    static void WaitAsync(IntPtr asyncPtr,CancellationToken token,string step)
    {
        if(asyncPtr==IntPtr.Zero)return;
        try{
            var wait=Slot<FnWait>(asyncPtr,4);
            var query=Slot<FnQueryStatus>(asyncPtr,5);
            var cancel=Slot<FnNoArg>(asyncPtr,3);
            var deadline=Environment.TickCount64+300_000;
            while(true){
                if(token.IsCancellationRequested){
                    try{cancel(asyncPtr);}catch{}
                    token.ThrowIfCancellationRequested();
                }
                if(Environment.TickCount64>deadline){
                    try{cancel(asyncPtr);}catch{}
                    throw new IOException($"卷影快照（VSS）{step}超时，已取消操作。");
                }
                CheckVss(wait(asyncPtr,250),step);
                CheckVss(query(asyncPtr,out int status,IntPtr.Zero),step);
                if(status==VssSAsyncPending)continue;
                if(status is 0 or VssSAsyncFinished)return;
                if(status==VssSAsyncCancelled)throw new IOException($"卷影快照（VSS）{step}被系统取消（0x{status:X8}）。");
                if(status>0)throw new IOException($"卷影快照（VSS）{step}返回异常状态（0x{status:X8}）。");
                CheckVss(status,step);
            }
        }finally{
            ReleaseCom(asyncPtr);
        }
    }

    static void CheckVss(int hr,string step)
    {
        if(hr>=0)return;
        string detail=hr switch{
            EAccessDenied=>"权限不足，启用卷影快照（VSS）需要以管理员身份运行程序",
            unchecked((int)0x80042302)=>"VSS 服务或组件返回错误，请检查 Volume Shadow Copy 服务是否正常",
            unchecked((int)0x80042308)=>"目标卷不存在或未就绪",
            unchecked((int)0x8004230C)=>"当前卷或提供程序不支持卷影快照",
            unchecked((int)0x80042316)=>"系统正在执行另一项卷影快照操作，请稍后重试",
            unchecked((int)0x8004231F)=>"卷影存储空间不足，无法创建快照",
            _=>$"错误代码 0x{hr:X8}"
        };
        throw new IOException($"卷影快照（VSS）{step}失败：{detail}",hr);
    }
}
