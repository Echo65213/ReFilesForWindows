using System.Buffers;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using static TimeBackup.Storage;

namespace TimeBackup;

public sealed record EngineProgress(
    string Message,
    long DoneFiles=0,
    long TotalFiles=0,
    double? FilePercent=null,
    double SpeedMiBps=0,
    string CurrentFile="",
    bool Scanning=false,
    bool Finalizing=false)
{
    public double? OverallPercent=>!Scanning&&TotalFiles>0?Math.Clamp(DoneFiles*100d/TotalFiles,0,100):null;
}

public sealed partial class Engine(CancellationToken token,Action<string> progress,Func<bool>? paused=null)
{
    sealed class SourceFileException(string kind,string message,bool retryable,bool missing=false,Exception? inner=null) : IOException(message,inner)
    {
        public string Kind {get;}=kind;
        public bool Retryable {get;}=retryable;
        public bool Missing {get;}=missing;
    }

    const int BufferSize=1024*1024;
    const FileAttributes UnsupportedFile=FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Encrypted|FileAttributes.SparseFile;
    byte[] buffer=[];
    readonly Stopwatch timer=Stopwatch.StartNew();
    readonly List<BackupIssue> lastIssues=[];
    long next,refresh,pressure,copied,linked,carried,skipped,written,totalFiles;
    int rate=64, preference, batch;
    long traffic, windowBytes, windowStart;
    double latency;
    public Action<EngineProgress>? DetailedProgress {get;set;}
    public long ResumedBytes {get; private set;}
    public long RemovedSnapshots {get; private set;}
    public IReadOnlyList<BackupIssue> LastIssues=>lastIssues;
    public int[] RetryDelaysMs {get;set;}=[150,350,700];

    [StructLayout(LayoutKind.Sequential)]
    struct LastInput { public uint Size,Tick; }
    [DllImport("user32.dll")] static extern bool GetLastInputInfo(ref LastInput data);
    void Measure(long start)
    {
        double ms=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        latency=Math.Max(ms,latency*.92);
    }
    [StructLayout(LayoutKind.Sequential)]
    struct Memory { public uint Size,Load; public ulong Total,Available,Page,Free,Virtual,FreeVirtual,Extended; }
    [DllImport("kernel32.dll")] static extern bool GlobalMemoryStatusEx(ref Memory data);
    [DllImport("kernel32.dll")] static extern bool GetSystemTimes(out long idle,out long kernel,out long user);
    long oldIdle,oldTime;
    int busy;
    void Limit(string name,int bytes=0,long pos=0,long total=0)
    {
        token.ThrowIfCancellationRequested();
        while(paused?.Invoke()==true)if(token.WaitHandle.WaitOne(250))token.ThrowIfCancellationRequested();
        long now=timer.ElapsedMilliseconds;
        if(now>=pressure){
            var m=new Memory{Size=(uint)Marshal.SizeOf<Memory>()};
            bool free=GlobalMemoryStatusEx(ref m)&&m.Available>1536UL*1024*1024;
            if(GetSystemTimes(out var idle,out var kernel,out var user)){
                var delta=kernel+user-oldTime;
                var cpu=oldTime==0||delta<=0?0:1.0-(idle-oldIdle)/(double)delta;
                busy=cpu>.90?busy+1:0;
                oldTime=kernel+user;oldIdle=idle;
                free&=cpu<.75;
            }
            var input=new LastInput{Size=8};
            bool inactive=GetLastInputInfo(ref input)&&unchecked((uint)Environment.TickCount-input.Tick)>90000;
            int budget=preference switch {1=>16,2=>320,_=>inactive?160:64};
            rate=!free?8:latency>100?Math.Min(16,budget):latency>40?Math.Min(32,budget):budget;
            latency=0;
            if(busy>=2||m.Available is >0 and <805306368){
                EmitProgress(L10n.T("资源紧张，暂缓 30 秒","System busy, backing off for 30s"),null,0,"",scanning:false,finalizing:false);
                if(token.WaitHandle.WaitOne(30000))token.ThrowIfCancellationRequested();
                busy=0;
            }
            pressure=now+2000;
        }
        traffic+=bytes;
        if(now>=refresh){
            var speed=(traffic-windowBytes)*1000d/(Math.Max(1,now-windowStart)*1048576d);
            long done=copied+linked+carried+skipped;
            double? filePct=total>0?Math.Clamp(pos*100d/total,0,100):(totalFiles>0?100d:null);
            string msg=total>0
                ?$"{filePct:F1}% · {speed:F1} MiB/s · {name}"
                :totalFiles>0
                    ?L10n.T($"已处理 {done:N0} / {Math.Max(totalFiles,done):N0} 个文件 · {name}",$"Processed {done:N0} / {Math.Max(totalFiles,done):N0} files · {name}")
                    :L10n.T($"已处理 {done:N0} 个文件 · {name}",$"Processed {done:N0} files · {name}");
            EmitProgress(msg,filePct,speed,name,scanning:false,finalizing:false);
            windowBytes=traffic;windowStart=now;refresh=now+150;
        }
        // Charge elapsed work against both budgets. Only sleep in batches (Windows timer granularity).
        int perSecond=rate switch {<=8=>250,<=16=>600,<=64=>3000,_=>10000};
        next=Math.Max(next,now*1000-50000)+(bytes==0?1000000/perSecond:bytes*1000000L/(rate*1048576L));
        if(bytes==0&&++batch%16!=0)return;
        long wait=next/1000-now;
        if(wait>=12&&token.WaitHandle.WaitOne((int)Math.Min(wait,250)))token.ThrowIfCancellationRequested();
    }

