using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.Runtime.InteropServices;
using static TimeBackup.Storage;

namespace TimeBackup;

public sealed partial class Engine(CancellationToken token,Action<string> progress,Func<bool>? paused=null)
{
    readonly byte[] buffer=new byte[1024*1024];
    readonly Stopwatch timer=Stopwatch.StartNew();
    long next,refresh,pressure,copied,linked,written;
    int rate=64, preference, batch;
    long traffic, windowBytes, windowStart;
    double latency;
    public long ResumedBytes {get; private set;}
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
                progress("资源紧张，暂缓 30 秒");
                if(token.WaitHandle.WaitOne(30000))token.ThrowIfCancellationRequested();
                busy=0;
            }
            pressure=now+2000;
        }
        traffic+=bytes;
        if(now>=refresh){
            var speed=(traffic-windowBytes)*1000d/(Math.Max(1,now-windowStart)*1048576d);
            progress(total>0?$"{pos*100d/total:F1}% · {speed:F1} MiB/s · {name}":$"已处理 {copied+linked:N0} 个文件 · {name}");
            windowBytes=traffic;windowStart=now;refresh=now+500;
        }
        // Charge elapsed work against both budgets. Only sleep in batches (Windows timer granularity).
        int perSecond=rate switch {<=8=>250,<=16=>600,<=64=>3000,_=>10000};
        next=Math.Max(next,now*1000-50000)+(bytes==0?1000000/perSecond:bytes*1000000L/(rate*1048576L));
        if(bytes==0&&++batch%16!=0)return;
        long wait=next/1000-now;
        if(wait>=12&&token.WaitHandle.WaitOne((int)Math.Min(wait,250)))token.ThrowIfCancellationRequested();
    }
    public static IEnumerable<Entry> Entries(string root,Entry folder,CancellationToken ct=default,int skip=0)
    {
        var target=Directory.GetParent(CheckDir(root))!.Parent!.FullName;
        using var catalog=new DirectoryIndex(target);
        foreach(var item in catalog.Children(Path.GetFileName(root),folder.Index,ct,skip))yield return item;
    }
    public static IEnumerable<Entry> ListFolder(Plan p,Snapshot snapshot,string[] path,CancellationToken ct,int skip)
    {
        CheckRepo(p);
        using var db=new DirectoryIndex(p.Target);
        var parent=Top(snapshot);
        foreach(var name in path){
            ct.ThrowIfCancellationRequested();
            parent=db.Lookup(snapshot.Id,parent.Index,name);
            if(!parent.Folder)throw new IOException("此时间点没有该目录，请返回上一级");
        }
        foreach(var item in db.Children(snapshot.Id,parent.Index,ct,skip))yield return item;
    }

    public static Entry Top(Snapshot s)=>new("files",true,0,s.Start,"",s.RootHash,"root");
    string Transfer(Stream input,string file,string? dest)
    {
        using var output=dest==null?null:new FileStream(dest,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        int count;
        while((count=input.Read(buffer))>0){
            Limit(Path.GetFileName(file),count,input.Position,input.Length);
            output?.Write(buffer,0,count);
            hash.AppendData(buffer,0,count);
        }
        return Convert.ToHexString(hash.GetHashAndReset());
    }
    public long RemovedSnapshots {get;private set;}
    static void CheckQuota(long total,long cap)
    {
        if(cap>0&&total>cap)
            throw new IOException($"本次文件至少需要 {total/1073741824d:N3} GiB，超过空间上限 {cap/1073741824d:N3} GiB。已停止，未删除旧备份。");
    }

    public Snapshot Backup(Plan p)
    {
        preference=p.Speed;
        CheckRepo(p);
        using var pin=Open(p.Target,true);
        using var guard=WriterLock(p.Target);
        var start=DateTime.UtcNow;
        var staging=CheckDir(Directory.CreateDirectory(Path.Combine(p.Target,".staging")).FullName);
        using var stage=new TemporaryTree(staging);
        using var catalog=new DirectoryIndex(p.Target,true);
        catalog.Recover(p,token);
        var pending=CheckDir(Directory.CreateDirectory(stage.Location).FullName);
        catalog.Collect(p);
        // Check the lower bound before writing any data. Counting only changed
        // files could discard history even though the latest tree alone cannot fit.
        if(p.QuotaBytes>0){
            long required=0;
            foreach(var src in p.Sources){
                var dir=CheckDir(src.Path);
                if(DirId(dir)!=src.Identity||Overlap(dir,p.Target))throw new IOException("来源身份不匹配："+dir);
                foreach(var item in new DirectoryInfo(dir).EnumerateFileSystemInfos("*",new EnumerationOptions{
                    RecurseSubdirectories=true,AttributesToSkip=0,IgnoreInaccessible=false,MaxRecursionDepth=180})){
                    token.ThrowIfCancellationRequested();
                    if(item.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("不支持链接目录："+item.FullName);
                    if(item is FileInfo file){
                        required=checked(required+file.Length);
                        CheckQuota(required,p.QuotaBytes);
                    }
                }
            }
        }
        long currentBytes=0;
        catalog.Begin(pending);
        var buckets=new HashSet<string>();
        foreach(var src in p.Sources){
            Limit(src.Alias);
            if(DirId(CheckDir(src.Path))!=src.Identity||Overlap(src.Path,p.Target))throw new IOException("来源路径或身份改变："+src.Path);
            Walk(src.Path,"root",Name(src.Alias),0);
        }
        var digest=catalog.Seal(token);
        var result=new Snapshot(catalog.Id,start,DateTime.UtcNow,p,copied,linked,written,digest);
        result=catalog.PlanRetention(result,pending,token);
        Save(Path.Combine(pending,"snapshot.json"),result);
        CheckRepo(p);
        token.ThrowIfCancellationRequested();
        catalog.MarkPending();
        stage.Publish(Root(p,result.Id),true);
        catalog.Commit(result);
        RemovedSnapshots=catalog.Expired;
        try{
            catalog.ClearPending();
            catalog.Collect(p);
        }catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){
            CacheWarning="快照已提交，部分过期文件待清理，下次备份前重试："+ex.Message;
        }
        FinishCache();
        return result;

        void Walk(string dir,string parent,string alias,int depth)
        {
            if(depth>180)throw new IOException("目录层级过深："+dir);
            using var handle=Open(CheckDir(dir),true);
            var stamp=Directory.GetLastWriteTimeUtc(dir);
            var identity=Stat(handle).Id;
            var folder=catalog.Find(parent,alias);
            if(folder is not {Folder:true}||folder.Identity!=identity){
                folder=new Entry(alias,true,0,stamp,identity,"",Guid.NewGuid().ToString("N"));
                catalog.Put(parent,folder);
            }else if(folder.Modified!=stamp){
                catalog.Put(parent,folder with {Modified=stamp});
            }
            foreach(var f in new DirectoryInfo(dir).EnumerateFileSystemInfos()){
                Limit(f.Name);
                Name(f.Name);
                if((f.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline|FileAttributes.Encrypted|FileAttributes.SparseFile))!=0)
                    throw new IOException("不支持链接、占位、加密或稀疏文件："+f.FullName);
                if(f is DirectoryInfo){
                    Walk(f.FullName,folder.Index,f.Name,depth+1);
                    continue;
                }
                var prior=catalog.Find(folder.Index,f.Name);
                var streams=Streams(f.FullName);
                using var input=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete,1,FileOptions.SequentialScan);
                var info=Stat(input.SafeFileHandle);
                var sourceId=info.Id+"-"+info.Change;
                var size=input.Length;
                currentBytes=checked(currentBytes+size+streams.Sum(x=>x.Length));
                CheckQuota(currentBytes,p.QuotaBytes);
                var modified=File.GetLastWriteTimeUtc(input.SafeFileHandle);
                if(prior is {Folder:false}&&prior.Identity==sourceId&&prior.Length==size&&prior.Modified==modified&&MatchesStreams(f.FullName,streams,prior.Streams)){
                    var before=ObjectFile(p.Target,prior);
                    using var held=Open(before,true);
                    var saved=Stat(held);
                    if(saved.Id!=prior.Index||new FileInfo(before).Length!=size||
                       !File.GetAttributes(before).HasFlag(FileAttributes.ReadOnly)||File.GetLastWriteTimeUtc(before)!=modified)
                        throw new IOException("历史文件异常，请执行完整性检查："+before);
                    if(prior.Streams!=null)CheckOrCopyStreams(before,null,prior.Streams);
                    if(DirId(f.FullName)!=info.Id||Stat(input.SafeFileHandle).Change!=info.Change)throw new IOException("文件已变化："+f.FullName);
                    linked++;
                    continue;
                }
                var objectId=Guid.NewGuid().ToString("N");
                var bucket=Path.Combine(pending,"files",objectId[..2]);
                if(buckets.Add(bucket))Directory.CreateDirectory(bucket);
                var to=Path.Combine(bucket,objectId);
                var hash=CopySource(input,to,sourceId,p.Target,streams);
                if(DirId(f.FullName)!=info.Id||input.Position!=size||input.Length!=size||File.GetLastWriteTimeUtc(input.SafeFileHandle)!=modified||Stat(input.SafeFileHandle).Change!=info.Change)
                    throw new IOException("文件变化："+f.FullName);
                if(size<Block){
                    File.SetLastWriteTimeUtc(to,modified);
                    File.SetAttributes(to,FileAttributes.ReadOnly);
                }
                using var created=Open(to);
                copied++;
                catalog.Put(folder.Index,new Entry(f.Name,false,size,modified,sourceId,hash,Stat(created).Id,streams.Length==0?null:streams,catalog.Id+"."+objectId));
            }
            if(stamp!=Directory.GetLastWriteTimeUtc(dir))throw new IOException("备份期间目录发生变化，请重试："+dir);
        }
    }

    public (int Done,int Skipped) Export(Plan current,Snapshot s,string[] path,Entry[] selected,string? output,bool keepBoth=false)
    {
        preference=current.Speed;
        CheckRepo(current);
        if(s.Plan.Identity!=current.Identity)throw new IOException("快照与仓库不匹配");
        CheckDir(Root(current,s.Id));
        using var catalog=new DirectoryIndex(current.Target);
        if(output==null)catalog.CheckIndex(s);
        var parent=Top(s);
        foreach(string part in path){
            parent=catalog.Lookup(s.Id,parent.Index,part);
            if(!parent.Folder)throw new IOException("无效快照路径");
        }
        if(output!=null){
            output=CheckDir(output);
            if(Overlap(current.Target,output)||current.Sources.Concat(s.Plan.Sources).Any(x=>Overlap(output,x.Path))||Overlap(Home,output))
                throw new IOException("请选择与来源和备份目录相互独立的文件夹");
        }
        using var targetPin=output==null?null:Open(output,true);
        var chosen=selected.Select(x=>x.Name).ToHashSet(StringComparer.Ordinal);
        int done=0,skipped=0;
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
            if(File.Exists(final)||Directory.Exists(final)){skipped++;continue;}
            using var temp=new TemporaryTree(output);
            string tmp=temp.Location;
            try{
                Visit(e,tmp);
                token.ThrowIfCancellationRequested();
                temp.Publish(final,e.Folder);
                done++;
            }catch(Exception ex) when(ex is not OperationCanceledException){
                throw new IOException($"已完成 {done} 项，跳过 {skipped} 项。{e.Name}：{ex.Message}",ex);
            }
        }

        return (done,skipped);
        void Visit(Entry e,string? to,int depth=0){
            token.ThrowIfCancellationRequested();
            if(depth>180)throw new IOException("目录层级异常");
            Limit(e.Name);
            if(e.Folder){
                if(to!=null)CheckDir(Directory.CreateDirectory(to).FullName);
                foreach(var sub in catalog.Children(s.Id,e.Index,token))Visit(sub,to==null?null:Path.Combine(to,sub.Name),depth+1);
            }else{
                var file=ObjectFile(current.Target,e);
                CheckDir(Path.GetDirectoryName(file)!);
                using var safe=Open(file,true);
                if(Stat(safe).Id!=e.Index)throw new IOException("历史文件身份异常："+file);
                using var stream=File.OpenRead(file);
                if(stream.Length!=e.Length||Transfer(stream,e.Name,to)!=e.Hash)throw new IOException("文件校验失败："+file);
                CheckOrCopyStreams(file,to,e.Streams);
                if(to!=null){
                    using(var read=File.OpenRead(to))
                        if(Transfer(read,e.Name,null)!=e.Hash)throw new IOException("复制后校验失败："+to);
                    File.SetLastWriteTimeUtc(to,e.Modified);
                }
            }
        }
    }
}
