using System.Diagnostics;
using System.Security.Cryptography;
using TimeBackup;
using static TimeBackup.Storage;

if(args.Length!=1||!int.TryParse(args[0],out int gib)||gib is <1 or >100)
    throw new ArgumentException("指定测试大小 1-100 GiB。需要临时盘可用空间超过两倍测试大小加 20 GiB。");
var length=(long)gib<<30;
var temp=Path.GetFullPath(Path.GetTempPath());
if(new DriveInfo(temp[..3]).AvailableFreeSpace<length*2+(20L<<30))throw new IOException("测试空间不足");
var root=Path.Combine(temp,"TimeBackupBench_"+Guid.NewGuid().ToString("N"));
if(Directory.Exists(root))throw new IOException("目录冲突");
Directory.CreateDirectory(root);
Console.WriteLine(root);
try{
    var source=Directory.CreateDirectory(Path.Combine(root,"source")).FullName;
    var repo=Directory.CreateDirectory(Path.Combine(root,"repo")).FullName;
    var file=Path.Combine(source,"large.bin");
    using(var f=new FileStream(file,FileMode.CreateNew)){
        f.Write(RandomNumberGenerator.GetBytes(1<<20));
        f.SetLength(length);
        f.Flush(true);
    }
    var plan=Configure(repo,[source],0,20,false) with {Speed=2};
    var watch=Stopwatch.StartNew();
    long log=-1;
    void Progress(string s){
        var slot=watch.ElapsedMilliseconds/15000;
        if(slot!=log){Console.WriteLine($"{watch.Elapsed.TotalSeconds:F1}s  {s}");log=slot;}
    }
    var snap=new Engine(default,Progress).Backup(plan);
    var elapsed=watch.Elapsed.TotalSeconds;
    if(snap.Written!=length||snap.Copied!=1)throw new Exception("写入总量不匹配");
    Console.WriteLine($"BACKUP {length} bytes {elapsed:F2}s {length/1048576d/elapsed:F2} MiB/s");
    var snapshot=Root(plan,snap.Id);
    var folder=Engine.Entries(snapshot,Engine.Top(snap)).Single();
    var data=Engine.Entries(snapshot,folder).Single();
    var copy=ObjectFile(plan.Target,data);
    using(var fs=File.OpenRead(copy)){
        if(fs.Length!=length||Convert.ToHexString(SHA256.HashData(fs))!=data.Hash)throw new Exception("校验失败");
    }
    Console.WriteLine($"VERIFY OK {watch.Elapsed.TotalSeconds-elapsed:F2}s");
    watch.Restart();
    var next=new Engine(default,_=>{}).Backup(plan);
    if(next.Linked!=1||next.Written!=0||DirId(copy)!=DirId(ObjectFile(plan.Target,Engine.Entries(Root(plan,next.Id),folder).Single())))throw new Exception("复用失败");
    Console.WriteLine($"REUSE OK {watch.Elapsed.TotalSeconds:F3}s PEAK_WS {Process.GetCurrentProcess().PeakWorkingSet64/1048576d:F1} MiB");
}finally{
    if(Path.GetDirectoryName(root)!=Path.TrimEndingDirectorySeparator(temp))throw new Exception("临时目录异常");
    foreach(var f in Directory.EnumerateFiles(root,"*",new EnumerationOptions{RecurseSubdirectories=true,AttributesToSkip=FileAttributes.ReparsePoint,IgnoreInaccessible=false}))
        if(File.GetAttributes(f).HasFlag(FileAttributes.ReadOnly))File.SetAttributes(f,FileAttributes.Normal);
    Directory.Delete(root,true);
    Console.WriteLine("CLEAN OK");
}
