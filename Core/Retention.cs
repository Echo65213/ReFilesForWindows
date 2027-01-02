using System.Text.Json;
using static TimeBackup.Storage;

namespace TimeBackup;

internal sealed partial class DirectoryIndex
{
    // Logical sizes count each stored body once including its named streams.
    // Reserve the persistent page file and the recovery log, not temporary WAL or staging.
    long PageBytes()=>Number("PRAGMA page_count")*Number("PRAGMA page_size");
    long Bytes()=>Number("SELECT coalesce(sum(bytes),0) FROM versions")+Number("SELECT coalesce(sum(bytes),0) FROM snapshots")+PageBytes();

    internal static long Usage(Plan plan)
    {
        if(!File.Exists(Database(plan.Target)))return 0;
        using var db=new DirectoryIndex(plan.Target);
        var head=db.History(0).FirstOrDefault();
        return db.Bytes()+(head?.BaseBytes??0)+new FileInfo(Path.Combine(plan.Target,"repository.json")).Length;
    }

    public Snapshot PlanRetention(Snapshot proposed,string pending,CancellationToken token)
    {
        var previous=seq>1?Parse<Snapshot>(Scalar("SELECT header FROM snapshots WHERE seq=?",seq-1)):null;
        var s=proposed with { First=previous?.First??1,BaseId=previous?.BaseId??"",BaseHash=previous?.BaseHash??"",BaseBytes=previous?.BaseBytes??0 };
        var cap=s.Plan.QuotaBytes;
        if(cap==0)return s;
        var issueFile=Path.Combine(pending,"issues.jsonl");
        long issueBytes=File.Exists(issueFile)?new FileInfo(issueFile).Length:0;
        // Leave room for a split in the snapshot table and its unique index.
        long needed=checked(Bytes()+8192+new FileInfo(Path.Combine(pending,"changes.jsonl")).Length+issueBytes+
            JsonSerializer.SerializeToUtf8Bytes(s).Length+new FileInfo(Path.Combine(target,"repository.json")).Length);
        if(needed+s.BaseBytes<=cap)return s;
        long cut=s.First,baseSize=-1;
        while(cut<seq){
            token.ThrowIfCancellationRequested();
            needed-=Number("SELECT bytes FROM snapshots WHERE seq=?",cut);
            cut++;
            needed-=Number("SELECT coalesce(sum(bytes),0) FROM versions WHERE ended=?",cut);
            if(needed>cap)continue;
            // Estimate exact UTF-8 bytes before writing a baseline. A run of
            // identical snapshots must not cause N full rewrites during pruning.
            if(baseSize<0)baseSize=Number("SELECT coalesce(sum(log_bytes),0) FROM versions WHERE born<? AND (ended IS NULL OR ended>?)",cut,cut);
            else{
                baseSize-=Number("SELECT coalesce(sum(log_bytes),0) FROM versions WHERE ended=? AND born<?",cut,cut-1);
                baseSize+=Number("SELECT coalesce(sum(log_bytes),0) FROM versions WHERE born=? AND (ended IS NULL OR ended>?)",cut-1,cut);
            }
            if(needed+baseSize>cap)continue;
            var path=Path.Combine(pending,"baseline.jsonl");
            var stmt=Bind("SELECT parent,name,entry FROM versions WHERE born<? AND (ended IS NULL OR ended>?)",[cut,cut]);
            try{
                using var file=new FileStream(path,FileMode.Create,FileAccess.Write);
                using(var writer=new StreamWriter(file,leaveOpen:true)){
                    while(Row(stmt)){
                        token.ThrowIfCancellationRequested();
                        writer.WriteLine(JsonSerializer.Serialize(new Delta(Text(stmt),Text(stmt,1),Parse<Entry>(Text(stmt,2)))));
                        if(file.Position>cap-needed)break;
                    }
                }
                file.Flush(true);
            }finally{sqlite3_reset(stmt);}
            var length=new FileInfo(path).Length;
            if(length!=baseSize)throw new IOException(L10n.T("恢复基线长度检查失败，不清理历史","Baseline length check failed; history pruning aborted"));
            var compacted=s with {First=cut,BaseId=s.Id,BaseBytes=length,BaseHash=Hash(path)};
            long headerDelta=JsonSerializer.SerializeToUtf8Bytes(compacted).Length-JsonSerializer.SerializeToUtf8Bytes(s).Length;
            if(needed+length+headerDelta<=cap){
                Expired=cut-s.First;
                return compacted;
            }
        }
        throw new IOException(L10n.T("空间上限不足以保存最新快照和索引，本次未发布，旧备份未删除。请提高空间上限。","Storage quota is too small for the latest snapshot and index. Snapshot was not published and older backups were kept. Increase the quota."));
    }
    public long Expired {get;private set;}