    void WaitIfPaused()
    {
        token.ThrowIfCancellationRequested();
        while(paused?.Invoke()==true)if(token.WaitHandle.WaitOne(250))token.ThrowIfCancellationRequested();
    }

    void EmitProgress(string message,double? filePercent,double speedMiBps,string currentFile,bool scanning,bool finalizing)
    {
        progress(message);
        if(DetailedProgress==null)return;
        long done=copied+linked+carried+skipped;
        long total=scanning?totalFiles:Math.Max(totalFiles,done);
        DetailedProgress(new EngineProgress(message,done,total,filePercent,speedMiBps,currentFile,scanning,finalizing));
    }

    static int Win32Code(Exception ex)=>((uint)ex.HResult>>16)==0x8007?(ex.HResult&0xFFFF):0;

    static SourceFileException ClassifySourceError(Exception ex,string logicalPath)
    {
        if(ex is SourceFileException sfe)return sfe;
        int code=Win32Code(ex);
        if(ex is FileNotFoundException or DirectoryNotFoundException||code is 2 or 3)
            return new SourceFileException("文件已移除",L10n.T("扫描期间文件已不存在","File disappeared during scan"),retryable:false,missing:true,inner:ex);
        if(code is 32 or 33)
            return new SourceFileException("文件被占用",L10n.T("文件正被其他程序独占占用，无法读取","File is exclusively locked by another program"),retryable:true,missing:false,inner:ex);
        if(ex is UnauthorizedAccessException||code==5)
            return new SourceFileException("权限不足",L10n.T("读取文件权限不足或被安全策略阻止","Access denied or blocked by security policy"),retryable:true,missing:false,inner:ex);
        if(ex is EndOfStreamException)
            return new SourceFileException("持续写入",L10n.T("备份期间文件长度持续变化","File size kept changing during backup"),retryable:true,missing:false,inner:ex);
        return new SourceFileException("读取异常",ex.Message,retryable:true,missing:false,inner:ex);
    }

    static bool IsMissingError(Exception ex)
    {
        int code=Win32Code(ex);
        return ex is FileNotFoundException or DirectoryNotFoundException||code is 2 or 3;
    }

    public static IEnumerable<Entry> Entries(string root,Entry folder,CancellationToken ct=default,int skip=0)
    {
        var target=Directory.GetParent(CheckDir(root))!.Parent!.FullName;
        using var catalog=DirectoryIndex.OpenReader(target);
        foreach(var item in catalog.Children(Path.GetFileName(root),folder.Index,ct,skip))yield return item;
    }
    public static IEnumerable<Entry> ListFolder(Plan p,Snapshot snapshot,string[] path,CancellationToken ct,int skip,int limit=-1,string filter="",int sort=0,bool descending=false)
    {
        CheckRepo(p);
        using var db=DirectoryIndex.OpenReader(p.Target);
        var parent=Top(snapshot);
        foreach(var name in path){
            ct.ThrowIfCancellationRequested();
            parent=db.Lookup(snapshot.Id,parent.Index,name);
            if(!parent.Folder)throw new IOException(L10n.T("此时间点没有该目录，请返回上一级","This folder does not exist at this snapshot; please go up"));
        }
        foreach(var item in db.Children(snapshot.Id,parent.Index,ct,skip,limit,filter,sort,descending))yield return item;
    }

