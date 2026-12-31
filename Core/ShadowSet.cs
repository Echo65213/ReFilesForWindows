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
        var roots=sourcePaths.Select(p=>Path.GetPathRoot(p)??throw new IOException(L10n.T("无效来源卷：","Invalid source volume: ")+p))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        if(roots.Length==0)throw new IOException(L10n.T("没有可用于创建卷影快照的来源卷","No source volumes available for VSS shadow copy"));
        if(!IsElevated)
            throw new IOException(L10n.T(
                "启用 Windows 卷影快照（VSS）需要管理员权限。请右键以管理员身份运行程序，或在设置中关闭 VSS 后重试。",
                "Windows Volume Shadow Copy (VSS) requires administrator privileges. Run as administrator or disable VSS in Settings."));

        int comHr=CoInitializeEx(IntPtr.Zero,CoInitMultithreaded);
        bool initialized=comHr is 0 or 1;
        if(!initialized&&comHr!=RpcEChangedMode)
            throw new IOException(L10n.T($"无法初始化 COM 以启动卷影快照（0x{comHr:X8}）",$"Failed to initialize COM for VSS (0x{comHr:X8})"));

        IntPtr ptr=IntPtr.Zero;
        try{
            progress?.Invoke(L10n.T("正在创建卷影快照（VSS）…","Creating VSS shadow copy…"));
            CheckVss(CreateVssBackupComponentsInternal(out ptr),L10n.T("创建 VSS 组件","Create VSS components"));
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
        CheckVss(Slot<FnInit>(backup,5)(backup,IntPtr.Zero),L10n.T("初始化 VSS 备份","Initialize VSS backup"));
        CheckVss(Slot<FnSetContext>(backup,35)(backup,VssCtxBackup),L10n.T("设置 VSS 上下文","Set VSS context"));
        CheckVss(Slot<FnSetBackupState>(backup,6)(backup,false,false,VssBtCopy,false),L10n.T("设置 VSS 备份状态","Set VSS backup state"));

        progress?.Invoke(L10n.T("正在准备卷影快照（VSS）…","Preparing VSS shadow copy…"));
        CheckVss(Slot<FnAsync>(backup,9)(backup,out var metaAsync),L10n.T("收集 VSS 写入器信息","Gather VSS writer metadata"));
        WaitAsync(metaAsync,token,L10n.T("收集 VSS 写入器信息","Gather VSS writer metadata"));
        writersGathered=true;

        CheckVss(Slot<FnStartSet>(backup,36)(backup,out setId),L10n.T("创建 VSS 快照集","Start VSS snapshot set"));
        var snapshotIds=new List<(string Root,Guid Id)>();
        foreach(var root in roots){
            token.ThrowIfCancellationRequested();
            CheckVss(Slot<FnIsVolSupported>(backup,44)(backup,Guid.Empty,root,out var supported),L10n.T($"检查卷 {root} 是否支持 VSS",$"Check VSS support on volume {root}"));
            if(!supported)throw new IOException(L10n.T($"卷 {root} 不支持 Windows 卷影快照（VSS）。",$"Volume {root} does not support Windows VSS."));
            CheckVss(Slot<FnAddVol>(backup,37)(backup,root,Guid.Empty,out var snapId),L10n.T($"添加卷 {root} 到快照集",$"Add volume {root} to snapshot set"));
            snapshotIds.Add((root,snapId));
        }

        CheckVss(Slot<FnAsync>(backup,14)(backup,out var prepAsync),L10n.T("通知 VSS 准备备份","Prepare for VSS backup"));
        WaitAsync(prepAsync,token,L10n.T("通知 VSS 准备备份","Prepare for VSS backup"));
        prepared=true;

        progress?.Invoke(L10n.T("正在生成卷影快照（VSS）…","Finalizing VSS shadow copy…"));
        CheckVss(Slot<FnAsync>(backup,38)(backup,out var snapAsync),L10n.T("生成卷影快照","Create shadow copy"));
        WaitAsync(snapAsync,token,L10n.T("生成卷影快照","Create shadow copy"));

        foreach(var (root,snapId) in snapshotIds){
            VssSnapshotProp prop=default;
            try{
                CheckVss(Slot<FnGetProps>(backup,42)(backup,snapId,out prop),L10n.T($"读取卷 {root} 快照属性",$"Read snapshot properties for {root}"));
                var device=Marshal.PtrToStringUni(prop.SnapshotDeviceObject);
                if(string.IsNullOrWhiteSpace(device))throw new IOException(L10n.T($"卷 {root} 未返回有效的卷影设备路径",$"Volume {root} did not return a valid shadow device path"));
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

    public string? Complete(CancellationToken token)
    {
        if(disposed||backup==IntPtr.Zero||!prepared||completed)return null;
        // The SQLite commit is durable. Report writer/cleanup failures without replaying the backup.
        var warnings=new List<string>();
        try{
            CheckVss(Slot<FnAsync>(backup,27)(backup,out var doneAsync),L10n.T("通知写入器","Notify writers"));
            WaitAsync(doneAsync,token,L10n.T("完成 VSS 备份","Complete VSS backup"));
            completed=true;
        }catch(Exception ex){warnings.Add(ex.Message);}
        if(setId!=Guid.Empty){
            try{
                CheckVss(Slot<FnDelete>(backup,39)(backup,setId,VssObjectSnapshotSet,true,out _,out _),
                    L10n.T("释放本次快照集","Release current shadow set"));
                setId=Guid.Empty;
            }catch(Exception ex){warnings.Add(ex.Message);}
        }
        return warnings.Count==0?null:L10n.T("备份已提交，VSS 警告：","Backup committed with VSS warnings: ")+string.Join(" · ",warnings);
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
        if(asyncPtr==IntPtr.Zero)throw new IOException(step+L10n.T("：缺少异步操作句柄",": missing async operation handle"));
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
                    throw new IOException(L10n.T($"卷影快照（VSS）{step}超时，已取消操作。",$"VSS operation '{step}' timed out and was cancelled."));
                }
                CheckVss(wait(asyncPtr,250),step);
                CheckVss(query(asyncPtr,out int status,IntPtr.Zero),step);
                if(status==VssSAsyncPending)continue;
                if(status is 0 or VssSAsyncFinished)return;
                if(status==VssSAsyncCancelled)throw new IOException(L10n.T($"卷影快照（VSS）{step}被系统取消（0x{status:X8}）。",$"VSS operation '{step}' was cancelled by the system (0x{status:X8})."));
                if(status>0)throw new IOException(L10n.T($"卷影快照（VSS）{step}返回异常状态（0x{status:X8}）。",$"VSS operation '{step}' returned an unexpected status (0x{status:X8})."));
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
            EAccessDenied=>L10n.T("权限不足，启用卷影快照（VSS）需要以管理员身份运行程序","Access denied; administrator privileges are required for VSS"),
            unchecked((int)0x80042302)=>L10n.T("VSS 服务或组件返回错误，请检查 Volume Shadow Copy 服务是否正常","VSS service returned an error; check the Volume Shadow Copy service"),
            unchecked((int)0x80042308)=>L10n.T("目标卷不存在或未就绪","Target volume does not exist or is not ready"),
            unchecked((int)0x8004230C)=>L10n.T("当前卷或提供程序不支持卷影快照","This volume or provider does not support shadow copies"),
            unchecked((int)0x80042316)=>L10n.T("系统正在执行另一项卷影快照操作，请稍后重试","Another shadow copy operation is already in progress; try again later"),
            unchecked((int)0x8004231F)=>L10n.T("卷影存储空间不足，无法创建快照","Insufficient shadow copy storage space"),
            _=>L10n.T($"错误代码 0x{hr:X8}",$"Error code 0x{hr:X8}")
        };
        throw new IOException(L10n.T($"卷影快照（VSS）{step}失败：{detail}",$"VSS '{step}' failed: {detail}"),hr);
    }
}