    void Retire(Snapshot s)
    {
        if(s.First<=1||s.BaseId!=s.Id)return;
        if(Number("SELECT count(*) FROM snapshots WHERE seq<?",s.First)==0)return;
        var old=Parse<Snapshot>(Scalar("SELECT header FROM snapshots WHERE seq=?",seq-1));
        if(old.BaseId.Length!=0)Run("INSERT INTO garbage VALUES('base',?)",old.BaseId);
        Run("INSERT INTO garbage SELECT 'body',entry FROM versions WHERE ended<=? AND folder=0",s.First);
        Run("INSERT INTO garbage SELECT 'header',id FROM snapshots WHERE seq<?",s.First);
        Run("DELETE FROM versions WHERE ended<=?",s.First);
        Run("DELETE FROM snapshot_sources WHERE seq<?",s.First);
        Run("DELETE FROM issues WHERE seq<?",s.First);
        Run("DELETE FROM snapshots WHERE seq<?",s.First);
    }

    // The deletion list is durable in the same transaction as the new timeline.
    // A failed unlink can be retried without hiding or overwriting the latest snapshot.
    public void Collect(Plan plan)
    {
        if(Number("SELECT count(*) FROM garbage")==0)return;
        Exec("BEGIN IMMEDIATE");
        try{
            var stmt=Bind("SELECT kind,item FROM garbage ORDER BY rowid",[]);
            try{
                while(Row(stmt)){
                    var item=Text(stmt,1);
                    if(Text(stmt)=="body"){
                        var entry=Parse<Entry>(item);
                        Run("DELETE FROM verified WHERE object_key=?",entry.ObjectKey);
                        var path=ObjectFile(plan.Target,entry);
                        if(!File.Exists(path))continue;
                        var bucket=CheckDir(Path.GetDirectoryName(path)!);
                        using(var handle=Open(path)){
                            if(Stat(handle).Id!=entry.Index)throw new IOException(L10n.T("过期对象身份异常，停止清理：","Expired object identity mismatch; cleanup stopped: ")+path);
                        }
                        TemporaryTree.Remove(path);
                        EmptyParents(bucket);
                    }else{
                        var dir=Root(plan,item);
                        if(!Directory.Exists(dir))continue;
                        CheckDir(dir);
                        if(Text(stmt)=="base")File.Delete(Path.Combine(dir,"baseline.jsonl"));
                        else{
                            File.Delete(Path.Combine(dir,"changes.jsonl"));
                            File.Delete(Path.Combine(dir,"issues.jsonl"));
                            File.Delete(Path.Combine(dir,"snapshot.json"));
                        }
                        EmptyParents(dir);
                    }
                }
            }finally{sqlite3_reset(stmt);}
            Exec("DELETE FROM garbage; COMMIT");
        }catch{
            try{Exec("ROLLBACK");}catch(IOException){}
            throw;
        }

        void EmptyParents(string dir)
        {
            var stop=Path.Combine(plan.Target,"versions");
            while(dir!=stop&&Directory.Exists(dir)&&!Directory.EnumerateFileSystemEntries(dir).Any()){
                Directory.Delete(dir,false);
                dir=Path.GetDirectoryName(dir)!;
            }
        }
    }
}
