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
Check(hits.Length==4&&hits[0].Snapshot.Id==latest.Id&&hits.Count(h=>h.FullPath==fileA)==3&&hits.Single(h=>h.FullPath==fileB).Snapshot.Id==searchEarly.Id,"跨来源、子目录和全部时间点，含已删除及未变化文件");
var oldHit=hits.Single(h=>h.Snapshot.Id==searchEarly.Id&&h.FullPath==fileA);
var searchOut=Dir("搜索导出");
Check(Job().Export(searchPlan,oldHit.Snapshot,oldHit.Parts,[oldHit.Item],searchOut)==(1,0)&&File.ReadAllText(Path.Combine(searchOut,"a.txt"))=="早上","按搜索结果复制指定历史版本");
Check(SearchHistory(searchPlan,".txt",false,2,2,default).Select(x=>x.FullPath).SequenceEqual(hits.Skip(2).Select(x=>x.FullPath))&&SearchHistory(searchPlan,".txt",true,0,2,default).Length==0&&SearchHistory(searchPlan,"%",false,0,2,default).Length==0,"全局搜索分页、完整匹配和特殊字符");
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
Check(Job().Export(p,first,[],all,output)==(0,3),"冲突跳过");
Check(Job().Export(p,first,[],all,output,true)==(3,0),"冲突保留两份");
using(var locked=File.Open(edit,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
    Reject(()=>Job().Backup(p),"锁定文件阻止发布");
Check(History(p).Count()==3,"失败后快照数量不变");
Check(!Directory.EnumerateFileSystemEntries(Path.Combine(target,".staging")).Any(),"失败清理暂存区");
var cts=new CancellationTokenSource();
try{new Engine(cts.Token,_=>cts.Cancel()).Backup(p);throw new Exception("未取消");}catch(OperationCanceledException){}
Check(History(p).Count()==3&&!Directory.EnumerateFileSystemEntries(Path.Combine(target,".staging")).Any(),"取消不发布且清理暂存区");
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
Job().Export(bp,complete,[],Entries(Root(bp,complete.Id),Top(complete)).ToArray(),null);
Check(File.ReadAllText(At(complete,@"big\sample.bin")+":note")=="large-note","大文件断点续传带附加流");
Check(Job().Backup(bp).Linked==1,"大文件可验证、可增量复用");
bp=Configure(Dir("corrupt_repo"),[big],0,0,false) with {Speed=2};
Interrupt();
using(var cached=File.OpenWrite(Directory.GetFiles(Path.Combine(bp.Target,".resume"),"*.data").Single()))cached.WriteByte(89);
var retry=Job();
Check(retry.Backup(bp).Written==(96L<<20)+10&&retry.ResumedBytes==0,"损坏断点从头重写");
bp=Configure(Dir("changed_repo"),[big],0,0,false) with {Speed=2};
Interrupt();
using(var changed=File.OpenWrite(file))changed.WriteByte(41);
Check(Job().Backup(bp).Written==(96L<<20)+10,"源发生变化废弃旧断点");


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
var lockedPath=Path.Combine(another,"b.txt");
File.WriteAllText(lockedPath,"locked");
var failing=Configure(Dir("rollback"),[another],0,20,false);
var ok=Job().Backup(failing);
File.WriteAllText(Path.Combine(another,"a.txt"),"changed");
using(var locked=File.Open(lockedPath,FileMode.Open,FileAccess.ReadWrite,FileShare.None))
    Reject(()=>Job().Backup(failing),"写入中途异常使 SQL 事务回滚");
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
var rollbackPlan=reduced with {QuotaBytes=0};
Change(6);
Job().Backup(rollbackPlan);
Check(History(rollbackPlan).Count()==2,"上限为 0 时不再清理历史");
