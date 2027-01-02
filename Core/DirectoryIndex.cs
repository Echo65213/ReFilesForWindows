using System.Runtime.InteropServices;
using System.Text.Json;

namespace TimeBackup;

using static TimeBackup.Storage;
using System.Security.Cryptography;

internal sealed partial class DirectoryIndex : IDisposable
{
    const string Sqlite="winsqlite3.dll";
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string name,out IntPtr db,int flags,IntPtr vfs);
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_exec(IntPtr db,string sql,IntPtr callback,IntPtr arg,IntPtr error);
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_prepare_v2(IntPtr db,string sql,int size,out IntPtr statement,IntPtr tail);
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_finalize(IntPtr statement);
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_reset(IntPtr statement);
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_bind_int64(IntPtr statement,int index,long value);
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_bind_text(IntPtr statement,int index,[MarshalAs(UnmanagedType.LPUTF8Str)] string value,int size,IntPtr destructor);
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_step(IntPtr statement);
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern IntPtr sqlite3_column_text(IntPtr statement,int column);
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern IntPtr sqlite3_errmsg(IntPtr db);

    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern long sqlite3_column_int64(IntPtr statement,int col);
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern int sqlite3_busy_timeout(IntPtr db,int ms);

    const string Schema="""
        CREATE TABLE repository(identity TEXT NOT NULL);
        CREATE TABLE snapshots(seq INTEGER PRIMARY KEY,id TEXT NOT NULL UNIQUE,header TEXT NOT NULL,bytes INTEGER NOT NULL);
        CREATE TABLE versions(
            row_id INTEGER PRIMARY KEY, parent TEXT NOT NULL, name TEXT NOT NULL,
            born INTEGER NOT NULL, ended INTEGER, folder INTEGER NOT NULL, entry TEXT NOT NULL,bytes INTEGER NOT NULL,log_bytes INTEGER NOT NULL,
            CHECK(ended IS NULL OR ended>born));
        CREATE UNIQUE INDEX current_entry ON versions(parent,name) WHERE ended IS NULL;
        CREATE INDEX history_by_name ON versions(parent,name,born DESC);
        CREATE INDEX by_folder ON versions(parent,folder DESC,name,born,ended);
        CREATE INDEX expires ON versions(ended);
        CREATE INDEX births ON versions(born);
        CREATE TABLE garbage(kind TEXT NOT NULL, item TEXT NOT NULL);
        CREATE TABLE issues(seq INTEGER NOT NULL, idx INTEGER NOT NULL, item TEXT NOT NULL, PRIMARY KEY(seq, idx));
        PRAGMA user_version=4;
        """;
    readonly Dictionary<string,IntPtr> commands=[];
    readonly List<BackupIssue> pendingIssues=[];
    Dictionary<string,(string Parent,string Name)>? folderParents;
    readonly string target;
    IntPtr db;
    StreamWriter? log;
    string pendingDir="";
    long seq,schemaVersion;
    public string Id {get;private set;}="";
    public string IssuesHash {get;private set;}="";

    internal record Delta(string Parent,string Name,Entry? Item);
    public static string Database(string target)=>Path.Combine(target,"database","catalog.db");

    internal static DirectoryIndex OpenReader(string target)
    {
        var reader=new DirectoryIndex(target);
        if(!reader.NeedsUpgrade)return reader;
        reader.Dispose();
        if(Read<string>(Path.Combine(target,"repository.json"))!=DirId(target))
            throw new IOException(L10n.T("仓库身份不匹配","Repository identity mismatch"));
        using var guard=WriterLock(target);
        using var upgraded=new DirectoryIndex(target,true);
        return new DirectoryIndex(target);
    }

    internal static DirectoryIndex? OpenHistory(Plan plan,CancellationToken ct)
    {
        CheckRepo(plan);
        var target=plan.Target;
        var versions=Path.Combine(target,"versions");
        if(File.Exists(Database(target))&&!File.Exists(Pending(target))){
            var reader=OpenReader(target);
            if(reader.seq>0)return reader;
            reader.Dispose();
            // Older releases could leave an empty catalog without a pending marker.
            if(!Directory.Exists(versions)||!Directory.EnumerateDirectories(CheckDir(versions),"v3_*").Any())return null;
        }else if(!Directory.Exists(versions))return null;
        using var guard=WriterLock(target);
        using(var rebuild=new DirectoryIndex(target,true))rebuild.Recover(plan,ct);
        return new DirectoryIndex(target);
    }

    public DirectoryIndex(string target,bool writer=false,string? stagedIdentity=null)
    {
        this.target=target;
        string identity=stagedIdentity??DirId(target);
        var path=Database(target);
        if(writer)Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        CheckDir(Path.GetDirectoryName(path)!);
        if(!File.Exists(path)&&(File.Exists(path+"-wal")||File.Exists(path+"-shm")))
            throw new IOException(L10n.T("索引缺失且存在未合并日志，请先完整保留 database 目录","Index database is missing while WAL/SHM logs remain; keep the database folder intact"));
        foreach(string suffix in new[]{"","-wal","-shm","-journal"}){
            if(File.Exists(path+suffix)&&File.GetAttributes(path+suffix).HasFlag(FileAttributes.ReparsePoint))
                throw new IOException(L10n.T("索引路径不能是链接","Index path cannot be a symbolic link"));
        }
        try{
            if(writer&&!File.Exists(path))MarkPending();
            Check(sqlite3_open_v2(path,out db,writer?6:1,0));
            Check(sqlite3_busy_timeout(db,5000));
            Exec("PRAGMA trusted_schema=OFF;PRAGMA cache_size=-4096;PRAGMA temp_store=FILE;");
            var version=Number("PRAGMA user_version");
            if(version!=0&&Scalar("SELECT identity FROM repository")!=identity)
                throw new IOException(L10n.T("仓库身份不匹配","Repository identity mismatch"));
            if(writer){
                if(version is not (0 or 3 or 4 or 5))throw new IOException(L10n.T("索引版本不受支持","Unsupported index schema version"));
                if(version==0)Exec("PRAGMA auto_vacuum=FULL");
                if(Scalar("PRAGMA journal_mode=WAL")!="wal")throw new IOException(L10n.T("无法启用 SQLite WAL","Failed to enable SQLite WAL mode"));
                Exec("PRAGMA synchronous=FULL;");
                if(version==0){
                    Exec("BEGIN IMMEDIATE;"+Schema);
                    Run("INSERT INTO repository VALUES(?)",identity);
                    Exec("COMMIT");
                    version=4;
                }else if(version==3){
                    Exec("BEGIN IMMEDIATE; CREATE TABLE IF NOT EXISTS issues(seq INTEGER NOT NULL, idx INTEGER NOT NULL, item TEXT NOT NULL, PRIMARY KEY(seq, idx)); PRAGMA user_version=4; COMMIT;");
                    version=4;
                }
                if(version==4){
                    UpgradeCatalog();
                    version=5;
                }else if(Number("SELECT count(*) FROM sqlite_master WHERE type='index' AND name='source_changed'")==0){
                    RepairSourceChanges();
                }
            }
            if(version is not (3 or 4 or 5))
                throw new IOException(L10n.T("索引版本或仓库身份不匹配","Index version or repository identity mismatch"));
            schemaVersion=version;
            seq=Number("SELECT coalesce(max(seq),0) FROM snapshots");
        }catch{Dispose();throw;}
    }

    internal bool NeedsUpgrade=>schemaVersion<5;
    // Older indexes may have missed changes when sources were removed or a baseline was replayed.
    // Backfill only affected snapshots on the first write, keeping v5 readers compatible.
    void RepairSourceChanges()
    {
        Exec("BEGIN IMMEDIATE");
        long first=Number("SELECT coalesce(min(seq),0) FROM snapshots");
        var candidates=Bind("""
            SELECT seq,header FROM snapshots WHERE seq=? OR seq IN (
                SELECT ended FROM versions v WHERE parent='root' AND ended IS NOT NULL
                AND NOT EXISTS (SELECT 1 FROM snapshot_sources ss WHERE ss.seq=v.ended AND ss.alias=v.name)
            )
            """,[first>1?first:0],false);
        try{
            while(Row(candidates)){
                var number=sqlite3_column_int64(candidates,0);
                var snapshot=Parse<Snapshot>(Text(candidates,1));
                if(snapshot.Plan.Sources.Length<2||!snapshot.HasChanges)continue;
                var parents=number==first&&first>1?ReadDeletedParents(snapshot):null;
                foreach(var alias in ComputeChangedSources(number,snapshot,deletedParents:parents))
                    Run("UPDATE snapshot_sources SET changed=1 WHERE seq=? AND alias=? AND changed=0",number,alias);
            }
        }finally{sqlite3_finalize(candidates);}
        Exec("CREATE INDEX source_changed ON snapshot_sources(seq) WHERE changed=1; COMMIT");
    }

    HashSet<string> ReadDeletedParents(Snapshot snapshot)
    {
        var folder=CheckDir(Path.Combine(target,"versions",Name(snapshot.Id)));
        var path=Path.Combine(folder,"changes.jsonl");
        if(Hash(path)!=snapshot.RootHash)throw new IOException(L10n.T("增量日志校验失败：","Delta log checksum mismatch: ")+snapshot.Id);
        var parents=new HashSet<string>(StringComparer.Ordinal);
        foreach(var line in File.ReadLines(path)){
            var delta=Parse<Delta>(line);
            if(delta.Item==null&&delta.Parent!="root")parents.Add(delta.Parent);
        }
        return parents;
    }
    void EnsureFolderParents()
    {
        if(folderParents!=null)return;
        folderParents=new Dictionary<string,(string Parent,string Name)>(StringComparer.Ordinal);
        var stmt=Bind("SELECT parent,name,entry FROM versions WHERE folder=1",[],cache:false);
        try{
            while(Row(stmt)){
                var e=Parse<Entry>(Text(stmt,2));
                if(e.Index.Length>0)folderParents[e.Index]=(Text(stmt),Text(stmt,1));
            }
        }finally{sqlite3_finalize(stmt);}
    }
    HashSet<string> ComputeChangedSources(long number,Snapshot snapshot,IEnumerable<BackupIssue>? inMemoryIssues=null,
        HashSet<string>? deletedParents=null)
    {
        var changed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if(!snapshot.HasChanges)return changed;
        if(snapshot.Plan.Sources.Length<=1){
            foreach(var src in snapshot.Plan.Sources)changed.Add(src.Alias);
            return changed;
        }
        if(inMemoryIssues!=null){
            foreach(var issue in inMemoryIssues)
                if(!string.IsNullOrEmpty(issue.SourceAlias))changed.Add(issue.SourceAlias);
        }else if(snapshot.Partial){
            var istmt=Bind("SELECT item FROM issues WHERE seq=?",[number],cache:false);
            try{
                while(Row(istmt)){
                    var issue=Parse<BackupIssue>(Text(istmt));
                    if(!string.IsNullOrEmpty(issue.SourceAlias))changed.Add(issue.SourceAlias);
                }
            }finally{sqlite3_finalize(istmt);}
        }
        var active=snapshot.Plan.Sources.Select(s=>s.Alias).ToHashSet(StringComparer.OrdinalIgnoreCase);
        changed.IntersectWith(active);
        if(changed.Count==active.Count)return changed;

        void AddFolder(string parent)
        {
            EnsureFolderParents();
            for(int depth=0;depth<=180&&folderParents!.TryGetValue(parent,out var node);depth++){
                if(node.Parent=="root"){
                    if(active.Contains(node.Name))changed.Add(node.Name);
                    break;
                }
                parent=node.Parent;
            }
        }
        if(deletedParents!=null)
            foreach(var parent in deletedParents)AddFolder(parent);

        var vstmt=Bind("SELECT parent,name FROM versions WHERE born=? UNION SELECT parent,name FROM versions WHERE ended=?",[number,number],cache:false);
        try{
            while(Row(vstmt)){
                var parent=Text(vstmt,0);
                var name=Text(vstmt,1);
                if(parent=="root"){
                    if(active.Contains(name))changed.Add(name);
                }else AddFolder(parent);
                if(changed.Count==active.Count)break;
            }
        }finally{sqlite3_finalize(vstmt);}
        return changed;
    }
    void UpgradeCatalog()
    {
        Exec("""
            BEGIN IMMEDIATE;
            CREATE TABLE snapshot_sources(seq INTEGER NOT NULL,path TEXT NOT NULL,identity TEXT NOT NULL,alias TEXT NOT NULL,changed INTEGER NOT NULL,PRIMARY KEY(seq,path));
            CREATE INDEX source_path ON snapshot_sources(path COLLATE NOCASE,seq DESC);
            CREATE INDEX source_identity ON snapshot_sources(identity,seq DESC);
            CREATE INDEX source_changed ON snapshot_sources(seq) WHERE changed=1;
            CREATE TABLE verified(object_key TEXT PRIMARY KEY,stamp INTEGER NOT NULL,due INTEGER NOT NULL) WITHOUT ROWID;
            ALTER TABLE versions ADD COLUMN modified INTEGER;
            ALTER TABLE versions ADD COLUMN size INTEGER;
            ALTER TABLE versions ADD COLUMN folded TEXT;
            """);
        var snapList=new List<(long Seq,Snapshot Snap)>();
        var heads=Bind("SELECT seq,header FROM snapshots ORDER BY seq",[]);
        try{
            while(Row(heads))snapList.Add((sqlite3_column_int64(heads,0),Parse<Snapshot>(Text(heads,1))));
        }finally{sqlite3_reset(heads);}
        foreach(var (num,snap) in snapList){
            var parents=num==snapList[0].Seq&&num>1&&snap.Plan.Sources.Length>1?ReadDeletedParents(snap):null;
            IndexSources(num,snap,deletedParents:parents);
        }
        var rows=Bind("SELECT row_id,entry FROM versions ORDER BY row_id",[]);
        try{
            while(Row(rows)){
                var entry=Parse<Entry>(Text(rows,1));
                Run("UPDATE versions SET modified=?,size=?,folded=? WHERE row_id=?",
                    entry.Modified.Ticks,entry.Length,entry.Name.ToUpperInvariant(),sqlite3_column_int64(rows,0));
            }
        }finally{sqlite3_reset(rows);}
        Exec("PRAGMA user_version=5; COMMIT");
    }
    void IndexSources(long number,Snapshot snapshot,IEnumerable<BackupIssue>? inMemoryIssues=null,
        HashSet<string>? deletedParents=null)
    {
        var changed=ComputeChangedSources(number,snapshot,inMemoryIssues,deletedParents);
        foreach(var src in snapshot.Plan.Sources)
            Run("INSERT INTO snapshot_sources VALUES(?,?,?,?,?)",number,src.Path,src.Identity,src.Alias,changed.Contains(src.Alias)?1:0);
    }
    internal bool IsVerified(Entry item,long change)=>
        Number("SELECT EXISTS(SELECT 1 FROM verified WHERE object_key=? AND stamp=? AND due>?)",
            item.ObjectKey,change,DateTime.UtcNow.Ticks)!=0;

    internal void RecordVerified(Entry item,long change)
    {
        // Stagger scheduled rechecks so a large first backup does not trigger another full read in one run.
        var due=DateTime.UtcNow.AddDays(7+Random.Shared.NextDouble()*21);
        Run("INSERT OR REPLACE INTO verified VALUES(?,?,?)",item.ObjectKey,change,due.Ticks);
    }

    internal void RecordVerifiedBatch(IEnumerable<(string ObjectKey,long Change)> items)
    {
        bool started=false;
        try{
            foreach(var (key,change) in items){
                if(!started){Exec("BEGIN IMMEDIATE;");started=true;}
                var due=DateTime.UtcNow.AddDays(7+Random.Shared.NextDouble()*21);
                Run("INSERT OR REPLACE INTO verified VALUES(?,?,?)",key,change,due.Ticks);
            }
            if(started)Exec("COMMIT");
        }catch{if(started)try{Exec("ROLLBACK");}catch{}throw;}
    }

    void Check(int rc)
    {
        if(rc!=0)throw new IOException(L10n.T($"SQLite 错误 {rc}：",$"SQLite error {rc}: ")+(db==0?L10n.T("无法打开索引","Cannot open index"):Marshal.PtrToStringUTF8(sqlite3_errmsg(db))));
    }
    void Exec(string sql)=>Check(sqlite3_exec(db,sql,0,0,0));
    IntPtr Bind(string sql,object[] values,bool cache=true)
    {
        IntPtr stmt;
        bool created=false;
        if(!cache||!commands.TryGetValue(sql,out stmt)){
            Check(sqlite3_prepare_v2(db,sql,-1,out stmt,0));
            created=true;
            if(cache)commands.Add(sql,stmt);
        }
        try{
            for(int i=0;i<values.Length;i++){
                if(values[i] is string text)Check(sqlite3_bind_text(stmt,i+1,text,-1,-1));
                else Check(sqlite3_bind_int64(stmt,i+1,Convert.ToInt64(values[i])));
            }
            return stmt;
        }catch{
            if(created&&!cache)sqlite3_finalize(stmt);
            else sqlite3_reset(stmt);
            throw;
        }
    }
    bool Row(IntPtr stmt)
    {
        int result=sqlite3_step(stmt);
        if(result==100)return true;
        if(result!=101)Check(result);
        return false;
    }
    static string Text(IntPtr stmt,int col=0)=>Marshal.PtrToStringUTF8(sqlite3_column_text(stmt,col))??throw new IOException(L10n.T("索引缺失字段","Missing column value in index"));
    void Run(string sql,params object[] values)
    {
        var stmt=Bind(sql,values);
        try{if(Row(stmt))throw new IOException(L10n.T("意外的查询结果","Unexpected SQLite query result"));}
        finally{sqlite3_reset(stmt);}
    }
    long Number(string sql,params object[] values)
    {
        var stmt=Bind(sql,values);
        try{return Row(stmt)?sqlite3_column_int64(stmt,0):throw new IOException(L10n.T("时间点不存在","Snapshot not found"));}
        finally{sqlite3_reset(stmt);}
    }
    string Scalar(string sql,params object[] values)
    {
        var stmt=Bind(sql,values);
        try{return Row(stmt)?Text(stmt):throw new IOException(L10n.T("索引缺少记录","Missing record in index"));}
        finally{sqlite3_reset(stmt);}
    }
    static T Parse<T>(string json)=>JsonSerializer.Deserialize<T>(json)??throw new IOException(L10n.T("索引内容为空","Empty index payload"));

    public IEnumerable<Snapshot> History(int skip)
    {
        var repoIdentity=DirId(target);
        var stmt=Bind("SELECT header FROM snapshots ORDER BY seq DESC LIMIT -1 OFFSET ?",[skip],false);
        try{
            while(Row(stmt)){
                var s=Parse<Snapshot>(Text(stmt));
                if(s.Plan.Identity!=repoIdentity)throw new IOException(L10n.T("仓库身份不匹配","Repository identity mismatch"));
                yield return s;
            }
        }finally{sqlite3_finalize(stmt);}
    }
    internal Source[] Sources(CancellationToken ct)
    {
        using var stop=ct.Register(()=>sqlite3_interrupt(db));
        var stmt=Bind("SELECT path,alias,identity,max(seq) FROM snapshot_sources GROUP BY path,identity ORDER BY max(seq) DESC",[]);
        var result=new List<Source>();
        try{
            while(Row(stmt)){
                ct.ThrowIfCancellationRequested();
                result.Add(new Source(Text(stmt),Text(stmt,1),Text(stmt,2)));
            }
        }finally{sqlite3_reset(stmt);}
        return result.ToArray();
    }

    internal Snapshot[] Page(Source? source,bool changes,int offset,int count,CancellationToken ct)
    {
        using var stop=ct.Register(()=>sqlite3_interrupt(db));
        IntPtr stmt;
        if(source!=null){
            string filter="WHERE (path=? COLLATE NOCASE OR identity=?)"+(changes?" AND changed=1":"");
            stmt=Bind($"""
                SELECT header FROM snapshots WHERE seq IN (
                    SELECT DISTINCT seq FROM snapshot_sources {filter} ORDER BY seq DESC LIMIT ? OFFSET ?
                ) ORDER BY seq DESC
                """,[source.Path,source.Identity,count,offset]);
        }else if(changes){
            stmt=Bind("""
                SELECT s.header FROM snapshots s
                WHERE EXISTS (SELECT 1 FROM snapshot_sources ss WHERE ss.seq=s.seq AND ss.changed=1)
                   OR EXISTS (SELECT 1 FROM versions v WHERE v.born=s.seq OR v.ended=s.seq)
                ORDER BY s.seq DESC LIMIT ? OFFSET ?
                """,[count,offset]);
        }else{
            stmt=Bind("SELECT header FROM snapshots ORDER BY seq DESC LIMIT ? OFFSET ?",[count,offset]);
        }
        var result=new List<Snapshot>();
        var identity=DirId(target);
        try{
            while(Row(stmt)){
                ct.ThrowIfCancellationRequested();
                var snap=Parse<Snapshot>(Text(stmt));
                if(snap.Plan.Identity!=identity)throw new IOException(L10n.T("仓库身份不匹配","Repository identity mismatch"));
                result.Add(snap);
            }
        }finally{sqlite3_reset(stmt);}
        return result.ToArray();
    }

    internal int SnapshotOffset(Source? source,bool changes,string snapshotId,CancellationToken ct)
    {
        using var stop=ct.Register(()=>sqlite3_interrupt(db));
        var seqStmt=Bind("SELECT seq FROM snapshots WHERE id=?",[snapshotId]);
        long targetSeq;
        try{
            if(!Row(seqStmt))return -1;
            targetSeq=sqlite3_column_int64(seqStmt,0);
        }finally{sqlite3_reset(seqStmt);}
        if(source!=null){
            string filter="WHERE (path=? COLLATE NOCASE OR identity=?)"+(changes?" AND changed=1":"");
            long present=Number($"SELECT EXISTS(SELECT 1 FROM snapshot_sources {filter} AND seq=?)",source.Path,source.Identity,targetSeq);
            if(present==0)return -1;
            return (int)Number($"SELECT count(DISTINCT seq) FROM snapshot_sources {filter} AND seq>?",source.Path,source.Identity,targetSeq);
        }
        if(changes){
            long present=Number("""
                SELECT EXISTS(SELECT 1 FROM snapshot_sources WHERE seq=? AND changed=1)
                    OR EXISTS(SELECT 1 FROM versions WHERE born=? OR ended=?)
                """,targetSeq,targetSeq,targetSeq);
            if(present==0)return -1;
            return (int)Number("""
                SELECT count(*) FROM snapshots s WHERE s.seq>? AND (
                    EXISTS(SELECT 1 FROM snapshot_sources ss WHERE ss.seq=s.seq AND ss.changed=1)
                    OR EXISTS(SELECT 1 FROM versions v WHERE v.born=s.seq OR v.ended=s.seq))
                """,targetSeq);
        }
        return (int)Number("SELECT count(*) FROM snapshots WHERE seq>?",targetSeq);
    }

    public BackupIssue[] Issues(string id)
    {
        if(schemaVersion<4)return [];
        long at=Number("SELECT seq FROM snapshots WHERE id=?",id);
        var stmt=Bind("SELECT item FROM issues WHERE seq=? ORDER BY idx",[at],false);
        var list=new List<BackupIssue>();
        try{
            while(Row(stmt))list.Add(Parse<BackupIssue>(Text(stmt)));
        }finally{sqlite3_finalize(stmt);}
        return list.ToArray();
    }
    static (string Order,string Match) BuildChildClauses(int sort,bool descending,string filter)
    {
        string direction=descending?"DESC":"ASC";
        string order=sort switch{
            1=>"modified "+direction+", folded,name",
            2=>"size "+direction+", folded,name",
            _=>descending?"folded DESC,name DESC":"folded,name"
        };
        return (order,filter.Length==0?"":" AND instr(folded,?)>0");
    }

    public IEnumerable<Entry> Children(string id,string parent,CancellationToken ct,int skip=0,int limit=-1,string filter="",int sort=0,bool descending=false)
    {
        long at=Number("SELECT seq FROM snapshots WHERE id=?",id);
        using var stop=ct.Register(()=>sqlite3_interrupt(db));
        var (order,match)=BuildChildClauses(sort,descending,filter);
        object[] args=filter.Length==0?[parent,at,at,limit,skip]:[parent,at,at,filter.ToUpperInvariant(),limit,skip];
        var stmt=Bind($"""
            SELECT entry FROM versions WHERE parent=? AND born<=? AND (ended IS NULL OR ended>?){match}
            ORDER BY folder DESC,{order} LIMIT ? OFFSET ?
            """,args,false);
        try{
            while(Row(stmt)){
                ct.ThrowIfCancellationRequested();
                var entry=Parse<Entry>(Text(stmt));
                Name(entry.Name);
                yield return entry;
            }
        }finally{sqlite3_finalize(stmt);}
    }

    internal int ChildOffset(string id,string parent,string targetName,CancellationToken ct,string filter="",int sort=0,bool descending=false)
    {
        long at=Number("SELECT seq FROM snapshots WHERE id=?",id);
        using var stop=ct.Register(()=>sqlite3_interrupt(db));
        var (order,match)=BuildChildClauses(sort,descending,filter);
        object[] args=filter.Length==0?[parent,at,at]:[parent,at,at,filter.ToUpperInvariant()];
        var stmt=Bind($"""
            SELECT name FROM versions WHERE parent=? AND born<=? AND (ended IS NULL OR ended>?){match}
            ORDER BY folder DESC,{order}
            """,args,false);
        try{
            int idx=0;
            while(Row(stmt)){
                ct.ThrowIfCancellationRequested();
                if(string.Equals(Text(stmt),targetName,StringComparison.Ordinal))return idx;
                idx++;
            }
            return -1;
        }finally{sqlite3_finalize(stmt);}
    }

    internal (long Snapshots,long Versions,long Issues,long Bytes) Inventory()=>
        (Number("SELECT count(*) FROM snapshots"),Number("SELECT count(*) FROM versions"),
         Number("SELECT count(*) FROM issues"),Number("SELECT coalesce(sum(bytes),0) FROM versions"));

    public void CheckIndex(Snapshot s)
    {
        if(Scalar("PRAGMA quick_check")!="ok")throw new IOException(L10n.T("SQLite 索引自检失败","SQLite index quick_check failed"));
        var dir=CheckDir(Path.Combine(target,"versions",Name(s.Id)));
        if(Hash(Path.Combine(dir,"changes.jsonl"))!=s.RootHash)
            throw new IOException(L10n.T("当前快照的增量日志校验失败","Snapshot delta log checksum mismatch"));
        if(s.IssuesHash.Length>0){
            var issueFile=Path.Combine(dir,"issues.jsonl");
            if(!File.Exists(issueFile)||Hash(issueFile)!=s.IssuesHash)
                throw new IOException(L10n.T("当前快照的异常明细日志校验失败","Snapshot issue log checksum mismatch"));
        }
    }

    public Entry Lookup(string id,string parent,string name)
    {
        Name(name);
        var at=Number("SELECT seq FROM snapshots WHERE id=?",id);
        var stmt=Bind("SELECT entry FROM versions WHERE parent=? AND name=? AND born<=? AND (ended IS NULL OR ended>?)",[parent,name,at,at]);
        try{
            if(!Row(stmt))throw new IOException(L10n.T("此时间点不存在该项目：","Item does not exist in this snapshot: ")+name);
            var item=Parse<Entry>(Text(stmt));
            if(item.Name!=name)throw new IOException(L10n.T("索引名称不一致","Index entry name mismatch"));
            return item;
        }finally{sqlite3_reset(stmt);}
    }

    public (long RowId,Entry Item)? FindEntry(string parent,string name)
    {
        var stmt=Bind("SELECT row_id,entry FROM versions WHERE parent=? AND name=? AND ended IS NULL",[parent,name]);
        try{
            if(!Row(stmt))return null;
            return (sqlite3_column_int64(stmt,0),Parse<Entry>(Text(stmt,1)));
        }finally{sqlite3_reset(stmt);}
    }
    public void MarkSeen(long rowId)=>Run("INSERT OR IGNORE INTO seen VALUES(?)",rowId);
    public void AddIssue(BackupIssue issue)=>pendingIssues.Add(issue);
    void Apply(Delta delta,int encoded=0)
    {
        Run("UPDATE versions SET ended=? WHERE parent=? AND name=? AND ended IS NULL",seq,delta.Parent,delta.Name);
        if(delta.Item is Entry e){
            if(Name(e.Name)!=delta.Name)throw new IOException(L10n.T("版本记录名称不匹配","Version record name mismatch"));
            Run("INSERT INTO versions(parent,name,born,folder,entry,bytes,log_bytes,modified,size,folded) VALUES(?,?,?,?,?,?,?,?,?,?)",
                delta.Parent,delta.Name,seq,e.Folder?1:0,JsonSerializer.Serialize(e),checked(e.Length+StreamsLength(e.Streams)),encoded==0?JsonSerializer.SerializeToUtf8Bytes(delta).Length+Environment.NewLine.Length:encoded,
                e.Modified.Ticks,e.Length,e.Name.ToUpperInvariant());
            if(e.Folder&&e.Index.Length>0&&folderParents!=null)folderParents[e.Index]=(delta.Parent,delta.Name);
        }
    }
    public void Put(string parent,Entry entry)
    {
        var change=new Delta(parent,entry.Name,entry);
        var line=JsonSerializer.Serialize(change);
        Apply(change,System.Text.Encoding.UTF8.GetByteCount(line)+Environment.NewLine.Length);
        log!.WriteLine(line);
    }
    public void Begin(string pending)
    {
        Exec("CREATE TEMP TABLE seen(id INTEGER PRIMARY KEY);BEGIN IMMEDIATE;");
        seq++;
        Id=$"v3_{seq:D14}_{Guid.NewGuid():N}";
        pendingDir=pending;
        pendingIssues.Clear();
        IssuesHash="";
        log=new StreamWriter(new FileStream(Path.Combine(pending,"changes.jsonl"),FileMode.CreateNew));
    }
    public string Seal(CancellationToken ct)
    {
        // End versions absent from this successful scan, including removed subtrees.
        const string missing="ended IS NULL AND born<? AND row_id NOT IN (SELECT id FROM seen)";
        var stmt=Bind("SELECT parent,name FROM versions WHERE "+missing,[seq]);
        try{
            while(Row(stmt)){
                ct.ThrowIfCancellationRequested();
                log!.WriteLine(JsonSerializer.Serialize(new Delta(Text(stmt),Text(stmt,1),null)));
            }
        }finally{sqlite3_reset(stmt);}
        Run("UPDATE versions SET ended=? WHERE "+missing,seq,seq);
        var path=((FileStream)log!.BaseStream).Name;
        log.Flush();
        ((FileStream)log.BaseStream).Flush(true);
        log.Dispose();log=null;
        if(pendingIssues.Count>0){
            var issuePath=Path.Combine(pendingDir,"issues.jsonl");
            using(var fs=new FileStream(issuePath,FileMode.CreateNew))
            using(var writer=new StreamWriter(fs)){
                foreach(var issue in pendingIssues)writer.WriteLine(JsonSerializer.Serialize(issue));
                writer.Flush();
                fs.Flush(true);
            }
            IssuesHash=Hash(issuePath);
        }else IssuesHash="";
        return Hash(path);
    }
    static string Hash(string file)
    {
        if(File.GetAttributes(file).HasFlag(FileAttributes.ReparsePoint))throw new IOException(L10n.T("无效的增量日志","Invalid delta log"));
        using var f=File.OpenRead(file);
        return Convert.ToHexString(SHA256.HashData(f));
    }
    public void Commit(Snapshot snapshot,HashSet<string>? deletedParents=null)
    {
        var dir=Path.Combine(target,"versions",Name(snapshot.Id));
        var issueFile=Path.Combine(dir,"issues.jsonl");
        long bytes=new FileInfo(Path.Combine(dir,"snapshot.json")).Length+new FileInfo(Path.Combine(dir,"changes.jsonl")).Length+(File.Exists(issueFile)?new FileInfo(issueFile).Length:0);
        Run("INSERT INTO snapshots VALUES(?,?,?,?)",seq,snapshot.Id,JsonSerializer.Serialize(snapshot),bytes);
        IndexSources(seq,snapshot,pendingIssues,deletedParents);
        for(int i=0;i<pendingIssues.Count;i++)
            Run("INSERT INTO issues VALUES(?,?,?)",seq,i,JsonSerializer.Serialize(pendingIssues[i]));
        pendingIssues.Clear();
        Retire(snapshot);
        Exec("COMMIT");
    }
    // Immutable deltas are published by a single directory rename before SQL COMMIT.
    // Replay only a missing tail after a crash, or all records for a fresh database.
    public void Recover(Plan p,CancellationToken ct)
    {
        var versions=CheckDir(Directory.CreateDirectory(Path.Combine(target,"versions")).FullName);
        if(seq>0){
            var head=Scalar("SELECT id FROM snapshots WHERE seq=?",seq);
            if(!Directory.Exists(Root(p,head)))throw new IOException(L10n.T("已提交的快照目录缺失：","Committed snapshot folder missing: ")+head);
            if(!File.Exists(Pending(target))&&!Directory.EnumerateDirectories(versions,$"v3_{seq+1:D14}_*").Any())return;
        }
        var dirs=Directory.EnumerateDirectories(versions,"v3_*")
            .Where(x=>File.Exists(Path.Combine(x,"snapshot.json"))).Select(x=>Path.GetFileName(x)).Order(StringComparer.Ordinal).ToArray();
        if(dirs.Length==0){
            if(seq!=0)throw new IOException(L10n.T("快照目录缺失","Snapshot directory missing"));
            ClearPending();
            return;
        }
        var latest=Read<Snapshot>(Path.Combine(CheckDir(Root(p,dirs[^1])),"snapshot.json"));
        if(latest.Plan.Identity!=p.Identity||latest.First<1||latest.Id!=dirs[^1])throw new IOException(L10n.T("快照头异常","Invalid snapshot header"));
        var floor=latest.First;
        MarkPending();
        if(seq<floor-1){
            var anchor=Path.Combine(CheckDir(Root(p,latest.BaseId)),"baseline.jsonl");
            if(Hash(anchor)!=latest.BaseHash)throw new IOException(L10n.T("历史基线校验失败","Historical baseline checksum mismatch"));
            Exec("BEGIN IMMEDIATE; DELETE FROM snapshots; DELETE FROM versions; DELETE FROM issues; DELETE FROM snapshot_sources; DELETE FROM verified;");
            folderParents=null;
            seq=floor-1;
            foreach(var line in File.ReadLines(anchor)){
                ct.ThrowIfCancellationRequested();
                Apply(Parse<Delta>(line));
            }
            Exec("COMMIT");
        }
        foreach(var id in dirs){
            if(string.CompareOrdinal(id,$"v3_{seq+1:D14}_")<0)continue;
            if(!id.StartsWith($"v3_{seq+1:D14}_",StringComparison.Ordinal))throw new IOException(L10n.T("增量日志序号不连续","Non-contiguous snapshot sequence number"));
            var folder=CheckDir(Root(p,id));
            var s=Read<Snapshot>(Path.Combine(folder,"snapshot.json"));
            var path=Path.Combine(folder,"changes.jsonl");
            if(s.Id!=id||s.Plan.Identity!=p.Identity||Hash(path)!=s.RootHash)throw new IOException(L10n.T("增量日志校验失败：","Delta log checksum mismatch: ")+id);
            pendingIssues.Clear();
            if(s.IssuesHash.Length>0){
                var issuePath=Path.Combine(folder,"issues.jsonl");
                if(!File.Exists(issuePath)||Hash(issuePath)!=s.IssuesHash)throw new IOException(L10n.T("异常明细日志校验失败：","Issue log checksum mismatch: ")+id);
                foreach(var line in File.ReadLines(issuePath)){
                    ct.ThrowIfCancellationRequested();
                    if(!string.IsNullOrWhiteSpace(line))pendingIssues.Add(Parse<BackupIssue>(line));
                }
            }
            Exec("BEGIN IMMEDIATE");
            seq++;
            // The baseline omits rows ending at the retention boundary.
            HashSet<string>? deletedParents=seq==floor&&floor>1&&s.Plan.Sources.Length>1?new(StringComparer.Ordinal):null;
            foreach(var line in File.ReadLines(path)){
                ct.ThrowIfCancellationRequested();
                var delta=Parse<Delta>(line);
                if(delta.Item==null&&delta.Parent!="root")deletedParents?.Add(delta.Parent);
                Apply(delta);
            }
            Commit(s,deletedParents);
        }
        ClearPending();
    }
    public static string Pending(string repo)=>Path.Combine(repo,"database","publishing");
    public void MarkPending()
    {
        var path=Pending(target);
        if(!File.Exists(path)){
            using var marker=new FileStream(path,FileMode.CreateNew);
            marker.WriteByte(1);
            marker.Flush(true);
        }
    }
    public void ClearPending()=>File.Delete(Pending(target));
    public void Dispose()
    {
        try{log?.Dispose();log=null;}
        finally{
            foreach(var stmt in commands.Values)sqlite3_finalize(stmt);
            commands.Clear();
            if(db!=0)sqlite3_close_v2(db);
            db=0;
        }
    }
}
