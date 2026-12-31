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
    readonly string target;
    IntPtr db;
    StreamWriter? log;
    string pendingDir="";
    long seq,schemaVersion;
    public string Id {get;private set;}="";
    public string IssuesHash {get;private set;}="";

    internal record Delta(string Parent,string Name,Entry? Item);
    public static string Database(string target)=>Path.Combine(target,"database","catalog.db");

    public DirectoryIndex(string target,bool writer=false)
    {
        this.target=target;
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
            Check(sqlite3_open_v2(path,out db,writer?6:1,0));
            Check(sqlite3_busy_timeout(db,5000));
            Exec("PRAGMA trusted_schema=OFF;PRAGMA cache_size=-4096;PRAGMA temp_store=FILE;");
            var version=Number("PRAGMA user_version");
            if(writer){
                if(version is not (0 or 3 or 4))throw new IOException(L10n.T("索引版本不受支持","Unsupported index schema version"));
                if(version==0)Exec("PRAGMA auto_vacuum=FULL");
                if(Scalar("PRAGMA journal_mode=WAL")!="wal")throw new IOException(L10n.T("无法启用 SQLite WAL","Failed to enable SQLite WAL mode"));
                Exec("PRAGMA synchronous=FULL;");
                if(version==0){
                    Exec("BEGIN IMMEDIATE;"+Schema);
                    Run("INSERT INTO repository VALUES(?)",DirId(target));
                    Exec("COMMIT");
                    version=4;
                }else if(version==3){
                    Exec("BEGIN IMMEDIATE; CREATE TABLE IF NOT EXISTS issues(seq INTEGER NOT NULL, idx INTEGER NOT NULL, item TEXT NOT NULL, PRIMARY KEY(seq, idx)); PRAGMA user_version=4; COMMIT;");
                    version=4;
                }
            }
            if(version is not (3 or 4)||Scalar("SELECT identity FROM repository")!=DirId(target))
                throw new IOException(L10n.T("索引版本或仓库身份不匹配","Index version or repository identity mismatch"));
            schemaVersion=version;
            seq=Number("SELECT coalesce(max(seq),0) FROM snapshots");
        }catch{Dispose();throw;}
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
    public IEnumerable<Entry> Children(string id,string parent,CancellationToken ct,int skip=0)
    {
        long at=Number("SELECT seq FROM snapshots WHERE id=?",id);
        var stmt=Bind("""
            SELECT entry FROM versions WHERE parent=? AND born<=? AND (ended IS NULL OR ended>?)
            ORDER BY folder DESC,name LIMIT -1 OFFSET ?
            """,[parent,at,at,skip],false);
        try{
            while(Row(stmt)){
                ct.ThrowIfCancellationRequested();
                var entry=Parse<Entry>(Text(stmt));
                Name(entry.Name);
                yield return entry;
            }
        }finally{sqlite3_finalize(stmt);}
    }

    public void CheckIndex(Snapshot s)
    {
        if(Scalar("PRAGMA quick_check")!="ok")throw new IOException(L10n.T("SQLite 索引自检失败","SQLite index quick_check failed"));
        var dir=CheckDir(Root(s.Plan,s.Id));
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
            Run("INSERT INTO versions(parent,name,born,folder,entry,bytes,log_bytes) VALUES(?,?,?,?,?,?,?)",
                delta.Parent,delta.Name,seq,e.Folder?1:0,JsonSerializer.Serialize(e),checked(e.Length+(e.Streams?.Sum(x=>x.Length)??0)),encoded==0?JsonSerializer.SerializeToUtf8Bytes(delta).Length+Environment.NewLine.Length:encoded);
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
    public void Commit(Snapshot snapshot)
    {
        var dir=Root(snapshot.Plan,snapshot.Id);
        var issueFile=Path.Combine(dir,"issues.jsonl");
        long bytes=new FileInfo(Path.Combine(dir,"snapshot.json")).Length+new FileInfo(Path.Combine(dir,"changes.jsonl")).Length+(File.Exists(issueFile)?new FileInfo(issueFile).Length:0);
        Run("INSERT INTO snapshots VALUES(?,?,?,?)",seq,snapshot.Id,JsonSerializer.Serialize(snapshot),bytes);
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
            Exec("BEGIN IMMEDIATE; DELETE FROM snapshots; DELETE FROM versions; DELETE FROM issues;");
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
            foreach(var line in File.ReadLines(path)){
                ct.ThrowIfCancellationRequested();
                Apply(Parse<Delta>(line));
            }
            Commit(s);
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
