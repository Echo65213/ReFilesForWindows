using TimeBackup;
using static TimeBackup.Storage;
using static TimeBackup.Engine;
string sandbox=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"TimeBackupTest_"+Guid.NewGuid().ToString("N"))).FullName;
string Dir(string name)=>Directory.CreateDirectory(Path.Combine(sandbox,name)).FullName;
var a=Dir("A 中文");var b=Dir("B");var c=Dir("C");var target=Dir("仓库");var output=Dir("导出");
Dir(@"C\空目录");
var keep=Path.Combine(a,"keep.txt");var edit=Path.Combine(a,"edit.txt");var del=Path.Combine(b,"del.txt");
File.WriteAllText(keep,"abc");File.WriteAllText(edit,"old");File.WriteAllText(del,"del");
void Check(bool test,string title){if(!test)throw new Exception(title);Console.WriteLine("PASS "+title);}
void Reject(Action action,string title){try{action();}catch(IOException){Check(true,title);return;}throw new Exception(title);}
Engine Job()=>new(CancellationToken.None,_=>{});
Reject(()=>Configure(a,[a],60,20,false),"拒绝来源与目标重叠");
Reject(()=>CheckDir(Path.GetPathRoot(sandbox)+@"\"),"多余反斜杠的磁盘根目录返回路径校验错误");
Check(ValidateFileExclude("/*/*").Error!=null&&ValidateFileExclude("/*/*.*").Error!=null&&
    IsUniversalExclude("/*/*.*")&&ValidateFileExclude("/src/*").Error==null&&ValidateFileExclude("/src/*.*").Error==null,
    "拦截全路径通配并保留指定文件夹的通配规则");
{
    var homes=new[]{Dir("Alpha"),Dir("Beta"),Dir("Zeta")};
    var original=Configure(Dir("SwitchRepo"),homes,0,0,false);
    foreach(var source in homes)File.WriteAllText(Path.Combine(source,"a.txt"),"before");
    Job().Backup(original);
    var remaining=Configure(original.Target,homes.Skip(1),0,0,false);
    foreach(var source in remaining.Sources)File.WriteAllText(Path.Combine(source.Path,"a.txt"),"after");
    var changed=Job().Backup(remaining);
    Check(remaining.Sources.All(s=>HistoryOffset(remaining,s,true,changed.Id,default)==0),
        "移出来源后剩余两个来源的更新都进入变化时间轴");
    Reject(()=>Job().Backup(remaining with {Excludes=["/*/*"]}),"旧计划的全排除规则不能发布空快照");
    var moved=Path.Combine(sandbox,"MovedRepo");
    Directory.Move(original.Target,moved);
    var opened=OpenExisting(moved);
    var selected=Entries(Root(opened,changed.Id),Top(changed)).ToArray();
    Check(Job().Export(opened,changed,[],selected,null)==(2,0),"仓库路径变化后校验当前仓库");
    var dbDir=Path.Combine(moved,"database");
    Directory.Move(dbDir,dbDir+"_old");
    using(var locked=File.Open(Path.Combine(Root(opened,changed.Id),"snapshot.json"),FileMode.Open,FileAccess.Read,FileShare.None))
        Reject(()=>History(opened).ToArray(),"快照头被锁时重建失败");
    Check(File.Exists(DirectoryIndex.Pending(moved))&&History(opened).Count()==2&&!File.Exists(DirectoryIndex.Pending(moved)),
        "快照头解锁后浏览自动重试索引重建");
    Directory.Move(dbDir,dbDir+"_second");
    using(var empty=new DirectoryIndex(moved,true))empty.ClearPending();
    Check(HistorySources(opened,default).Length==3&&History(opened).Count()==2,
        "旧版遗留的无标记空索引可在仅恢复模式下自动重建");
}
{
    var src=Dir("OfflineSrc");
    var offline=Path.Combine(src,"large.dat");
    using(var stream=File.Create(offline))stream.SetLength(4<<20);
    File.SetAttributes(offline,FileAttributes.Offline);
    File.WriteAllText(Path.Combine(src,"normal.txt"),"saved");
    var plan=Configure(Dir("OfflineRepo"),[src],0,0,false) with {QuotaBytes=1<<20};
    var snap=Job().Backup(plan);
    Check(snap.Skipped==1&&snap.Copied==1&&File.ReadAllText(At(snap,@"OfflineSrc\normal.txt"))=="saved",
        "脱机文件逻辑大小超出配额时仍备份普通文件并记录跳过项");
    var unsafeDir=@"\\?\"+Path.Combine(src,"aux");
    Directory.CreateDirectory(unsafeDir);
    try{
        var partial=Job().Backup(plan);
        Check(partial.Skipped==2&&partial.Linked==1&&Issues(plan,partial.Id).Any(x=>x.Kind=="不支持的目录名"),
            "保留设备名目录被隔离并记录，其他文件正常复用");
    }finally{Directory.Delete(unsafeDir,false);}
}
{
    var src=Dir("PruneOne");
    File.WriteAllBytes(Path.Combine(src,"large.bin"),new byte[2<<20]);
    var before=Configure(Dir("PruneBoundary"),[src,Dir("PruneTwo")],0,0,false);
    Job().Backup(before);
    var after=before with {Excludes=["large.bin"],QuotaBytes=1<<20};
    var boundary=Job().Backup(after);
    var migrated=Job().Migrate(after,Dir("PruneMoved"));
    Check(boundary.First==2&&HistoryOffset(migrated,after.Sources[0],true,boundary.Id,default)==0&&
        HistoryOffset(migrated,after.Sources[1],true,boundary.Id,default)==-1,
        "配额淘汰后迁移保留纯排除变化且不误标其他来源");
}
var p=Configure(target,[a,b,c],60,20,false);
var first=Job().Backup(p);
Check(first.Copied==3&&first.Written==9&&first.Linked==0,"全量");
var time=File.GetLastWriteTimeUtc(edit);
File.WriteAllText(edit,"new");File.SetLastWriteTimeUtc(edit,time);
File.Delete(del);File.WriteAllText(Path.Combine(c,"add.txt"),"add");
var second=Job().Backup(p);
Check(second.Copied==2&&second.Linked==1&&second.Written==6,"同长同修改时间，删除和新增");
var third=Job().Backup(p);
Check(third.Linked==3&&third.Written==0,"无变化");
var searchPlan=Configure(Dir("搜索仓库"),[Dir("来源甲"),Dir("来源乙")],0,20,false);
var fileA=Path.Combine(Dir(@"来源甲\子目录"),"a.txt");
var fileB=Path.Combine(Dir("来源乙"),"A.txt");
File.WriteAllText(fileA,"早上");
File.WriteAllText(fileB,"另一份");
var searchEarly=Job().Backup(searchPlan);
File.WriteAllText(fileA,"下午修改");
File.Delete(fileB);
Job().Backup(searchPlan);
var latest=Job().Backup(searchPlan);
var hits=SearchHistory(searchPlan,"a.txt",true,0,100,default);
Check(hits.Length==3&&hits[0].Snapshot.Id==latest.Id&&hits.Count(h=>h.FullPath==fileA)==2&&hits.Single(h=>h.FullPath==fileB).Snapshot.Id==searchEarly.Id,"跨来源、子目录和全部时间点，含已删除及未变化文件");
var oldHit=hits.Single(h=>h.Snapshot.Id==searchEarly.Id&&h.FullPath==fileA);
var searchOut=Dir("搜索导出");
Check(Job().Export(searchPlan,oldHit.Snapshot,oldHit.Parts,[oldHit.Item],searchOut)==(1,0)&&File.ReadAllText(Path.Combine(searchOut,"a.txt"))=="早上","按搜索结果复制指定历史版本");
Check(SearchHistory(searchPlan,".txt",false,2,2,default).Select(x=>x.FullPath).SequenceEqual(hits.Skip(2).Select(x=>x.FullPath))&&SearchHistory(searchPlan,".txt",true,0,2,default).Length==0&&SearchHistory(searchPlan,"%",false,0,2,default).Length==0,"全局搜索分页、完整匹配和特殊字符");
File.SetLastWriteTimeUtc(fileA,DateTime.UtcNow.AddDays(-1));
var touched=Job().Backup(searchPlan);
var merged=SearchHistory(searchPlan,"a.txt",true,0,1,default);
Check(merged.Single().Snapshot.Id==touched.Id&&SearchHistory(searchPlan,"a.txt",true,1,10,default).Length==2,"同内容仅时间戳变化，合并后分页并保留最近时间");
File.WriteAllText(fileA,"早上");
File.WriteAllText(fileB,"早上");
Job().Backup(searchPlan);
Check(SearchHistory(searchPlan,"a.txt",true,0,10,default).Length==5,"改回原内容、删除后重建和不同路径的相同内容分别显示");
File.WriteAllText(fileA+":note","附加内容");
Job().Backup(searchPlan);
Check(SearchHistory(searchPlan,"a.txt",true,0,10,default).Length==6,"仅附加流改变也保留不同版本");
string At(Snapshot s,string path){
    var e=Top(s);
    foreach(var part in path.Split('\\')){
        var found=Entries(Root(s.Plan,s.Id),e).SingleOrDefault(x=>x.Name==part);
        if(found==null)return "";
        e=found;
    }
    return ObjectFile(s.Plan.Target,e);
}
Check(DirId(keep)!=DirId(At(first,@"A 中文\keep.txt"))&&DirId(At(first,@"A 中文\keep.txt"))==DirId(At(third,@"A 中文\keep.txt")),"源隔离和对象复用");
Check(!File.Exists(At(second,@"B\del.txt"))&&File.ReadAllText(At(first,@"B\del.txt"))=="del","删除保留历史");
var all=Entries(Root(p,first.Id),Top(first)).ToArray();
Reject(()=>Job().Export(p,first,[],all,a),"拒绝原地复制");
Check(Job().Export(p,first,[],all,output)==(3,0)&&Directory.Exists(Path.Combine(output,@"C\空目录")),"目录和空目录复制");
string copy=Path.Combine(output,@"A 中文\edit.txt");
Check(File.ReadAllText(copy)=="old","取回旧版本");
File.WriteAllText(copy,"modified");
Check(File.ReadAllText(edit)=="new"&&File.ReadAllText(At(first,@"A 中文\edit.txt"))=="old","独立副本");
var previewItem=Entries(Root(p,first.Id),all.Single(x=>x.Name=="A 中文")).Single(x=>x.Name=="edit.txt");
var previewFirst=Job().PreparePreview(p,first,["A 中文"],previewItem);
var previewSecond=Job().PreparePreview(p,second,["A 中文"],previewItem);
Check(Path.GetFileName(previewFirst)=="edit.txt"&&previewFirst!=previewSecond&&File.ReadAllText(previewFirst)=="old"&&
    File.ReadAllText(previewSecond)=="new"&&File.GetAttributes(previewFirst).HasFlag(FileAttributes.ReadOnly),
    "默认打开使用所选时间点的独立只读副本，同名旧版互不覆盖");
File.SetAttributes(previewFirst,FileAttributes.Normal);
File.WriteAllText(previewFirst,"local edit");
Check(File.ReadAllText(edit)=="new"&&File.ReadAllText(At(first,@"A 中文\edit.txt"))=="old","编辑临时副本不影响原件和历史对象");
var cleanupRoot=Dir("PreviewCleanup");
var cleanupDir=Path.Combine(cleanupRoot,Path.GetFileName(Path.GetDirectoryName(previewSecond)!));
Directory.Move(Path.GetDirectoryName(previewSecond)!,cleanupDir);
var foreign=Path.Combine(cleanupDir,"keep.txt");
File.WriteAllText(foreign,"keep");
File.SetAttributes(foreign,FileAttributes.ReadOnly);
Engine.CleanPreviews(cleanupRoot,DateTime.UtcNow.AddDays(1));
Check(File.Exists(foreign)&&!File.Exists(Path.Combine(cleanupDir,"edit.txt")),"过期清理只删除原临时文件");
Check(Job().Export(p,first,[],all,output)==(0,3),"冲突跳过");
Check(Job().Export(p,first,[],all,output,true)==(3,0),"冲突保留两份");
using(var locked=File.Open(edit,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    var lockedEngine=new Engine(CancellationToken.None,_=>{}){RetryDelaysMs=[10,20]};
    var partial=lockedEngine.Backup(p);
    Check(partial.Partial&&partial.Carried==1&&partial.Skipped==0&&partial.Linked==2&&partial.Copied==0,"锁定已有文件时隔离异常并沿用历史版本");
    Check(File.ReadAllText(At(partial,@"A 中文\edit.txt"))=="new","沿用历史版本仍可读取上次有效内容");
    var partialIssues=Issues(p,partial.Id);
    Check(partialIssues.Length==1&&partialIssues[0].KeptHistory&&partialIssues[0].Action=="沿用历史版本"&&partialIssues[0].Path==edit,"异常明细写入 SQLite 并记录路径与处理结果");
    Job().Export(p,partial,[],Entries(Root(p,partial.Id),Top(partial)).ToArray(),null);
}
Check(History(p).Count()==4,"部分成功正常发布新时间点");
Check(!Directory.EnumerateFileSystemEntries(Path.Combine(target,".staging")).Any(),"部分成功后清理暂存区");
var cts=new CancellationTokenSource();
try{new Engine(cts.Token,_=>cts.Cancel()).Backup(p);throw new Exception("未取消");}catch(OperationCanceledException){}
Check(History(p).Count()==4&&!Directory.EnumerateFileSystemEntries(Path.Combine(target,".staging")).Any(),"取消不发布且清理暂存区");
File.WriteAllText(edit+":test","stream");
File.WriteAllText(edit+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n");
File.WriteAllText(edit+":空","");
var ads=Job().Backup(p);
var adsFile=At(ads,@"A 中文\edit.txt");
Check(File.ReadAllText(adsFile+":test")=="stream"&&File.ReadAllText(adsFile+":空")=="","中文、空及自定义附加流");
var topAds=Entries(Root(p,ads.Id),Top(ads)).Single(x=>x.Name=="A 中文");
var one=Entries(Root(p,ads.Id),topAds).Single(x=>x.Name=="edit.txt");
var exported=Dir("streams");
Check(Job().Export(p,ads,["A 中文"],[one],exported)==(1,0)&&File.ReadAllText(Path.Combine(exported,"edit.txt:Zone.Identifier"))==File.ReadAllText(edit+":Zone.Identifier"),"复制保留 Zone.Identifier");
var previewStream=Job().PreparePreview(p,ads,["A 中文"],one);
Check(File.ReadAllText(previewStream+":Zone.Identifier")==File.ReadAllText(edit+":Zone.Identifier"),"打开时保留原文件的下载来源标记");
Check(Job().Backup(p).Linked==3,"附加流内容相同时可复用");
File.WriteAllText(edit+":test","update");
var changedAds=Job().Backup(p);
Check(changedAds.Copied==1&&File.ReadAllText(adsFile+":test")=="stream"&&File.ReadAllText(At(changedAds,@"A 中文\edit.txt")+":test")=="update","仅修改附加流时保留历史");
File.SetAttributes(adsFile,FileAttributes.Normal);
File.WriteAllText(adsFile+":test","broken");
Reject(()=>Job().Export(p,ads,["A 中文"],[one],null),"发现同长度附加流损坏");
Check(File.GetAttributes(At(first,@"A 中文\keep.txt")).HasFlag(FileAttributes.ReadOnly),"历史只读属性未更改");
var damaged=At(first,@"A 中文\edit.txt");
File.SetAttributes(damaged,FileAttributes.Normal);File.WriteAllText(damaged,"bad");
Reject(()=>Job().Export(p,first,[],all,null),"检测内容损坏");
Reject(()=>Job().PreparePreview(p,first,["A 中文"],previewItem),"正文损坏时禁止打开临时副本");
Console.WriteLine("Test sandbox: "+sandbox);

var many=Dir("many");
var manyPlan=Configure(Dir("many_repo"),[many],0,0,false) with {Speed=2};
var clock=System.Diagnostics.Stopwatch.StartNew();
for(int i=0;i<5000;i++)File.WriteAllText(Path.Combine(many,$"测'{i}.txt"),i.ToString());
var baseline=Job().Backup(manyPlan);
Check(baseline.Copied==5000,"五千文件建库");
File.WriteAllText(Path.Combine(many,"测'0.txt"),"changed");
File.Delete(Path.Combine(many,"测'9.txt"));
var inc=Job().Backup(manyPlan);
Check(inc.Linked==4998&&inc.Copied==1,"持久化 SQLite 索引比对，含中文和引号");
Console.WriteLine("many files seconds: "+clock.Elapsed.TotalSeconds);
var big=Dir("big");
var file=Path.Combine(big,"sample.bin");
var bp=Configure(Dir("big_repo"),[big],0,0,false) with {Speed=2};
using(var stream=File.Create(file)){
    stream.SetLength(96L<<20);
    stream.Write("original"u8);
}
File.WriteAllText(file+":note","large-note");
void Interrupt(){
    using var stop=new CancellationTokenSource();
    var path=Path.Combine(bp.Target,".resume");
    var task=Task.Run(()=>{
        while(!stop.IsCancellationRequested){
            if(Directory.Exists(path)&&Directory.EnumerateFiles(path,"*.data").Any(f=>new FileInfo(f).Length>=64L<<20)){stop.Cancel();return;}
            Thread.Sleep(2);
        }
    });
    try{new Engine(stop.Token,_=>{}).Backup(bp);throw new Exception("取消未生效");}catch(OperationCanceledException){}
    finally{stop.Cancel();task.Wait();}
    Check(!History(bp).Any(),"未完成断点不可见");
}
Interrupt();
var resumed=Job();
var complete=resumed.Backup(bp);
Check(resumed.ResumedBytes==64L<<20&&complete.Written==(32L<<20)+10,"断点验证后仅写入剩余 32 MiB");
Check(!Directory.EnumerateFiles(Path.Combine(bp.Target,".resume")).Any(),"断点提交后清理");
{
    var cache=Path.Combine(bp.Target,".resume");
    var key=new string('A',64);
    var body=At(complete,@"big\sample.bin");
    var data=Path.Combine(cache,key+".data");
    Link(data,body);
    Save(Path.Combine(cache,key+".json"),new {Source="old",Data=DirId(body),Size=96L<<20,Position=96L<<20,Digest="old"});
    var stage=Directory.CreateDirectory(Path.Combine(bp.Target,".staging",$".timebackup-{Guid.NewGuid():N}.partial")).FullName;
    File.WriteAllText(Path.Combine(stage,"changes.jsonl"),"interrupted");
    File.WriteAllText(Path.Combine(stage,$"snapshot.json.{Guid.NewGuid():N}"),"partial-save");
    var unrelated=Directory.CreateDirectory(Path.Combine(bp.Target,".staging",".timebackup-user.partial")).FullName;
    Job().Backup(bp);
    Check(!File.Exists(data)&&File.Exists(body)&&!Directory.Exists(stage)&&Directory.Exists(unrelated),
        "异常中断后清理已发布硬链接与暂存区，保留历史对象和无关目录");
}
Job().Export(bp,complete,[],Entries(Root(bp,complete.Id),Top(complete)).ToArray(),null);
Check(File.ReadAllText(At(complete,@"big\sample.bin")+":note")=="large-note","大文件断点续传带附加流");
var bigEntry=ListFolder(bp,complete,["big"],default,0,10).Single(x=>x.Name=="sample.bin");
using(var bigIdx=new DirectoryIndex(bp.Target))
using(var bigHandle=Open(ObjectFile(bp.Target,bigEntry))){
    var bigStat=Stat(bigHandle);
    Check(bigStat.Links==1&&bigIdx.IsVerified(bigEntry,bigStat.Change),"大文件清理断点硬链接后校验缓存立即有效，次轮复用无需重读");
}
var reusedBig=Job().Backup(bp);
Check(reusedBig.Linked==1&&reusedBig.Written==0,"大文件可验证、可零写入增量复用");
bp=Configure(Dir("corrupt_repo"),[big],0,0,false) with {Speed=2};
Interrupt();
using(var cached=File.OpenWrite(Directory.GetFiles(Path.Combine(bp.Target,".resume"),"*.data").Single()))cached.WriteByte(89);
var retry=Job();
var retrySnap=retry.Backup(bp);
Check(retrySnap.Written==(96L<<20)+10&&retry.ResumedBytes==0,"损坏断点从头重写");
var retryEntry=ListFolder(bp,retrySnap,["big"],default,0,10).Single(x=>x.Name=="sample.bin");
using(var retryIdx=new DirectoryIndex(bp.Target))
using(var retryHandle=Open(ObjectFile(bp.Target,retryEntry))){
    var retryStat=Stat(retryHandle);
    Check(retryStat.Links==1&&retryIdx.IsVerified(retryEntry,retryStat.Change),"大文件完整重写并清理断点后校验缓存立即有效");
}
bp=Configure(Dir("changed_repo"),[big],0,0,false) with {Speed=2};
Interrupt();
using(var changed=File.OpenWrite(file))changed.WriteByte(41);
Check(Job().Backup(bp).Written==(96L<<20)+10,"源发生变化废弃旧断点");

var changedBeforeCleanupPlan=Configure(Dir("changed_before_resume_cleanup"),[big],0,0,false) with {Speed=2};
var changedBeforeCleanup=Job();
changedBeforeCleanup.DetailedProgress=state=>{
    if(!state.Finalizing)return;
    var data=Directory.GetFiles(Path.Combine(changedBeforeCleanupPlan.Target,".resume"),"*.data").Single();
    var modified=File.GetLastWriteTimeUtc(data);
    File.SetAttributes(data,FileAttributes.Normal);
    using(var altered=File.OpenWrite(data))altered.WriteByte(199);
    File.SetLastWriteTimeUtc(data,modified);
    File.SetAttributes(data,FileAttributes.ReadOnly);
};
changedBeforeCleanup.Backup(changedBeforeCleanupPlan);
Check(!Directory.EnumerateFiles(Path.Combine(changedBeforeCleanupPlan.Target,".resume")).Any(),
    "正文在校验后变化仍可正常清理断点");
Reject(()=>Job().Backup(changedBeforeCleanupPlan),"清理断点时不得更新已变化正文的校验缓存");


// Excel-compatible Open XML fixture. No Office installation or external packages required.
var tableDir=Dir("Excel");
var workbook=Path.Combine(tableDir,"记录.xlsx");
void WriteBook(int rows)
{
    using var fileStream=File.Create(workbook);
    using var zip=new System.IO.Compression.ZipArchive(fileStream,System.IO.Compression.ZipArchiveMode.Create);
    void Part(string name,string text){
        using var writer=new StreamWriter(zip.CreateEntry(name).Open());
        writer.Write(text);
    }
    Part("[Content_Types].xml","""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/></Types>""");
    Part("_rels/.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
    Part("xl/workbook.xml","""<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets><sheet name="记录" sheetId="1" r:id="rId1"/></sheets></workbook>""");
    Part("xl/_rels/workbook.xml.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/></Relationships>""");
    string content=string.Concat(Enumerable.Range(1,rows).Select(i=>$"<row r=\"{i}\"><c r=\"A{i}\"><v>{i}</v></c></row>"));
    Part("xl/worksheets/sheet1.xml",$"<worksheet xmlns=\"http://schemas.openxmlformats.org/spreadsheetml/2006/main\"><sheetData>{content}</sheetData></worksheet>");
}
int Rows(string book){
    using var zip=System.IO.Compression.ZipFile.OpenRead(book);
    using var sheet=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
    return System.Xml.Linq.XDocument.Load(sheet).Descendants().Count(x=>x.Name.LocalName=="row");
}
var tablePlan=Configure(Dir("ExcelRepo"),[tableDir],15,20,false);
WriteBook(1);
var early=Job().Backup(tablePlan);
Check(Job().Backup(tablePlan).Linked==1,"Excel 未修改时复用文件");
WriteBook(2);
var later=Job().Backup(tablePlan);
var earlyRoot=Root(tablePlan,early.Id);
var earlyFolder=Entries(earlyRoot,Top(early)).Single();
var earlyFile=Entries(earlyRoot,earlyFolder).Single();
var restored=Dir("ExcelExport");
Job().Export(tablePlan,early,["Excel"],[earlyFile],restored);
Check(Rows(Path.Combine(restored,"记录.xlsx"))==1&&Rows(workbook)==2&&Rows(At(later,@"Excel\记录.xlsx"))==2,"Excel 取回一行历史版本，当前文件和新版快照仍有两行");


long Metadata(Plan plan)=>Directory.EnumerateFiles(plan.Target,"*",SearchOption.AllDirectories)
    .Where(x=>!x.Contains(@"\files\")).Sum(x=>new FileInfo(x).Length);
var beforeBytes=Metadata(manyPlan);
var rounds=args.Contains("--day")?96:3;
clock.Restart();
for(int i=0;i<rounds;i++){
    var same=Job().Backup(manyPlan);
    if(same.Written!=0||same.Copied!=0||same.Linked!=4999||new FileInfo(Path.Combine(Root(manyPlan,same.Id),"changes.jsonl")).Length!=0)
        throw new Exception("无变化备份产生了额外文件记录");
    if(i%10==9)Console.WriteLine($"round {i+1} {clock.Elapsed.TotalSeconds:F1}s");
}
Console.WriteLine($"No change {rounds} rounds: {clock.Elapsed.TotalSeconds:F2}s metadata +{Metadata(manyPlan)-beforeBytes} bytes");
Check(History(manyPlan).Count()==rounds+2,"无变化仅增加时间点");
Check(Directory.EnumerateFiles(Path.Combine(manyPlan.Target,"versions"),"*",SearchOption.AllDirectories).Count(x=>x.Contains(@"\files\"))==5001,"5000 文件修改一个后始终只有 5001 个对象");
var newest=History(manyPlan).First();
Check(History(manyPlan,rounds+1).Single().Id==baseline.Id,"时间轴分页");
var mroot=Root(manyPlan,newest.Id);
var mf=Entries(mroot,Top(newest)).Single();
Check(Entries(mroot,mf,default,4998).Count()==1,"SQL 目录分页");
var sqlPath=Path.Combine(tablePlan.Target,"database");
Directory.Move(sqlPath,sqlPath+"_saved");
var rebuilt=History(tablePlan).ToArray();
Check(rebuilt.Length==3&&Rows(At(early,@"Excel\记录.xlsx"))==1&&Rows(At(later,@"Excel\记录.xlsx"))==2,"SQLite 丢失后重建所有 Excel 时间点");
var dirToRename=Dir(@"Excel\子目录");
File.WriteAllText(Path.Combine(dirToRename,"旧文件.txt"),"test");
var originalTree=Job().Backup(tablePlan);
Directory.Move(dirToRename,Path.Combine(tableDir,"新目录"));
var renamed=Job().Backup(tablePlan);
Check(At(renamed,@"Excel\子目录")==""&&File.Exists(At(renamed,@"Excel\新目录\旧文件.txt"))&&File.Exists(At(originalTree,@"Excel\子目录\旧文件.txt")),"目录改名旧版本隔离");
var another=Dir("FailAfterWrite");
File.WriteAllText(Path.Combine(another,"a.txt"),"first");
var fatalTargetFile=Path.Combine(another,"b.txt");
File.WriteAllText(fatalTargetFile,"second");
var failing=Configure(Dir("rollback"),[another],0,20,false);
var ok=Job().Backup(failing);
File.WriteAllText(Path.Combine(another,"a.txt"),"changed");
var priorB=At(ok,@"FailAfterWrite\b.txt");
File.SetAttributes(priorB,FileAttributes.Normal);
File.WriteAllText(priorB,"tampered!");
using(var lockedB=File.Open(fatalTargetFile,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
    Reject(()=>new Engine(default,_=>{}){RetryDelaysMs=[10]}.Backup(failing),"历史对象损坏且源文件被锁定时绝不降级跳过，整轮回滚");
File.WriteAllText(priorB,"second");
File.SetLastWriteTimeUtc(priorB,File.GetLastWriteTimeUtc(fatalTargetFile));
File.SetAttributes(priorB,FileAttributes.ReadOnly);
Check(History(failing).Single().Id==ok.Id&&File.ReadAllText(At(ok,@"FailAfterWrite\a.txt"))=="first"&&Job().Backup(failing).Copied==1,"回滚后重试只更新变化项");

var sqlFolder=Path.Combine(tablePlan.Target,"database");
var savedDb=Path.Combine(sandbox,"before-crash.db");
File.Copy(Path.Combine(sqlFolder,"catalog.db"),savedDb);
bool sawPrevious=false;
var pendingCommit=new Engine(default,_=>{
    if(History(tablePlan).First().Id==renamed.Id)sawPrevious=true;
}).Backup(tablePlan);
Check(sawPrevious,"WAL 写事务中仍可读取已提交时间点");
Directory.Move(sqlFolder,sqlFolder+"_after");
Directory.CreateDirectory(sqlFolder);
File.Copy(savedDb,Path.Combine(sqlFolder,"catalog.db"));
File.WriteAllText(Path.Combine(sqlFolder,"publishing"),"1");
Check(History(tablePlan).First().Id==pendingCommit.Id&&!File.Exists(Path.Combine(sqlFolder,"publishing")),"模拟发布后 SQL 提交前中断，自动补齐尾部");
var delta=Path.Combine(Root(tablePlan,pendingCommit.Id),"changes.jsonl");
File.AppendAllText(delta,"corrupted");
Reject(()=>Job().Export(tablePlan,pendingCommit,[],Entries(Root(tablePlan,pendingCommit.Id),Top(pendingCommit)).ToArray(),null),"增量日志损坏被完整性检查识别");


var capDir=Dir("quotaSrc");
var capPlan=Configure(Dir("quotaRepo"),[capDir],0,20,false) with {Speed=2,QuotaBytes=3L<<20};
var stable=Path.Combine(capDir,"shared");
var changing=Path.Combine(capDir,"changing");
File.WriteAllBytes(stable,new byte[512*1024]);
void Change(int value){
    var bytes=new byte[1<<20];
    bytes[0]=(byte)value;
    File.WriteAllBytes(changing,bytes);
}
Change(1);
var q1=Job().Backup(capPlan);
var firstObject=At(q1,@"quotaSrc\changing");
var sharedObject=At(q1,@"quotaSrc\shared");
var q2=Job().Backup(capPlan);
Change(2);
var q3=Job().Backup(capPlan);
Check(History(capPlan).Count()==3,"未满时不删除");
Change(3);
var prune=Job();
var q4=prune.Backup(capPlan);
Check(prune.RemovedSnapshots==2&&History(capPlan).Select(x=>x.Id).SequenceEqual([q4.Id,q3.Id]),"按最早顺序删除到足够为止");
Check(!File.Exists(firstObject)&&File.Exists(sharedObject)&&At(q4,@"quotaSrc\shared")==sharedObject,"只回收无引用对象，保留共享内容");
long RepoSize()=>Directory.EnumerateFiles(capPlan.Target,"*",SearchOption.AllDirectories).Sum(x=>new FileInfo(x).Length);
Check(RepoSize()<=capPlan.QuotaBytes,"清理后文件夹逻辑字节在上限内");
var over=Path.Combine(capDir,"oversize");
File.WriteAllBytes(over,new byte[4<<20]);
Reject(()=>Job().Backup(capPlan),"单次新增超过上限拒绝备份");
Check(History(capPlan).Count()==2&&File.Exists(At(q3,@"quotaSrc\changing")),"超限不删除旧备份");
File.Delete(over);
Reject(()=>Job().Backup(capPlan with {QuotaBytes=1L<<20}),"缩小配额后完整快照无法容纳时拒绝");
var capDb=Path.Combine(capPlan.Target,"database");
Directory.Move(capDb,capDb+"_saved");
Check(History(capPlan).Count()==2&&File.ReadAllBytes(At(q3,@"quotaSrc\changing"))[0]==2&&File.Exists(At(q4,@"quotaSrc\shared")),"清理后重建数据库不复活过期时间点");
Change(4);
var q5=Job().Backup(capPlan);
Check(History(capPlan).Count()==2&&File.Exists(At(q5,@"quotaSrc\shared")),"多次滚动清理仍可引用最早的共享文件");
Directory.Move(capDb,capDb+"_again");
Check(History(capPlan).Count()==2&&File.Exists(At(q5,@"quotaSrc\shared")),"二次清理后重建基线");
var reduced=capPlan with {QuotaBytes=2L<<20};
var only=Job().Backup(reduced);
Check(History(reduced).Select(s=>s.Id).SequenceEqual([only.Id,q5.Id])&&File.Exists(At(only,@"quotaSrc\changing")),"缩小配额后不多删仍能容纳的共享版本");
Change(5);
var lastOnly=Job().Backup(reduced);
Check(History(reduced).Single().Id==lastOnly.Id&&File.ReadAllBytes(At(lastOnly,@"quotaSrc\changing"))[0]==5,"容量仅容纳最新版本时清理全部旧时间点");
Directory.Move(capDb,capDb+"_last");
Check(History(reduced).Single().Id==lastOnly.Id&&File.Exists(At(lastOnly,@"quotaSrc\shared")),"仅余最新版本时仍可重建索引");
Check(SearchHistory(reduced,"shared",true,0,10,default).Single().Snapshot.Id==lastOnly.Id,"清理和重建后搜索只返回仍保留的共享文件版本");
var rollbackPlan=reduced with {QuotaBytes=0};
Change(6);
Job().Backup(rollbackPlan);
Check(History(rollbackPlan).Count()==2,"上限为 0 时不再清理历史");

// === Single-file fault isolation, retry, continuous write, concurrent dir changes, rebuild & VSS ===
var isoDir=Dir("IsoSrc");
var isoRepo=Dir("IsoRepo");
var isoPlan=Configure(isoRepo,[isoDir],15,20,false) with {Speed=2};
var isoKeep=Path.Combine(isoDir,"keep.txt");
var isoOld=Path.Combine(isoDir,"old_locked.txt");
var isoTransient=Path.Combine(isoDir,"transient.txt");
File.WriteAllText(isoKeep,"k1");
File.WriteAllText(isoOld,"v1");
File.WriteAllText(isoTransient,"t1");
var iso1=Job().Backup(isoPlan);
Check(!iso1.Partial&&iso1.Copied==3,"隔离测试首轮完整备份");

// Lock both an existing file and a brand-new file simultaneously.
var isoNewLocked=Path.Combine(isoDir,"new_locked.txt");
File.WriteAllText(isoNewLocked,"brand-new");
File.WriteAllText(isoKeep,"k2");
using(var lockOld=File.Open(isoOld,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
using(var lockNew=File.Open(isoNewLocked,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    var eng=new Engine(default,_=>{}){RetryDelaysMs=[15,25]};
    var iso2=eng.Backup(isoPlan);
    Check(iso2.Partial&&iso2.Copied==1&&iso2.Linked==1&&iso2.Carried==1&&iso2.Skipped==1&&iso2.Scanned==4,"同时锁住新旧文件：正常项更新，旧项沿用，新项跳过");
    Check(File.ReadAllText(At(iso2,@"IsoSrc\old_locked.txt"))=="v1"&&At(iso2,@"IsoSrc\new_locked.txt")=="","锁定已有文件不被误判为删除，未备份新文件不出现在快照中");
    var issues2=Issues(isoPlan,iso2.Id);
    Check(issues2.Length==2&&issues2.Any(x=>x.Path==isoOld&&x.KeptHistory&&x.Action=="沿用历史版本")&&issues2.Any(x=>x.Path==isoNewLocked&&!x.KeptHistory&&x.Action=="未能备份"),"SQLite 记录新旧锁定文件的异常明细与处理结果");
}

// Transient lock released during retry window succeeds with zero issues.
File.WriteAllText(isoTransient,"t2");
using(var tempLock=File.Open(isoTransient,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    var releaser=Task.Run(()=>{Thread.Sleep(80);tempLock.Dispose();});
    var retryEng=new Engine(default,_=>{}){RetryDelaysMs=[50,100,200]};
    var iso3=retryEng.Backup(isoPlan);
    releaser.Wait();
    Check(!iso3.Partial&&iso3.Carried==0&&iso3.Skipped==0&&File.ReadAllText(At(iso3,@"IsoSrc\transient.txt"))=="t2","短暂占用解锁后自动重试成功且无异常记录");
}

// Continuously written file (unstable during backup) is isolated and keeps prior version.
var writerFile=Path.Combine(isoDir,"downloading.bin");
File.WriteAllBytes(writerFile,new byte[4<<20]);
var iso4=Job().Backup(isoPlan);
var stopWriting=new CancellationTokenSource();
var writerStarted=new ManualResetEventSlim(false);
var writerTask=Task.Run(()=>{
    using var fs=new FileStream(writerFile,FileMode.Open,FileAccess.ReadWrite,FileShare.ReadWrite|FileShare.Delete);
    byte b=1;
    writerStarted.Set();
    while(!stopWriting.IsCancellationRequested){
        fs.Position=0;
        fs.WriteByte(b++);
        fs.SetLength((4<<20)+(b%32)*4096);
        fs.Flush();
        Thread.Sleep(5);
    }
});
try{
    writerStarted.Wait();
    Thread.Sleep(30);
    File.WriteAllText(isoKeep,"k3");
    var slowEng=new Engine(default,_=>{}){RetryDelaysMs=[20,30]};
    var iso5=slowEng.Backup(isoPlan with {Speed=1});
    Check(iso5.Partial&&iso5.Carried>=1&&File.ReadAllText(At(iso5,@"IsoSrc\keep.txt"))=="k3"&&File.Exists(At(iso5,@"IsoSrc\downloading.bin")),"持续写入文件不中断整轮，其他文件照常备份且沿用旧版");
    Check(Issues(isoPlan,iso5.Id).Any(x=>x.Path==writerFile&&x.KeptHistory),"持续写入异常明细已记录");
}finally{
    stopWriting.Cancel();
    writerTask.Wait();
}

// Concurrent directory additions and deletions during scan do not abort the backup.
var churnDir=Dir(@"IsoSrc\变动目录");
var churnDel=Path.Combine(churnDir,"gone.txt");
var churnStay=Path.Combine(churnDir,"stay.txt");
File.WriteAllText(churnDel,"bye");
File.WriteAllText(churnStay,"here");
var churnSub=Dir(@"IsoSrc\待删子目录");
File.WriteAllText(Path.Combine(churnSub,"sub.txt"),"sub");
Job().Backup(isoPlan);
bool mutated=false;
var churnSnap=new Engine(default,msg=>{
    if(!mutated){
        mutated=true;
        try{File.Delete(churnDel);}catch{}
        try{File.WriteAllText(Path.Combine(churnDir,"added_mid.txt"),"mid");}catch{}
        try{Directory.Delete(churnSub,true);}catch{}
    }
}).Backup(isoPlan);
Check(File.ReadAllText(At(churnSnap,@"IsoSrc\变动目录\stay.txt"))=="here","备份期间目录增删不再导致整轮失败");
var afterChurn=Job().Backup(isoPlan);
Check(At(afterChurn,@"IsoSrc\变动目录\gone.txt")==""&&File.ReadAllText(At(afterChurn,@"IsoSrc\变动目录\added_mid.txt"))=="mid"&&At(afterChurn,@"IsoSrc\待删子目录\sub.txt")=="","目录增删后已删文件正常记为删除，新增文件正常保存");

// Single-file ACL deny is isolated; inaccessible subdirectory aborts the entire round (never misjudges as deleted).
var aclSub=Dir(@"IsoSrc\权限目录");
var aclFile=Path.Combine(aclSub,"secret.txt");
var aclProtected=Path.Combine(aclSub,"inside.txt");
File.WriteAllText(aclFile,"sec-v1");
File.WriteAllText(aclProtected,"inner-v1");
var aclBase=Job().Backup(isoPlan);
var me=System.Security.Principal.WindowsIdentity.GetCurrent().User!;
var denyFileRule=new System.Security.AccessControl.FileSystemAccessRule(me,System.Security.AccessControl.FileSystemRights.ReadData,System.Security.AccessControl.AccessControlType.Deny);
var fi=new FileInfo(aclFile);
var fileSec=fi.GetAccessControl();
fileSec.AddAccessRule(denyFileRule);
fi.SetAccessControl(fileSec);
try{
    var aclSnap=new Engine(default,_=>{}){RetryDelaysMs=[10]}.Backup(isoPlan);
    Check(aclSnap.Partial&&aclSnap.Carried==1&&File.ReadAllText(At(aclSnap,@"IsoSrc\权限目录\secret.txt"))=="sec-v1","单文件权限不足时隔离并沿用历史版本");
    Check(Issues(isoPlan,aclSnap.Id).Any(x=>x.Path==aclFile&&x.Kind=="权限不足"&&x.KeptHistory),"单文件权限不足记录为权限异常");
}finally{
    fileSec.RemoveAccessRule(denyFileRule);
    fi.SetAccessControl(fileSec);
}
var denyDirRule=new System.Security.AccessControl.FileSystemAccessRule(me,System.Security.AccessControl.FileSystemRights.ListDirectory|System.Security.AccessControl.FileSystemRights.ReadData,System.Security.AccessControl.AccessControlType.Deny);
var di=new DirectoryInfo(aclSub);
var dirSec=di.GetAccessControl();
dirSec.AddAccessRule(denyDirRule);
di.SetAccessControl(dirSec);
int countBeforeAclDir=History(isoPlan).Count();
try{
    bool aborted=false;
    try{new Engine(default,_=>{}){RetryDelaysMs=[10]}.Backup(isoPlan);}
    catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){aborted=true;}
    Check(aborted&&History(isoPlan).Count()==countBeforeAclDir,"子目录不可读时整轮停止，绝不把目录内文件误判为删除");
}finally{
    dirSec.RemoveAccessRule(denyDirRule);
    di.SetAccessControl(dirSec);
}

// Quota pruning + carried-forward historical file + SQLite rebuild preserves both file and issues!
var isoCapDir=Dir("IsoQuotaSrc");
var isoCapPlan=Configure(Dir("IsoQuotaRepo"),[isoCapDir],0,20,false) with {Speed=2,QuotaBytes=3L<<20};
var isoLockedShared=Path.Combine(isoCapDir,"locked_shared.bin");
var isoChurnFile=Path.Combine(isoCapDir,"churn.bin");
File.WriteAllBytes(isoLockedShared,Enumerable.Repeat((byte)7,512*1024).ToArray());
void WriteChurn(byte v){File.WriteAllBytes(isoChurnFile,Enumerable.Repeat(v,1<<20).ToArray());}
WriteChurn(1);
var iq1=Job().Backup(isoCapPlan);
var iq2=Job().Backup(isoCapPlan);
WriteChurn(2);
var iq3=Job().Backup(isoCapPlan);
WriteChurn(3);
Snapshot iq4;
using(var holdLocked=File.Open(isoLockedShared,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    var eng=new Engine(default,_=>{}){RetryDelaysMs=[10]};
    iq4=eng.Backup(isoCapPlan);
    Check(eng.RemovedSnapshots>0&&iq4.Partial&&iq4.Carried==1,"配额清理期间锁定文件仍沿用历史且不被误删");
    Check(File.ReadAllBytes(At(iq4,@"IsoQuotaSrc\locked_shared.bin"))[0]==7,"清理最早快照后，被沿用的锁定文件对象仍完整可读");
}
var iqDb=Path.Combine(isoCapPlan.Target,"database");
Directory.Move(iqDb,iqDb+"_saved");
var iqRebuilt=History(isoCapPlan).ToArray();
Check(iqRebuilt.First().Id==iq4.Id&&iqRebuilt.First().Partial&&iqRebuilt.First().Carried==1,"清理后重建 SQLite 仍保留部分成功状态与计数");
var iqIssuesAfterRebuild=Issues(isoCapPlan,iq4.Id);
Check(iqIssuesAfterRebuild.Length==1&&iqIssuesAfterRebuild[0].Path==isoLockedShared&&iqIssuesAfterRebuild[0].KeptHistory,"清理后重建 SQLite 仍完整保留异常文件明细");
Check(File.ReadAllBytes(At(iq4,@"IsoQuotaSrc\locked_shared.bin"))[0]==7,"清理并重建索引后仍可取回沿用历史版本");
var iqIssueFile=Path.Combine(Root(isoCapPlan,iq4.Id),"issues.jsonl");
File.AppendAllText(iqIssueFile,"corrupt");
Reject(()=>Job().Export(isoCapPlan,iq4,[],Entries(Root(isoCapPlan,iq4.Id),Top(iq4)).ToArray(),null),"异常明细日志被篡改时完整性检查报错");

// Local run log works independently even when backup target is offline/missing.
var tempRunLog=Path.Combine(sandbox,"local-runs.jsonl");
RecordRun(new RunRecord(DateTime.UtcNow.AddMinutes(-2),DateTime.UtcNow.AddMinutes(-1),@"Z:\OfflineRepo","Success","snap1",10,1,9,0,0,1024,false,"完成"),tempRunLog);
RecordRun(new RunRecord(DateTime.UtcNow,DateTime.UtcNow,@"Z:\OfflineRepo","Failed","",0,0,0,0,0,0,false,"备份盘已断开"),tempRunLog);
var loadedRuns=LoadRuns(@"Z:\OfflineRepo",tempRunLog);
Check(loadedRuns.Length==2&&loadedRuns[0].Status=="Failed"&&loadedRuns[0].Message=="备份盘已断开","本机失败日志在备份盘断开时仍可正常读取");

// VSS path mapping & non-administrator rejection path.
var mockShadow=new ShadowSet(new Dictionary<string,string>{[@"D:\"]=@"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy9"});
Check(mockShadow.Map(@"D:\文档\子目录\a.txt")==@"\\?\GLOBALROOT\Device\HarddiskVolumeShadowCopy9\文档\子目录\a.txt"&&
      mockShadow.Map(@"C:\Other\b.txt")==@"C:\Other\b.txt","VSS 卷影设备路径映射正确");
if(!ShadowSet.IsElevated){
    int beforeVss=History(isoPlan).Count();
    try{
        Job().Backup(isoPlan with {UseVss=true});
        throw new Exception("非管理员启用 VSS 未报错");
    }catch(IOException ex) when(ex.Message.Contains("管理员")||ex.Message.Contains("administrator",StringComparison.OrdinalIgnoreCase)){
        Check(History(isoPlan).Count()==beforeVss,"VSS 非管理员路径明确拒绝且不产生快照");
    }
}

// Exclusion rules (wildcards, folder-only rules, locked excluded files ignored) & Snapshot.HasChanges.
var exSrc=Dir("ExcludeSrc");
var exRepo=Dir("ExcludeRepo");
var exKeep=Path.Combine(exSrc,"keep.txt");
var exTmp=Path.Combine(exSrc,"downloading.crdownload");
var exModules=Dir(@"ExcludeSrc\node_modules");
var exPkg=Path.Combine(exModules,"pkg.js");
var exFileNamedModules=Path.Combine(exSrc,"node_modules_note.txt");
File.WriteAllText(exKeep,"ok");
File.WriteAllText(exTmp,"partial");
File.WriteAllText(exPkg,"module");
File.WriteAllText(exFileNamedModules,"keep-me");
var exPlan=Configure(exRepo,[exSrc],0,20,false) with {Speed=2,Excludes=ParseExcludes("*.crdownload; node_modules/")};
Snapshot exSnap1;
using(var lockedTmp=File.Open(exTmp,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    exSnap1=Job().Backup(exPlan);
}
Check(!exSnap1.Partial&&exSnap1.Copied==2&&exSnap1.HasChanges&&At(exSnap1,@"ExcludeSrc\keep.txt")!=""&&At(exSnap1,@"ExcludeSrc\node_modules_note.txt")!=""&&At(exSnap1,@"ExcludeSrc\downloading.crdownload")==""&&At(exSnap1,@"ExcludeSrc\node_modules\pkg.js")=="","排除规则跳过匹配文件、目录及被锁定的排除项");
var exSnapNoChange=Job().Backup(exPlan);
Check(!exSnapNoChange.HasChanges&&exSnapNoChange.Copied==0&&exSnapNoChange.Linked==2,"无变化快照 HasChanges 为 false");
File.Delete(exFileNamedModules);
var exSnapDeleteOnly=Job().Backup(exPlan);
Check(exSnapDeleteOnly.HasChanges&&exSnapDeleteOnly.Copied==0&&exSnapDeleteOnly.Linked==1,"仅删除文件的快照 HasChanges 为 true");

// Built-in default exclusions split into file extensions + global /name/ cache folders, while leaving /target/ and /out/ opt-in.
Check(IsExcluded("~$季度报表.docx",false,DefaultExcludes)&&
      IsExcluded("movie.td",false,DefaultExcludes)&&
      IsExcluded("a.pyc",false,DefaultExcludes)&&
      IsExcluded("Main.class",false,DefaultExcludes)&&
      IsExcluded("Thumbs.db",false,DefaultExcludes)&&
      IsExcluded("node_modules",true,DefaultExcludes)&&
      IsExcluded("obj",true,DefaultExcludes)&&
      IsExcluded("CacheClip",true,DefaultExcludes)&&
      IsExcluded("Catalog Previews.lrdata",true,DefaultExcludes)&&
      !IsExcluded("node_modules",false,DefaultExcludes)&&
      !IsExcluded("target",true,DefaultExcludes)&&
      !IsExcluded("out",true,DefaultExcludes)&&
      IsExcluded("target",true,["/target/"])&&
      !IsExcluded("target",false,["/target/"])&&
      IsExcluded("target",true,["/target"])&&
      NormalizeDirNameExclude("target")=="/target/"&&
      NormalizeDirNameExclude("/target/")=="/target/"&&
      NormalizeDirNameExclude("node_modules/")=="/node_modules/"&&
      NormalizeDirNameExclude("a/b")=="/a/b/"&&
      NormalizeDirNameExclude("/a/b/")=="/a/b/"&&
      NormalizeDirNameExclude(@"D:\a\b")==null&&
      NormalizeFileExclude("src\\*.txt")=="/src/*.txt"&&
      NormalizeFileExclude("/src/*.txt")=="/src/*.txt"&&
      NormalizeFileExclude("table1.*")=="table1.*"&&
      NormalizeFileExclude("/mydb/table1.*")=="/mydb/table1.*"&&
      IsExcluded("table1.MYD",false,["table1.*"])&&
      IsExcluded("table1.frm",false,["table1.*"])&&
      !IsExcluded("table1_log.MYD",false,["table1.*"])&&
      IsExcluded("table1.MYI",false,["/mydb/table1.*"],null,@"D:\mysql\mydb\table1.MYI")&&
      !IsExcluded("table1.MYI",false,["/mydb/table1.*"],null,@"D:\mysql\other\table1.MYI")&&
      ValidateFileExclude("**/*.txt").Error!=null&&
      ValidateFileExclude("*.*").Error!=null&&
      ValidateFileExclude("*.").Error!=null&&
      ValidateFileExclude("\"*.txt\"").Error!=null&&
      ValidateFileExclude("../a.txt").Error!=null&&
      ValidateFileExclude("/a//b.txt").Error!=null&&
      ValidateDirNameExclude("/*/").Error!=null&&
      ValidateDirNameExclude("/a/**/b/").Error!=null&&
      ValidateDirNameExclude("/a//b/").Error!=null&&
      ValidateDirNameExclude("../b/").Error!=null&&
      !IsExcluded("character.obj",false,DefaultExcludes)&&
      !IsExcluded("季度报表.docx",false,DefaultExcludes)&&
      !IsExcluded("Program.cs",false,DefaultExcludes)&&
      !IsExcluded("Cargo.lock",false,DefaultExcludes),"默认排除、多级路径规范化及无效通配符校验全部准确");

// Multi-level folder (/a/b/ skips a/b but keeps c/b) and multi-level file wildcard (/src/*.txt skips src/*.txt but keeps other/*.txt & root .txt).
var multiExSrc=Dir("MultiExSrc");
var multiExRepo=Dir("MultiExRepo");
var multiAB=Dir(@"MultiExSrc\a\b");
var multiCB=Dir(@"MultiExSrc\c\b");
var multiSubAB=Dir(@"MultiExSrc\proj\a\b");
var multiSrcDir=Dir(@"MultiExSrc\src");
var multiOtherDir=Dir(@"MultiExSrc\other");
File.WriteAllText(Path.Combine(multiAB,"skip-ab.txt"),"skip-ab");
File.WriteAllText(Path.Combine(multiSubAB,"skip-sub-ab.txt"),"skip-sub-ab");
File.WriteAllText(Path.Combine(multiCB,"keep-cb.txt"),"keep-cb");
File.WriteAllText(Path.Combine(multiSrcDir,"skip-src.txt"),"skip-src-txt");
File.WriteAllText(Path.Combine(multiSrcDir,"keep-src.cs"),"keep-src-cs");
File.WriteAllText(Path.Combine(multiOtherDir,"keep-other.txt"),"keep-other-txt");
File.WriteAllText(Path.Combine(multiExSrc,"keep-root.txt"),"keep-root-txt");
var multiExPlan=Configure(multiExRepo,[multiExSrc],0,20,false) with {
    Speed=2,
    QuotaBytes=20*1024*1024,
    Excludes=ParseExcludes("/a/b/; /src/*.txt")
};
var multiExSnap=Job().Backup(multiExPlan);
Check(!multiExSnap.Partial&&multiExSnap.Copied==4&&
      At(multiExSnap,@"MultiExSrc\a\b\skip-ab.txt")==""&&
      At(multiExSnap,@"MultiExSrc\proj\a\b\skip-sub-ab.txt")==""&&
      At(multiExSnap,@"MultiExSrc\c\b\keep-cb.txt")!=""&&
      At(multiExSnap,@"MultiExSrc\src\skip-src.txt")==""&&
      At(multiExSnap,@"MultiExSrc\src\keep-src.cs")!=""&&
      At(multiExSnap,@"MultiExSrc\other\keep-other.txt")!=""&&
      At(multiExSnap,@"MultiExSrc\keep-root.txt")!="",
      "多级目录 /a/b/ 不误杀 /c/b/，多级文件通配符 /src/*.txt 不误杀其他目录 .txt 与同目录非 .txt");

// Exact absolute-path folder exclusions skip only the specified folder (both in quota precheck and Walk) while keeping same-named folders elsewhere.
var exFolderSrc=Dir("ExcludeFolderSrc");
var exFolderRepo=Dir("ExcludeFolderRepo");
var exProjATarget=Dir(@"ExcludeFolderSrc\projA\target");
var exProjATargetNested=Dir(@"ExcludeFolderSrc\projA\target\nested");
var exProjBTarget=Dir(@"ExcludeFolderSrc\projB\target");
File.WriteAllText(Path.Combine(exFolderSrc,"keep.txt"),"root-ok");
File.WriteAllText(Path.Combine(exProjATarget,"a.txt"),"skip-a");
File.WriteAllBytes(Path.Combine(exProjATargetNested,"huge.bin"),new byte[512*1024]);
File.WriteAllText(Path.Combine(exProjBTarget,"b.txt"),"keep-b");
var exFolderPlan=Configure(exFolderRepo,[exFolderSrc],0,20,false) with {
    Speed=2,
    QuotaBytes=20*1024*1024, // 20 MiB quota exercises PrecheckDir alongside ExcludedFolders
    Excludes=DefaultExcludes,
    ExcludedFolders=[exProjATarget.ToUpperInvariant()+"\\"]
};
var exFolderSnap=Job().Backup(exFolderPlan);
Check(!exFolderSnap.Partial&&exFolderSnap.Copied==2&&
      At(exFolderSnap,@"ExcludeFolderSrc\keep.txt")!=""&&
      At(exFolderSnap,@"ExcludeFolderSrc\projB\target\b.txt")!=""&&
      At(exFolderSnap,@"ExcludeFolderSrc\projA\target\a.txt")==""&&
      At(exFolderSnap,@"ExcludeFolderSrc\projA\target\nested\huge.bin")=="",
      "指定绝对路径文件夹排除仅跳过目标目录（含子目录）并保留其他项目同名 target 目录");
// Quota precheck must also ignore the excluded absolute folder (huge file inside excluded folder must not trip tight quota).
var exTightRepo=Dir("ExcludeFolderTightRepo");
File.WriteAllBytes(Path.Combine(exProjATargetNested,"huge.bin"),new byte[4*1024*1024]);
var exTightPlan=Configure(exTightRepo,[exFolderSrc],0,20,false) with {
    Speed=2,
    QuotaBytes=2*1024*1024, // Smaller than excluded 4 MiB file, larger than kept files + metadata
    Excludes=DefaultExcludes,
    ExcludedFolders=[exProjATarget]
};
var exTightSnap=Job().Backup(exTightPlan);
Check(!exTightSnap.Partial&&exTightSnap.Copied==2&&At(exTightSnap,@"ExcludeFolderSrc\projB\target\b.txt")!=""&&At(exTightSnap,@"ExcludeFolderSrc\projA\target\nested\huge.bin")=="",
      "配额预检与正式遍历均精准跳过指定绝对路径排除目录");
for(int r=0;r<10;r++){
    var repeated=SearchHistory(searchPlan,"a.txt",true,0,10,default);
    if(repeated.Length!=6)throw new Exception("连续搜索结果不一致");
}
Check(true,"连续多次全局搜索无 SQLite 游标或事务泄漏");

// === Bilingual localization (auto / zh / en) ===
var langHome=Dir("LangHome");
int langEvents=0;
Action onLang=()=>langEvents++;
L10n.LanguageChanged+=onLang;
try{
    L10n.SetLanguage(L10n.English,persist:true,homeDir:langHome);
    Check(L10n.IsEnglish&&L10n.Preference==L10n.English&&L10n.T("中文","English")=="English","切换到英文生效");
    var sampleIssue=new BackupIssue(@"D:\a.txt","A","文件被占用","沿用历史版本","locked",true);
    var sampleRun=new RunRecord(DateTime.UtcNow.AddSeconds(-5),DateTime.UtcNow,@"E:\Repo","Partial","s1",10,1,8,1,0,2048,false,"ok");
    Check(sampleIssue.KindDisplay=="File in use"&&sampleIssue.ActionDisplay=="Kept previous","英文模式下历史中文异常记录自动翻译展示");
    Check(sampleRun.StatusLabel=="Partial"&&sampleRun.DurationText=="5s"&&sampleRun.IssueSummaryText=="1 kept / 0 skipped","英文模式下任务记录状态与耗时正确格式化");
    if(!ShadowSet.IsElevated){
        try{Job().Backup(isoPlan with {UseVss=true});throw new Exception("EN VSS 未报错");}
        catch(IOException ex) when(ex.Message.Contains("administrator",StringComparison.OrdinalIgnoreCase)){
            Check(true,"英文模式下核心异常报错输出英文");
        }
    }
    L10n.SetLanguage(L10n.Chinese,persist:true,homeDir:langHome);
    Check(!L10n.IsEnglish&&sampleIssue.KindDisplay=="文件被占用"&&sampleIssue.ActionDisplay=="沿用历史版本","切回中文立即生效并翻译展示");
    L10n.SetLanguage(L10n.English,persist:true,homeDir:langHome);
    L10n.SetLanguage(L10n.Chinese,persist:false);
    L10n.Load(langHome);
    Check(L10n.Preference==L10n.English&&L10n.IsEnglish,"语言偏好持久化并可重新加载");
    L10n.SetLanguage(L10n.Auto,persist:true,homeDir:langHome);
    L10n.Load(langHome);
    Check(L10n.Preference==L10n.Auto&&langEvents>=3,"跟随系统模式持久化且触发语言变更通知");
}finally{
    L10n.LanguageChanged-=onLang;
    L10n.SetLanguage(L10n.Auto,persist:false);
}

// === Repository migration (multi-version, ADS, issues.jsonl, pruned baseline + shared objects) ===
var migSrc=Dir("MigSrc");
var migRepo1=Dir("MigRepoOld");
var migRepo2=Dir("MigRepoNew");
var migNonEmpty=Dir("MigNonEmpty");
File.WriteAllText(Path.Combine(migNonEmpty,"blocker.txt"),"x");
var migDoc=Path.Combine(migSrc,"doc.txt");
var migLocked=Path.Combine(migSrc,"locked.txt");
File.WriteAllText(migDoc,"v1");
File.WriteAllText(migDoc+":meta","stream-v1");
File.WriteAllText(migLocked,"lock-v1");
var migPlan1=Configure(migRepo1,[migSrc],15,20,false) with {Speed=2};
var ms1=Job().Backup(migPlan1);
File.WriteAllText(migDoc,"v2");
File.WriteAllText(migDoc+":meta","stream-v2");
Snapshot ms2;
using(var holdMig=File.Open(migLocked,FileMode.Open,FileAccess.ReadWrite,FileShare.None)){
    ms2=new Engine(default,_=>{}){RetryDelaysMs=[10]}.Backup(migPlan1);
}
Reject(()=>Job().Migrate(migPlan1,migNonEmpty),"迁移拒绝非空目标目录");
Reject(()=>Job().Migrate(migPlan1,migSrc),"迁移拒绝与来源重叠的目录");
var migPlan2=Job().Migrate(migPlan1,migRepo2);
Check(migPlan2.Target==migRepo2&&migPlan2.Identity!=migPlan1.Identity,"仓库迁移生成新身份并更新计划路径");
var migHistory=History(migPlan2).ToArray();
Check(migHistory.Length==2&&migHistory[0].Id==ms2.Id&&migHistory[1].Id==ms1.Id,"迁移后保留全部历史时间点");
foreach(var s in migHistory)
    Job().Export(migPlan2,s,[],Entries(Root(migPlan2,s.Id),Top(s)).ToArray(),null);
Check(true,"迁移后全部历史快照通过完整 SHA-256 与 NTFS 身份校验");
var migExportDir=Dir("MigExport");
var migOldFile=Entries(Root(migPlan2,migHistory[1].Id),Entries(Root(migPlan2,migHistory[1].Id),Top(migHistory[1])).Single()).Single(x=>x.Name=="doc.txt");
Check(Job().Export(migPlan2,migHistory[1],["MigSrc"],[migOldFile],migExportDir)==(1,0)&&
      File.ReadAllText(Path.Combine(migExportDir,"doc.txt"))=="v1"&&
      File.ReadAllText(Path.Combine(migExportDir,"doc.txt:meta"))=="stream-v1","迁移后可完整还原旧版本及 NTFS 命名数据流");
var migIssues=Issues(migPlan2,ms2.Id);
Check(migIssues.Length==1&&migIssues[0].Path==migLocked&&migIssues[0].KeptHistory,"迁移后完整保留部分成功异常明细");
Check(SearchHistory(migPlan2,"doc.txt",true,0,10,default).Length==2,"迁移后全局搜索正常工作");
File.WriteAllText(migDoc,"v3");
var ms3=Job().Backup(migPlan2);
Check(ms3.Copied==1&&ms3.Linked==1,"迁移后新仓库可继续正常增量备份");
Check(History(migPlan1).Count()==2&&File.ReadAllText(At(ms1,@"MigSrc\doc.txt"))=="v1","迁移过程绝不修改或删除原备份仓库");

// Corrupted source repository is rejected during migration and leaves destination empty.
var migBadDest=Dir("MigBadDest");
Reject(()=>Job().Migrate(isoCapPlan,migBadDest),"原仓库异常明细损坏时迁移拒绝并中止");
Check(!Directory.EnumerateFileSystemEntries(migBadDest).Any(),"迁移失败后自动清理目标目录不留残余");

// Migrate a healthy quota-pruned repository (has baseline.jsonl AND shared objects living inside pruned snapshot dirs).
var migPrunedDest=Dir("MigPrunedDest");
var migPrunedPlan=Job().Migrate(rollbackPlan,migPrunedDest);
var migPrunedHist=History(migPrunedPlan).ToArray();
Check(migPrunedHist.Length==History(rollbackPlan).Count(),"经历过配额裁剪的仓库可完整迁移");
foreach(var s in migPrunedHist)
    Job().Export(migPrunedPlan,s,[],Entries(Root(migPrunedPlan,s.Id),Top(s)).ToArray(),null);
Check(true,"裁剪后迁移的仓库全部快照通过完整性校验");
var migPrunedDb=Path.Combine(migPrunedDest,"database");
Directory.Move(migPrunedDb,migPrunedDb+"_check");
Check(History(migPrunedPlan).First().Id==migPrunedHist.First().Id&&
      File.Exists(At(History(migPrunedPlan).First(),@"quotaSrc\shared")),"裁剪后迁移的仓库（含 baseline 与旧共享对象）可独立重建索引并读取");

var cancelTarget=Dir("CancelMigration");
var otherFile=Path.Combine(cancelTarget,"unrelated.txt");
using(var abort=new CancellationTokenSource()){
    var migration=new Engine(abort.Token,_=>{
        if(!Directory.EnumerateDirectories(cancelTarget,"*.partial").Any())return;
        File.WriteAllText(otherFile,"independent");
        abort.Cancel();
    });
    try{migration.Migrate(migPlan1,cancelTarget);throw new Exception("迁移未取消");}
    catch(OperationCanceledException){}
}
Check(File.ReadAllText(otherFile)=="independent"&&Directory.EnumerateFileSystemEntries(cancelTarget).Count()==1,
    "取消迁移仅清理暂存目录，保留同时写入的无关文件");
var truncated=Path.Combine(Root(migPlan1,ms1.Id),"changes.jsonl");
var savedLog=File.ReadAllBytes(truncated);
File.WriteAllLines(truncated,File.ReadAllLines(truncated).Take(1));
Reject(()=>Job().Migrate(migPlan1,Dir("truncated")),"迁移拒绝可解析但被截断的原始增量日志");
File.WriteAllBytes(truncated,savedLog);
var damagedObject=At(ms2,@"MigSrc\locked.txt");
var modifiedTime=File.GetLastWriteTimeUtc(damagedObject);
File.SetAttributes(damagedObject,FileAttributes.Normal);
File.WriteAllText(damagedObject,"lock-XX");
File.SetLastWriteTimeUtc(damagedObject,modifiedTime);
File.SetAttributes(damagedObject,FileAttributes.ReadOnly);
Reject(()=>Job().Backup(migPlan1),"同长度同时间戳的历史正文损坏时拒绝复用");
Reject(()=>Job().Migrate(migPlan1,Dir("badBody")),"迁移逐对象拒绝正文损坏");
Check(History(migPlan1).Count()==2,"损坏未发布新快照");
Check(HistorySources(searchPlan,default).Length==2&&
    HistoryPage(searchPlan,searchPlan.Sources[0],false,1,2,default).Select(x=>x.Id)
        .SequenceEqual(History(searchPlan).Skip(1).Take(2).Select(x=>x.Id)),"按来源 SQL 分页与历史顺序一致");
Check(HistoryPage(manyPlan,manyPlan.Sources[0],true,0,60,default).Length==2,"仅看有变化在分页前过滤");
Check(ListFolder(manyPlan,newest,["many"],default,0,2,"测'",2,true).First().Name=="测'0.txt",
    "目录按大小排序并按名称筛选后分页");

var locks=Dir("LockedBatch");
var lockPlan=Configure(Dir("BatchRepo"),[locks],0,0,false);
var heldFiles=Enumerable.Range(0,8).Select(i=>File.Open(Path.Combine(locks,i+".txt"),FileMode.CreateNew,FileAccess.Write,FileShare.None)).ToArray();
try{
    var retryTime=System.Diagnostics.Stopwatch.StartNew();
    var batchResult=Job().Backup(lockPlan);
    Check(batchResult.Skipped==heldFiles.Length&&retryTime.ElapsedMilliseconds<8000,"大量锁定文件共享重试等待");
}finally{foreach(var handle in heldFiles)handle.Dispose();}

var orphanSource=Dir("Orphan");
var orphanPlan=Configure(Dir("OrphanRepo"),[orphanSource],0,0,false) with {Speed=2};
var orphanFile=Path.Combine(orphanSource,"large.dat");
using(var stream=File.Create(orphanFile))stream.SetLength(64L<<20);
var orphanKey=Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(orphanFile)));
var orphanCache=Dir(@"OrphanRepo\.resume");
File.WriteAllText(Path.Combine(orphanCache,orphanKey+".data"),"unverified");
var orphanJob=Job();
Check(orphanJob.Backup(orphanPlan).Copied==1&&orphanJob.CacheWarning!=null&&
    File.ReadAllText(Directory.EnumerateFiles(orphanCache,"*.orphan").Single())=="unverified"&&Job().Backup(orphanPlan).Linked==1,
    "孤立断点安全隔离，重建后可继续备份");
var cachedBody=At(History(orphanPlan).First(),@"Orphan\large.dat");
var originalTime=File.GetLastWriteTimeUtc(cachedBody);
File.SetAttributes(cachedBody,FileAttributes.Normal);
using(var changed=File.OpenWrite(cachedBody))changed.WriteByte(42);
File.SetLastWriteTimeUtc(cachedBody,originalTime);
File.SetAttributes(cachedBody,FileAttributes.ReadOnly);
Reject(()=>Job().Backup(orphanPlan),"大文件正文同长度篡改令校验缓存失效");

// P0-1: Preview blocked extensions & immediate DiscardPreview cleanup.
Check(IsBlockedPreviewExtension("run.exe")&&IsBlockedPreviewExtension("script.ps1")&&
      IsBlockedPreviewExtension("app.jar")&&IsBlockedPreviewExtension("help.chm")&&
      IsBlockedPreviewExtension("disk.iso")&&IsBlockedPreviewExtension("vm.vhdx")&&
      IsBlockedPreviewExtension("pkg.msix")&&!IsBlockedPreviewExtension("notes.txt")&&
      !IsBlockedPreviewExtension("report.pdf"),"预览危险扩展名清单正确拦截可执行与磁盘镜像类型");
{
    var pvSrc=Dir("PreviewCleanSrc");
    File.WriteAllText(Path.Combine(pvSrc,"hello.txt"),"preview-body");
    var pvPlan=Configure(Dir("PreviewCleanRepo"),[pvSrc],0,0,false);
    var pvSnap=Job().Backup(pvPlan);
    var pvEntry=ListFolder(pvPlan,pvSnap,["PreviewCleanSrc"],default,0,10).Single();
    var pvFile=Job().PreparePreview(pvPlan,pvSnap,["PreviewCleanSrc"],pvEntry);
    var pvFolder=Path.GetDirectoryName(pvFile)!;
    Check(File.Exists(pvFile)&&File.GetAttributes(pvFile).HasFlag(FileAttributes.ReadOnly),"预览生成只读临时副本");
    DiscardPreview(pvFile);
    Check(!File.Exists(pvFile)&&!Directory.Exists(pvFolder),"启动默认应用失败时立即清理临时副本与空目录");
}

// P0-2 + P0-3 + P0-4 + P1-6: Case-insensitive ascending sort, per-source "Changes only",
// Unicode folded search, source-filtered search, and timeline/folder locate offsets.
{
    var srcA=Dir("PerSrcA");
    var srcB=Dir("PerSrcB");
    File.WriteAllText(Path.Combine(srcA,"a.txt"),"a1");
    File.WriteAllText(Path.Combine(srcA,"B.txt"),"b1");
    File.WriteAllText(Path.Combine(srcA,"c.txt"),"c1");
    File.WriteAllText(Path.Combine(srcA,"Z.txt"),"z1");
    File.WriteAllText(Path.Combine(srcA,"Café.txt"),"cafe-a");
    File.WriteAllText(Path.Combine(srcB,"Café.txt"),"cafe-b");
    var psPlan=Configure(Dir("PerSrcRepo"),[srcA,srcB],0,0,false);
    var ps1=Job().Backup(psPlan);

    // P0-2: Name sort ascending & descending are both case-insensitive.
    var ascNames=ListFolder(psPlan,ps1,["PerSrcA"],default,0,20,"",0,false).Select(x=>x.Name).ToArray();
    var descNames=ListFolder(psPlan,ps1,["PerSrcA"],default,0,20,"",0,true).Select(x=>x.Name).ToArray();
    Check(ascNames.SequenceEqual(["a.txt","B.txt","c.txt","Café.txt","Z.txt"])&&
          descNames.SequenceEqual(["Z.txt","Café.txt","c.txt","B.txt","a.txt"]),
          "目录按名称升序与降序均采用大小写不敏感对称排序");

    // P0-3: Only SrcA changes in ps2; only SrcB changes in ps3; no changes in ps4.
    File.WriteAllText(Path.Combine(srcA,"a.txt"),"a2");
    var ps2=Job().Backup(psPlan);
    File.WriteAllText(Path.Combine(srcB,"Café.txt"),"cafe-b2");
    var ps3=Job().Backup(psPlan);
    var ps4=Job().Backup(psPlan);

    var aChanged=HistoryPage(psPlan,psPlan.Sources[0],true,0,20,default).Select(x=>x.Id).ToArray();
    var bChanged=HistoryPage(psPlan,psPlan.Sources[1],true,0,20,default).Select(x=>x.Id).ToArray();
    var allChanged=HistoryPage(psPlan,null,true,0,20,default).Select(x=>x.Id).ToArray();
    Check(aChanged.SequenceEqual([ps2.Id,ps1.Id])&&
          bChanged.SequenceEqual([ps3.Id,ps1.Id])&&
          allChanged.SequenceEqual([ps3.Id,ps2.Id,ps1.Id]),
          "仅看有变化按选中来源精准过滤，不被其他来源变动干扰");

    // P0-4 + P1-6: Unicode case-insensitive search, source filter, and HistoryOffset / FindEntryOffset.
    var uniAll=SearchHistory(psPlan,"CAFÉ",false,0,20,default);
    var uniOnlyA=SearchHistory(psPlan,"café.txt",true,0,20,default,psPlan.Sources[0]);
    var uniOnlyB=SearchHistory(psPlan,"CAFÉ.TXT",true,0,20,default,psPlan.Sources[1]);
    Check(uniAll.Length==3&&uniOnlyA.Length==1&&uniOnlyB.Length==2&&
          uniOnlyA[0].Parts[0]=="PerSrcA"&&uniOnlyB.All(h=>h.Parts[0]=="PerSrcB"),
          "全局搜索支持 Unicode 大小写不敏感匹配与按来源筛选");

    Check(HistoryOffset(psPlan,psPlan.Sources[0],true,ps1.Id,default)==1&&
          HistoryOffset(psPlan,psPlan.Sources[0],true,ps3.Id,default)==-1&&
          HistoryOffset(psPlan,psPlan.Sources[0],false,ps3.Id,default)==1&&
          FindEntryOffset(psPlan,ps1,["PerSrcA"],"Café.txt",default,"",0,false)==3,
          "时间轴与目录定位偏移计算精确匹配");

    // P1-5 & Plan A: All backed-up and migrated files (including <=64 KiB) populate verified cache,
    // while any 1-byte source change still triggers a new backup and history tampering invalidates cache.
    var bigSrc=Dir("MigVerifiedSrc");
    var smallTracked=Path.Combine(bigSrc,"small.txt");
    File.WriteAllText(smallTracked,"hello");
    File.WriteAllBytes(Path.Combine(bigSrc,"payload.bin"),new byte[200_000]);
    var bigPlan=Configure(Dir("MigVerifiedOld"),[bigSrc],0,0,false);
    var bigSnap=Job().Backup(bigPlan);
    var smallEntry=ListFolder(bigPlan,bigSnap,["MigVerifiedSrc"],default,0,10).Single(x=>x.Name=="small.txt");
    using(var oldIdx=new DirectoryIndex(bigPlan.Target)){
        using var sh=Open(ObjectFile(bigPlan.Target,smallEntry));
        Check(oldIdx.IsVerified(smallEntry,Stat(sh).Change),"小文件备份后自动写入校验缓存");
    }
    File.WriteAllText(smallTracked,"hell0");
    var bigSnap2=Job().Backup(bigPlan);
    Check(bigSnap2.Copied==1&&bigSnap2.Linked==1&&File.ReadAllText(At(bigSnap2,@"MigVerifiedSrc\small.txt"))=="hell0",
          "小文件进入校验缓存后，源文件 1 字节改动仍立即触发新备份");
    var bigMigrated=Job().Migrate(bigPlan,Dir("MigVerifiedNew"));
    var migratedEntries=ListFolder(bigMigrated,History(bigMigrated).First(),["MigVerifiedSrc"],default,0,10).ToArray();
    using(var migratedIdx=new DirectoryIndex(bigMigrated.Target)){
        bool allVerified=true;
        foreach(var migEntry in migratedEntries){
            using var h=Open(ObjectFile(bigMigrated.Target,migEntry));
            allVerified&=migratedIdx.IsVerified(migEntry,Stat(h).Change);
        }
        Check(allVerified,"迁移后自动写入大小文件校验缓存，首轮备份无需全盘重算");
    }

    // P1-7: Entry.Size formats GB cleanly.
    var bigEntrySize=new Entry("video.mp4",false,2L*1073741824L,DateTime.UtcNow,"","").Size;
    var medEntrySize=new Entry("archive.zip",false,500L*1048576L,DateTime.UtcNow,"","").Size;
    Check(bigEntrySize=="2.00 GB"&&medEntrySize=="500.0 MB","大文件大小单位自动升级至 GB 显示");

    // Pre-compiled ExcludeMatcher parity with IsExcluded (file patterns, multi-level file/folder wildcards, /name/ rules, and exact folder paths).
    string[] sampleRules=[..DefaultExcludes,"/target/","/a/b/","/src/*.txt","  ","*.custom","ExactFile.bin","/*CacheDir/"];
    string[] sampleFolders=[@"D:\IdeaProjects\Foo\out\",@"d:\work\temp_dir"];
    var matcher=new ExcludeMatcher(sampleRules,sampleFolders);
    (string Name,bool IsDir,string? FullPath)[] probes=[
        ("target",true,@"D:\Work\target"),("target",false,@"D:\Work\target"),
        ("b",true,@"D:\Work\a\b"),("b",true,@"D:\Work\c\b"),("b",false,@"D:\Work\a\b"),
        ("hello.txt",false,@"D:\Work\src\hello.txt"),("hello.txt",false,@"D:\Work\other\hello.txt"),("hello.cs",false,@"D:\Work\src\hello.cs"),
        ("out",true,@"D:\IdeaProjects\Foo\out"),("out",true,@"D:\IdeaProjects\Bar\out"),("out",false,@"D:\IdeaProjects\Foo\out"),
        ("temp_dir",true,@"D:\Work\TEMP_DIR\"),("temp_dir",true,@"D:\Other\temp_dir"),
        ("demo.tmp",false,@"D:\Work\demo.tmp"),("a.custom",false,@"D:\Work\a.custom"),("EXACTFILE.BIN",false,@"D:\Work\EXACTFILE.BIN"),
        ("MyCacheDir",true,@"D:\Work\MyCacheDir"),("MyCacheDir",false,@"D:\Work\MyCacheDir"),
        ("Thumbs.db",false,@"D:\Work\Thumbs.db"),("readme.md",false,@"D:\Work\readme.md"),("src",true,@"D:\Work\src")
    ];
    bool parity=probes.All(x=>matcher.Matches(x.Name,x.IsDir,x.FullPath)==IsExcluded(x.Name,x.IsDir,sampleRules,sampleFolders,x.FullPath));
    Check(parity&&
          matcher.Matches("b",true,@"D:\Work\a\b")&&
          !matcher.Matches("b",true,@"D:\Work\c\b")&&
          !matcher.Matches("b",false,@"D:\Work\a\b")&&
          matcher.Matches("hello.txt",false,@"D:\Work\src\hello.txt")&&
          !matcher.Matches("hello.txt",false,@"D:\Work\other\hello.txt")&&
          !matcher.Matches("hello.cs",false,@"D:\Work\src\hello.cs")&&
          matcher.Matches("target",true,@"D:\Work\target")&&
          !matcher.Matches("target",false,@"D:\Work\target")&&
          matcher.Matches("out",true,@"D:\IdeaProjects\Foo\out")&&
          !matcher.Matches("out",true,@"D:\IdeaProjects\Bar\out")&&
          !matcher.Matches("out",false,@"D:\IdeaProjects\Foo\out")&&
          matcher.Matches("temp_dir",true,@"D:\Work\TEMP_DIR\")&&
          matcher.Matches("MyCacheDir",true,@"D:\Work\MyCacheDir")&&
          !matcher.Matches("MyCacheDir",false,@"D:\Work\MyCacheDir")&&
          matcher.Matches("demo.tmp",false,@"D:\Work\demo.tmp")&&
          !matcher.Matches("readme.md",false,@"D:\Work\readme.md"),
          "预编译排除匹配器与静态排除规则在后缀、多级路径通配符、/a/b/ 与指定绝对路径目录用例上完全一致");
    Check(SameSource(new Source(@"D:\Work","Work","ID-1"),new Source(@"D:\Other","Other","ID-1"))&&
          SameSource(new Source(@"D:\Work","Work",""),new Source(@"d:\work","work",""))&&
          !SameSource(new Source(@"D:\Work","Work","ID-1"),new Source(@"D:\Other","Other","ID-2")),
          "来源身份与路径去重判定一致");
    var rotLog=Path.Combine(sandbox,"rotate-runs.jsonl");
    var baseT=DateTime.UtcNow;
    for(int i=0;i<601;i++)
        RecordRun(new RunRecord(baseT.AddSeconds(i),baseT.AddSeconds(i+1),@"Z:\RotRepo","Success",$"s{i}",1,0,1,0,0,0,false,"ok"),rotLog);
    var rotated=LoadRuns(@"Z:\RotRepo",rotLog);
    Check(rotated.Length==500&&rotated[0].SnapshotId=="s600"&&rotated[^1].SnapshotId=="s101",
          "本机运行日志超过 600 条时自动截断保留最近 500 条");

    // v1.0.1: Symlink/junction directories inside a source are safely skipped & logged (never followed or fatal),
    // while top-level junction roots remain strictly rejected.
    var juncSrc=Dir("JuncSrc");
    var juncExternal=Dir("JuncExternal");
    File.WriteAllText(Path.Combine(juncSrc,"normal.txt"),"keep-me");
    File.WriteAllText(Path.Combine(juncExternal,"outside.txt"),"must-not-follow");
    var juncPath=Path.Combine(juncSrc,"linked-skill");
    using(var mk=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe",$"/c mklink /J \"{juncPath}\" \"{juncExternal}\""){
        UseShellExecute=false,CreateNoWindow=true
    })){mk!.WaitForExit();}
    Check(Directory.Exists(juncPath)&&File.GetAttributes(juncPath).HasFlag(FileAttributes.ReparsePoint),"测试环境成功创建 NTFS 目录联接");
    Reject(()=>Configure(Dir("JuncBadRepo"),[juncPath],0,0,false),"顶层来源为联接目录时仍严格拒绝");
    var juncPlan=Configure(Dir("JuncRepo"),[juncSrc],0,0,false) with {QuotaBytes=64L<<20};
    var juncSnap=Job().Backup(juncPlan);
    var juncIssues=Issues(juncPlan,juncSnap.Id);
    var juncEntries=ListFolder(juncPlan,juncSnap,["JuncSrc"],default,0,20).ToArray();
    var juncSnap2=Job().Backup(juncPlan);
    Check(!juncSnap.Partial&&juncSnap.Copied==1&&juncSnap.Skipped==0&&
          juncEntries.Length==1&&juncEntries[0].Name=="normal.txt"&&
          juncIssues.Length==0&&!juncSnap2.Partial&&!juncSnap2.HasChanges,
          "来源内部联接目录静默安全跳过，不追踪外部目标也不产生异常或假变化");
    L10n.SetLanguage(L10n.English);
    Check(L10n.IssueKind("不支持的链接目录")=="Unsupported link folder","英文模式下历史联接目录异常类型仍可正常翻译");
    L10n.SetLanguage(L10n.Chinese);

    // Restore-only mode: OpenExisting opens a backup repository without local settings or source folders.
    Reject(()=>OpenExisting(Dir("NotARepo")),"非备份仓库目录无法以恢复模式打开");
    var crashSrc=Dir("CrashSource");
    var crashFile=Path.Combine(crashSrc,"important.txt");
    File.WriteAllText(crashFile,"precious-v1");
    var crashRepo=Dir("CrashRepo");
    var crashPlan=Configure(crashRepo,[crashSrc],60,20,true);
    var crashSnap=Job().Backup(crashPlan);
    Directory.Delete(crashSrc,true);
    var fakeCopiedRepo=Dir("FakeCopiedRepo");
    File.Copy(Path.Combine(crashRepo,"repository.json"),Path.Combine(fakeCopiedRepo,"repository.json"));
    Reject(()=>OpenExisting(fakeCopiedRepo),"手工复制导致目录身份不匹配的仓库被拒绝打开");
    var restorePlan=OpenExisting(crashRepo);
    Check(restorePlan.Sources.Length==0&&restorePlan.Minutes==0&&!restorePlan.Login&&restorePlan.Target==crashRepo,
          "恢复模式无需来源即可挂载已有备份盘且默认仅手动不自启");
    Reject(()=>Job().Backup(restorePlan),"恢复模式下禁止直接触发备份写入");
    var restoreSources=HistorySources(restorePlan,default);
    var restoreSnaps=HistoryPage(restorePlan,restoreSources.Single(),true,0,10,default);
    var restoreEntry=ListFolder(restorePlan,restoreSnaps.Single(),["CrashSource"],default,0,10).Single();
    var restoreHits=SearchHistory(restorePlan,"important.txt",true,0,10,default);
    var restoreOut=Dir("CrashRestored");
    Check(restoreSources.Length==1&&restoreSources[0].Alias=="CrashSource"&&
          restoreSnaps.Length==1&&restoreSnaps[0].Id==crashSnap.Id&&
          restoreHits.Length==1&&restoreHits[0].Item.Name=="important.txt"&&
          Job().Export(restorePlan,restoreSnaps[0],["CrashSource"],[restoreEntry],restoreOut)==(1,0)&&
          File.ReadAllText(Path.Combine(restoreOut,"important.txt"))=="precious-v1",
          "原来源目录消失后，恢复模式仍可列出历史来源、搜索并完整取回文件");
    Directory.Delete(Path.Combine(crashRepo,"database"),true);
    var rebuiltRestoreSources=HistorySources(restorePlan,default);
    var restoreOut2=Dir("CrashRestoredAfterRebuild");
    Check(rebuiltRestoreSources.Length==1&&
          Job().Export(restorePlan,crashSnap,["CrashSource"],[restoreEntry],restoreOut2)==(1,0)&&
          File.ReadAllText(Path.Combine(restoreOut2,"important.txt"))=="precious-v1",
          "恢复模式下即使索引目录缺失也能自动重建并取回历史文件");

    // Dual-progress reporting: pre-scan counts non-excluded files accurately, overall progress is monotonic, and finalizing reaches TotalFiles.
    var progSrc=Dir("ProgressSrc");
    var progSkipDir=Dir(@"ProgressSrc\skip-me");
    var progRepo=Dir("ProgressRepo");
    for(int i=0;i<6;i++)File.WriteAllText(Path.Combine(progSrc,$"f{i}.txt"),$"content-{i}");
    File.WriteAllText(Path.Combine(progSrc,"ignored.tmp"),"skip");
    File.WriteAllText(Path.Combine(progSkipDir,"hidden.txt"),"skip-folder");
    var progPlan=Configure(progRepo,[progSrc],0,20,false) with {
        Speed=2,Excludes=DefaultExcludes,ExcludedFolders=[progSkipDir]
    };
    var events=new List<EngineProgress>();
    var progEngine=new Engine(default,_=>{}) { DetailedProgress=events.Add };
    var progSnap=progEngine.Backup(progPlan);
    var workEvents=events.Where(e=>!e.Scanning&&!e.Finalizing).ToArray();
    bool monotonic=true;
    for(int i=1;i<workEvents.Length;i++)
        if(workEvents[i].DoneFiles<workEvents[i-1].DoneFiles)monotonic=false;
    Check(progSnap.Copied==6&&
          events.Any(e=>e.Scanning)&&
          workEvents.Length>0&&
          workEvents.All(e=>e.TotalFiles==6&&e.DoneFiles<=e.TotalFiles)&&
          monotonic&&
          events.Any(e=>e.Finalizing&&e.DoneFiles==6&&e.TotalFiles==6&&e.OverallPercent==100d),
          "双进度上报在预扫描、处理和提交阶段准确统计非排除文件总数并单调推进");
}