    public static int FindEntryOffset(Plan p,Snapshot snapshot,string[] path,string targetName,CancellationToken ct,string filter="",int sort=0,bool descending=false)
    {
        CheckRepo(p);
        using var db=DirectoryIndex.OpenReader(p.Target);
        var parent=Top(snapshot);
        foreach(var name in path){
            ct.ThrowIfCancellationRequested();
            parent=db.Lookup(snapshot.Id,parent.Index,name);
            if(!parent.Folder)return -1;
        }
        return db.ChildOffset(snapshot.Id,parent.Index,targetName,ct,filter,sort,descending);
    }

    public static Entry Top(Snapshot s)=>new("files",true,0,s.Start,"",s.RootHash,"root");
    string Transfer(Stream input,string file,string? dest,bool sourceInput=false)
    {
        using var output=dest==null?null:new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        while(true){
            int count;
            if(sourceInput){
                try{count=input.Read(buffer,0,BufferSize);}
                catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,file);}
            }else count=input.Read(buffer,0,BufferSize);
            if(count<=0)break;
            Limit(Path.GetFileName(file),count,input.Position,input.Length);
            output?.Write(buffer,0,count);
            hash.AppendData(buffer,0,count);
        }
        output?.Flush(true);
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    static void CheckQuota(long total,long cap)
    {
        if(cap>0&&total>cap)
            throw new IOException(L10n.T(
                $"本次文件至少需要 {total/1073741824d:N3} GiB，超过空间上限 {cap/1073741824d:N3} GiB。已停止，未删除旧备份。",
                $"This backup requires at least {total/1073741824d:N3} GiB, exceeding the {cap/1073741824d:N3} GiB quota. Stopped without deleting older backups."));
    }

    void VerifyHistoryObject(DirectoryIndex catalog,string target,Entry prior)
    {
        var before=ObjectFile(target,prior);
        using var held=Open(before,true);
        var saved=Stat(held);
        if(saved.Id!=prior.Index||new FileInfo(before).Length!=prior.Length||
           !File.GetAttributes(before).HasFlag(FileAttributes.ReadOnly)||File.GetLastWriteTimeUtc(before)!=prior.Modified)
            throw new IOException(L10n.T("历史文件异常，请执行完整性检查：","Historical object mismatch, please run integrity verification: ")+before);
        if(!catalog.IsVerified(prior,saved.Change)){
            using var input=File.OpenRead(before);
            if(Transfer(input,prior.Name,null)!=prior.Hash||Stat(held).Change!=saved.Change)
                throw new IOException(L10n.T("历史文件校验失败：","Historical file checksum mismatch: ")+before);
            catalog.RecordVerified(prior,saved.Change);
        }
        CheckOrCopyStreams(before,null,prior.Streams);
    }

    public Snapshot Backup(Plan p)
    {
        buffer=ArrayPool<byte>.Shared.Rent(BufferSize);
        try{return BackupCore(p);}
        finally{ArrayPool<byte>.Shared.Return(buffer);buffer=[];}
    }

    Snapshot BackupCore(Plan p)
    {
        preference=p.Speed;
        lastIssues.Clear();
        copied=linked=carried=skipped=written=0;
        RemovedSnapshots=0;
        ResumedBytes=0;
        CacheWarning=null;
        if(p.Sources.Length==0)throw new IOException(L10n.T("当前为仅恢复模式，未配置备份来源。请先在设置中添加来源文件夹。","Currently in restore-only mode with no source folders. Add source folders in Settings first."));
        foreach(var rule in p.Excludes??DefaultExcludes){
            if(IsUniversalExclude(rule))
                throw new IOException(L10n.T("请先在设置中移除可能排除全部内容的规则：","Remove the rule that could exclude all content in Settings: ")+rule);
        }
        CheckRepo(p);
        using var pin=Open(p.Target,true);
        using var guard=WriterLock(p.Target);
        var start=DateTime.UtcNow;
        foreach(var src in p.Sources){
            var dir=CheckDir(src.Path);
            if(DirId(dir)!=src.Identity||Overlap(dir,p.Target))throw new IOException(L10n.T("来源路径或身份改变：","Source folder path or identity changed: ")+src.Path);
        }
        Action<string> vssProgress=msg=>EmitProgress(msg,null,0,"",scanning:true,finalizing:false);
        using ShadowSet? shadow=p.UseVss?ShadowSet.Create(p.Sources.Select(x=>x.Path),token,vssProgress):null;
        var staging=CheckDir(Directory.CreateDirectory(Path.Combine(p.Target,".staging")).FullName);
        using var stage=new TemporaryTree(staging);
        using var catalog=new DirectoryIndex(p.Target,true);
        catalog.Recover(p,token);
        CleanInterruptedBackup(p.Target,staging);
        var pending=CheckDir(Directory.CreateDirectory(stage.Location).FullName);
        catalog.Collect(p);
        var excludeMatcher=new ExcludeMatcher(p.Excludes??DefaultExcludes,p.ExcludedFolders);
        // Pre-scan all sources once to count total files for accurate overall progress and,
        // when a quota is set, verify the lower bound before writing any data.
        totalFiles=0;
        {
            long required=0,discovered=0,lastScanReport=timer.ElapsedMilliseconds;
            EmitProgress(L10n.T("正在统计待备份文件…","Counting files to back up…"),null,0,"",scanning:true,finalizing:false);
            void PrecheckDir(string logicalDir,string scanDir,int depth)
            {
                if(depth>180)throw new IOException(L10n.T("目录层级过深：","Directory nesting too deep: ")+logicalDir);
                IEnumerator<FileSystemInfo> enumerator;
                try{
                    enumerator=new DirectoryInfo(scanDir).EnumerateFileSystemInfos("*",new EnumerationOptions{
                        RecurseSubdirectories=false,AttributesToSkip=0,IgnoreInaccessible=false}).GetEnumerator();
                }catch(Exception ex) when(depth>0&&IsMissingError(ex)&&!Directory.Exists(scanDir)){
                    return;
                }
                using(enumerator){
                    while(true){
                        bool hasNext;
                        try{hasNext=enumerator.MoveNext();}
                        catch(Exception ex) when(depth>0&&IsMissingError(ex)&&!Directory.Exists(scanDir)){break;}
                        if(!hasNext)break;
                        var item=enumerator.Current;
                        WaitIfPaused();
                        bool isDir=item is DirectoryInfo;
                        string? childLogical=isDir||excludeMatcher.NeedsFullPathForFiles?Path.Combine(logicalDir,item.Name):null;
                        if(excludeMatcher.Matches(item.Name,isDir,childLogical))continue;
                        if(isDir){
                            if(item.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                            if(!IsSafeName(item.Name)){discovered++;continue;}
                            PrecheckDir(childLogical!,item.FullName,depth+1);
                        }else{
                            discovered++;
                            if(p.QuotaBytes>0&&item is FileInfo file&&(item.Attributes&UnsupportedFile)==0&&IsSafeName(item.Name)){
                                try{
                                    required=checked(required+file.Length);
                                    CheckQuota(required,p.QuotaBytes);
                                }catch(FileNotFoundException){}
                            }
                        }
                        long now=timer.ElapsedMilliseconds;
                        if(now-lastScanReport>=150){
                            totalFiles=discovered;
                            EmitProgress(L10n.T($"正在统计待备份文件… 已发现 {discovered:N0} 个",$"Counting files… {discovered:N0} found"),null,0,item.Name,scanning:true,finalizing:false);
                            lastScanReport=now;
                        }
                    }
                }
            }
            foreach(var src in p.Sources){
                string logicalRoot=shadow!=null?src.Path:CheckDir(src.Path);
                PrecheckDir(logicalRoot,shadow?.Map(src.Path)??logicalRoot,0);
            }
            totalFiles=discovered;
            EmitProgress(L10n.T($"开始备份，共 {totalFiles:N0} 个文件…",$"Starting backup ({totalFiles:N0} files)…"),0,0,"",scanning:false,finalizing:false);
        }
        long currentBytes=0;
        int retryBudgetMs=3000;
        catalog.Begin(pending);
        var buckets=new HashSet<string>();
        var finished=new List<(string Key,Entry Item)>();
        foreach(var src in p.Sources){
            Limit(src.Alias);
            if(shadow==null&&(DirId(CheckDir(src.Path))!=src.Identity||Overlap(src.Path,p.Target)))
                throw new IOException(L10n.T("来源路径或身份改变：","Source folder path or identity changed: ")+src.Path);
            Walk(src.Path,"root",Name(src.Alias),0,src.Alias);
        }
        EmitProgress(L10n.T("正在写入快照索引并提交…","Writing snapshot index and committing…"),null,0,"",scanning:false,finalizing:true);
        var digest=catalog.Seal(token);
        var result=new Snapshot(catalog.Id,start,DateTime.UtcNow,p,copied,linked,written,digest,
            Carried:carried,Skipped:skipped,IssuesHash:catalog.IssuesHash,UsedVss:shadow!=null);
        result=catalog.PlanRetention(result,pending,token);
        Save(Path.Combine(pending,"snapshot.json"),result);
        CheckRepo(p);
        token.ThrowIfCancellationRequested();
        catalog.MarkPending();
        stage.Publish(Root(p,result.Id),true);
        catalog.Commit(result);
        if(shadow?.Complete(CancellationToken.None) is string warning)AddWarning(warning);
        RemovedSnapshots=catalog.Expired;
        try{
            catalog.ClearPending();
            catalog.Collect(p);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
            AddWarning(L10n.T("快照已提交，部分过期文件待清理，下次备份前重试：","Snapshot committed; some expired files could not be removed and will be retried next backup: ")+ex.Message);
        }
        FinishCache(catalog,p.Target,finished);
        return result;

        void Walk(string logicalDir,string parent,string alias,int depth,string srcAlias)
        {
            if(depth>180)throw new IOException(L10n.T("目录层级过深：","Directory nesting too deep: ")+logicalDir);
            string readDir=shadow?.Map(logicalDir)??logicalDir;
            Microsoft.Win32.SafeHandles.SafeFileHandle handle;
            try{
                if(shadow==null)CheckDir(logicalDir);
                else if((File.GetAttributes(readDir)&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                    throw new IOException(L10n.T("目录不可用或为链接：","Folder is unavailable or is a symbolic link: ")+logicalDir);
                handle=Open(readDir,true);
            }catch(Exception ex) when(depth>0&&IsMissingError(ex)&&!Directory.Exists(readDir)){
                // Directory was removed concurrently during scan; leave unseen so Seal marks deletion.
                return;
            }
            using(handle){
                var stamp=Directory.GetLastWriteTimeUtc(readDir);
                var identity=Stat(handle).Id;
                var existing=catalog.FindEntry(parent,alias);
                Entry folder;
                if(existing is not {Item.Folder:true}||existing.Value.Item.Identity!=identity){
                    folder=new Entry(alias,true,0,stamp,identity,"",Guid.NewGuid().ToString("N"));
                    catalog.Put(parent,folder);
                }else{
                    folder=existing.Value.Item;
                    catalog.MarkSeen(existing.Value.RowId);
                    if(folder.Modified!=stamp){
                        folder=folder with {Modified=stamp};
                        catalog.Put(parent,folder);
                    }
                }
                // Retry in bounded groups while the parent directory is still pinned.
                var retries=new Queue<string>();
                void DrainRetries()
                {
                    for(int round=0;retries.Count>0;round++){
                        int delay=Math.Clamp(RetryDelaysMs[round],0,retryBudgetMs);
                        if(delay>0&&token.WaitHandle.WaitOne(delay))token.ThrowIfCancellationRequested();
                        retryBudgetMs-=delay;
                        for(int left=retries.Count;left>0;left--){
                            var name=retries.Dequeue();
                            Limit(name);
                            BackupFile(logicalDir,readDir,folder.Index,name,srcAlias,retries,round+1);
                        }
                    }
                }
                var visited=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                IEnumerator<FileSystemInfo> enumerator;
                try{
                    enumerator=new DirectoryInfo(readDir).EnumerateFileSystemInfos().GetEnumerator();
                }catch(Exception ex) when(depth>0&&IsMissingError(ex)&&!Directory.Exists(readDir)){
                    return;
                }
                using(enumerator){
                    while(true){
                        bool hasNext;
                        try{hasNext=enumerator.MoveNext();}
                        catch(Exception ex) when(depth>0&&IsMissingError(ex)&&!Directory.Exists(readDir)){break;}
                        if(!hasNext)break;
                        var f=enumerator.Current;
                        Limit(f.Name);
                        if(!visited.Add(f.Name))continue;
                        bool isDir=f is DirectoryInfo;
                        string? childLogical=isDir||excludeMatcher.NeedsFullPathForFiles?Path.Combine(logicalDir,f.Name):null;
                        if(excludeMatcher.Matches(f.Name,isDir,childLogical))continue;
                        if(isDir){
                            if(f.Attributes.HasFlag(FileAttributes.ReparsePoint))continue;
                            if(!IsSafeName(f.Name)){
                                RecordIsolated(folder.Index,f.Name,childLogical!,srcAlias,"不支持的目录名",
                                    L10n.T("目录名不安全，已跳过该目录及其内容","Unsafe folder name. Skipped this folder and its contents."),null,0);
                                continue;
                            }
                            Walk(childLogical!,folder.Index,f.Name,depth+1,srcAlias);
                            continue;
                        }
                        BackupFile(logicalDir,readDir,folder.Index,f.Name,srcAlias,retries,0);
                        if(retries.Count>=1024)DrainRetries();
                    }
                }
                DrainRetries();
            }
        }

        void BackupFile(string logicalDir,string readDir,string folderIndex,string fileName,string srcAlias,Queue<string> retries,int attempt)
        {
            string logicalPath=Path.Combine(logicalDir,fileName);
            string readPath=Path.Combine(readDir,fileName);
            try{Name(fileName);}
            catch(IOException ex){
                RecordIsolated(folderIndex,fileName,logicalPath,srcAlias,"不支持的文件名",ex.Message,null,0);
                return;
            }

            var existing=catalog.FindEntry(folderIndex,fileName);
            Entry? prior=existing is {Item.Folder:false}?existing.Value.Item:null;
            long priorRow=existing is {Item.Folder:false}?existing.Value.RowId:0;

            {
                string? stagedFile=null;
                long beforeWritten=written;
                try{
                    FileAttributes attr;
                    try{attr=File.GetAttributes(readPath);}
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}
                    if(attr.HasFlag(FileAttributes.Directory))return;
                    if((attr&UnsupportedFile)!=0)
                        throw new SourceFileException("不支持的文件类型",L10n.T("不支持链接、云端占位、加密或稀疏文件","Symbolic links, cloud placeholder, encrypted, or sparse files are not supported"),retryable:false);

                    StreamPart[] streams;
                    try{streams=Streams(readPath);}
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}

                    FileStream input;
                    try{input=new FileStream(readPath,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1,FileOptions.SequentialScan);}
                    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}

                    using(input){
                        (string Id,long Change,uint Links) info;
                        long size;
                        DateTime modified;
                        try{
                            info=Stat(input.SafeFileHandle);
                            size=input.Length;
                            modified=File.GetLastWriteTimeUtc(input.SafeFileHandle);
                        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}

                        var sourceId=info.Id+"-"+info.Change;
                        long fileTotal=checked(size+StreamsLength(streams));
                        CheckQuota(checked(currentBytes+fileTotal),p.QuotaBytes);

                        if(prior!=null&&prior.Identity==sourceId&&prior.Length==size&&prior.Modified==modified&&MatchesStreams(readPath,logicalPath,streams,prior.Streams)){
                            // Verify historical object in repository (unwrapped: target corruption aborts backup).
                            VerifyHistoryObject(catalog,p.Target,prior);
                            bool changed;
                            try{changed=DirId(readPath)!=info.Id||Stat(input.SafeFileHandle).Change!=info.Change;}
                            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}
                            if(changed)throw new SourceFileException("持续写入",L10n.T("备份期间文件发生变化","File changed during backup"),retryable:true);
                            currentBytes=checked(currentBytes+fileTotal);
                            catalog.MarkSeen(priorRow);
                            linked++;
                            return;
                        }

                        var objectId=Guid.NewGuid().ToString("N");
                        var bucket=Path.Combine(pending,"files",objectId[..2]);
                        if(buckets.Add(bucket))Directory.CreateDirectory(bucket);
                        var to=Path.Combine(bucket,objectId);
                        stagedFile=to;
                        var (hash,resumeKey)=CopySource(input,readPath,logicalPath,to,sourceId,p.Target,streams);

                        bool unstable;
                        try{
                            unstable=DirId(readPath)!=info.Id||input.Position!=size||input.Length!=size||
                                File.GetLastWriteTimeUtc(input.SafeFileHandle)!=modified||Stat(input.SafeFileHandle).Change!=info.Change;
                        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){throw ClassifySourceError(ex,logicalPath);}
                        if(unstable)throw new SourceFileException("持续写入",L10n.T("备份期间文件内容持续变化","File content kept changing during backup"),retryable:true);

                        if(size<Block){
                            File.SetLastWriteTimeUtc(to,modified);
                            File.SetAttributes(to,FileAttributes.ReadOnly);
                        }
                        using var created=Open(to);
                        var createdInfo=Stat(created);
                        using(var check=File.OpenRead(to)){
                            if(check.Length!=size||Transfer(check,fileName,null)!=hash)
                                throw new IOException(L10n.T("备份写入校验失败：","Backup write verification failed: ")+logicalPath);
                        }
                        currentBytes=checked(currentBytes+fileTotal);
                        copied++;
                        var entry=new Entry(fileName,false,size,modified,sourceId,hash,createdInfo.Id,streams.Length==0?null:streams,catalog.Id+"."+objectId);
                        catalog.Put(folderIndex,entry);
                        catalog.RecordVerified(entry,createdInfo.Change);
                        if(resumeKey!=null)finished.Add((resumeKey,entry));
                        stagedFile=null;
                        return;
                    }
                }catch(SourceFileException ex){
                    written=beforeWritten;
                    if(stagedFile!=null&&File.Exists(stagedFile))TemporaryTree.Remove(stagedFile);
                    if(ex.Missing&&!File.Exists(readPath)&&!Directory.Exists(readPath))return;
                    if(ex.Retryable&&attempt<RetryDelaysMs.Length&&retryBudgetMs>0){
                        retries.Enqueue(fileName);
                        return;
                    }
                    DiscardResumeCache(p.Target,logicalPath);
                    RecordIsolated(folderIndex,fileName,logicalPath,srcAlias,ex.Kind,ex.Message,prior,priorRow);
                    return;
                }
            }
        }

        void RecordIsolated(string folderIndex,string fileName,string logicalPath,string srcAlias,string kind,string reason,Entry? prior,long priorRow)
        {
            if(prior!=null){
                // Must verify the carried-forward historical object is still intact (fatal if corrupted).
                VerifyHistoryObject(catalog,p.Target,prior);
                long priorBytes=checked(prior.Length+StreamsLength(prior.Streams));
                currentBytes=checked(currentBytes+priorBytes);
                CheckQuota(currentBytes,p.QuotaBytes);
                catalog.MarkSeen(priorRow);
                carried++;
                var issue=new BackupIssue(logicalPath,srcAlias,kind,"沿用历史版本",reason,true);
                catalog.AddIssue(issue);
                lastIssues.Add(issue);
            }else{
                skipped++;
                var issue=new BackupIssue(logicalPath,srcAlias,kind,"未能备份",reason,false);
                catalog.AddIssue(issue);
                lastIssues.Add(issue);
            }
        }
    }

    public (int Done,int Skipped) Export(Plan current,Snapshot s,string[] path,Entry[] selected,string? output,bool keepBoth=false)
    {
        buffer=ArrayPool<byte>.Shared.Rent(BufferSize);
        try{return ExportCore(current,s,path,selected,output,keepBoth);}
        finally{ArrayPool<byte>.Shared.Return(buffer);buffer=[];}
    }

    (int Done,int Skipped) ExportCore(Plan current,Snapshot s,string[] path,Entry[] selected,string? output,bool keepBoth=false)
    {
        preference=current.Speed;
        CheckRepo(current);
        if(s.Plan.Identity!=current.Identity)throw new IOException(L10n.T("快照与仓库不匹配","Snapshot does not match this repository"));
        CheckDir(Root(current,s.Id));
        using var catalog=DirectoryIndex.OpenReader(current.Target);
        if(output==null)catalog.CheckIndex(s);
        var parent=Top(s);
        foreach(string part in path){
            parent=catalog.Lookup(s.Id,parent.Index,part);
            if(!parent.Folder)throw new IOException(L10n.T("无效快照路径","Invalid snapshot path"));
        }
        if(output!=null){
            output=CheckDir(output);
            if(Overlap(current.Target,output)||current.Sources.Concat(s.Plan.Sources).Any(x=>Overlap(output,x.Path))||Overlap(Home,output))
                throw new IOException(L10n.T("请选择与来源和备份目录相互独立的文件夹","Please select a folder separate from all source and backup directories"));
        }
        using var targetPin=output==null?null:Open(output,true);
        var chosen=selected.Select(x=>x.Name).ToHashSet(StringComparer.Ordinal);
        int done=0,skippedCount=0;
        foreach(var chosenName in chosen){
            var e=catalog.Lookup(s.Id,parent.Index,chosenName);
            if(output==null){Visit(e,null);done++;continue;}
            string final=Path.Combine(output,e.Name);
            int suffix=2;
            while(File.Exists(final)||Directory.Exists(final)){
                if(!keepBoth)break;
                string ext=e.Folder?"":Path.GetExtension(e.Name);
                final=Path.Combine(output,e.Name[..(e.Name.Length-ext.Length)]+" ("+(suffix++)+ ")"+ext);
            }
            if(File.Exists(final)||Directory.Exists(final)){skippedCount++;continue;}
            var temp=new TemporaryTree(output);
            string tmp=temp.Location;
            try{
                Visit(e,tmp);
                token.ThrowIfCancellationRequested();
                temp.Publish(final,e.Folder);
                done++;
            }catch(Exception ex){
                var message=ex is OperationCanceledException?L10n.T("复制已取消","Copy cancelled"):
                    L10n.T($"已完成 {done} 项，跳过 {skippedCount} 项。{e.Name}：{ex.Message}",$"Copied {done}, skipped {skippedCount}. {e.Name}: {ex.Message}");
                try{temp.Dispose();}
                catch(Exception cleanup) when(cleanup is IOException or UnauthorizedAccessException){
                    message+=Environment.NewLine+L10n.T("临时副本清理失败：","Temporary copy cleanup failed: ")+cleanup.Message;
                    if(ex is OperationCanceledException)throw new OperationCanceledException(message,ex,token);
                    throw new IOException(message,ex);
                }
                if(ex is OperationCanceledException)throw;
                throw new IOException(message,ex);
            }
        }

        return (done,skippedCount);
        void Visit(Entry e,string? to,int depth=0){
            token.ThrowIfCancellationRequested();
            if(depth>180)throw new IOException(L10n.T("目录层级异常","Invalid directory nesting"));
            Limit(e.Name);
            if(e.Folder){
                if(to!=null)CheckDir(Directory.CreateDirectory(to).FullName);
                foreach(var sub in catalog.Children(s.Id,e.Index,token))Visit(sub,to==null?null:Path.Combine(to,sub.Name),depth+1);
            }else{
                var file=ObjectFile(current.Target,e);
                CheckDir(Path.GetDirectoryName(file)!);
                using var safe=Open(file,true);
                if(Stat(safe).Id!=e.Index)throw new IOException(L10n.T("历史文件身份异常：","Historical file identity mismatch: ")+file);
                using var stream=File.OpenRead(file);
                if(stream.Length!=e.Length||Transfer(stream,e.Name,to)!=e.Hash)throw new IOException(L10n.T("文件校验失败：","File checksum verification failed: ")+file);
                CheckOrCopyStreams(file,to,e.Streams);
                if(to!=null){
                    using(var read=File.OpenRead(to))
                        if(Transfer(read,e.Name,null)!=e.Hash)throw new IOException(L10n.T("复制后校验失败：","Post-copy verification failed: ")+to);
                    File.SetLastWriteTimeUtc(to,e.Modified);
                }
            }
        }
    }
}
