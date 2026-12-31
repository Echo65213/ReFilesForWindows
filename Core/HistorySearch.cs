using System.Runtime.InteropServices;
using static TimeBackup.Storage;

namespace TimeBackup;

public record SearchHit(Snapshot Snapshot,Entry Item,string[] Parts,string FullPath)
{
    public string BackupTime=>Snapshot.Start.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss.fff");
}

internal sealed partial class DirectoryIndex
{
    [DllImport(Sqlite,CallingConvention=CallingConvention.Cdecl)]
    static extern void sqlite3_interrupt(IntPtr db);

    internal SearchHit[] Search(string term,bool exact,int offset,int count,CancellationToken ct,Source? sourceFilter=null)
    {
        using var stop=ct.Register(()=>sqlite3_interrupt(db));
        ct.ThrowIfCancellationRequested();
        // Each version covers [born, ended). Only its last retained snapshot is needed.
        Exec("BEGIN; CREATE TEMP TABLE matches(last_seq INTEGER,row_id INTEGER,PRIMARY KEY(last_seq,row_id)) WITHOUT ROWID;");
        IntPtr rows=0,dirs=0;
        try{
            var match=exact?"folded=?":"instr(folded,?)>0";
            Run($"INSERT INTO matches SELECT coalesce(ended-1,(SELECT max(seq) FROM snapshots)),row_id FROM versions WHERE folder=0 AND {match}",term.ToUpperInvariant());
            rows=Bind("""
                SELECT s.header,v.entry,v.parent,coalesce(n.entry,'') FROM matches m
                CROSS JOIN versions v CROSS JOIN snapshots s
                LEFT JOIN versions n ON n.parent=v.parent AND n.name=v.name AND n.born=v.ended AND n.folder=0
                WHERE v.row_id=m.row_id AND s.seq=m.last_seq
                ORDER BY m.last_seq DESC,m.row_id DESC
                """,[],cache:false);
            var hits=new List<SearchHit>();
            var folders=new Dictionary<string,(string Parent,string Name)>();
            // A folder retains its Index across timestamp changes. A move or rename creates a new Index.
            dirs=Bind("SELECT parent,entry FROM versions WHERE folder=1",[],cache:false);
            while(hits.Count<count&&Row(rows)){
                ct.ThrowIfCancellationRequested();
                var file=Parse<Entry>(Text(rows,1));
                // A timestamp-only change can create another row. Compare only adjacent versions
                // so a deletion or a return to earlier contents starts a new run.
                var following=Text(rows,3);
                if(following.Length>0){
                    var next=Parse<Entry>(following);
                    if(file.Hash==next.Hash&&file.Length==next.Length&&
                       (file.Streams??[]).SequenceEqual(next.Streams??[]))continue;
                }
                var snap=Parse<Snapshot>(Text(rows));
                var parent=Text(rows,2);
                var parts=new Stack<string>();
                while(parent!="root"){
                    if(parts.Count>180)throw new IOException(L10n.T("目录层级异常","Invalid directory nesting"));
                    while(!folders.ContainsKey(parent)){
                        ct.ThrowIfCancellationRequested();
                        if(!Row(dirs))throw new IOException(L10n.T("备份索引缺少父目录","Parent folder missing from backup index"));
                        var folder=Parse<Entry>(Text(dirs,1));
                        folders[folder.Index]=(Text(dirs),Name(folder.Name));
                    }
                    var node=folders[parent];
                    parts.Push(node.Name);
                    parent=node.Parent;
                }
                var path=parts.ToArray();
                var source=snap.Plan.Sources.Single(x=>x.Alias==path[0]);
                if(sourceFilter!=null&&!SameSource(source,sourceFilter))continue;
                if(offset>0){offset--;continue;}
                hits.Add(new(snap,file,path,Path.Combine(source.Path,Path.Combine(path[1..]),Name(file.Name))));
            }
            return hits.ToArray();
        }finally{
            if(rows!=0)sqlite3_finalize(rows);
            if(dirs!=0)sqlite3_finalize(dirs);
            try{Exec("ROLLBACK;");}catch{}
        }
    }
    static bool SameSource(Source a,Source b)=>
        (!string.IsNullOrEmpty(a.Identity)&&!string.IsNullOrEmpty(b.Identity)&&a.Identity==b.Identity)||
        string.Equals(a.Path,b.Path,StringComparison.OrdinalIgnoreCase);
}

public sealed partial class Engine
{
    public static SearchHit[] SearchHistory(Plan plan,string term,bool exact,int offset,int count,CancellationToken ct,Source? sourceFilter=null)
    {
        ct.ThrowIfCancellationRequested();
        CheckRepo(plan);
        using var index=new DirectoryIndex(plan.Target);
        try{return index.Search(term,exact,offset,count,ct,sourceFilter);}
        catch(IOException) when(ct.IsCancellationRequested){throw new OperationCanceledException(ct);}
    }
}
