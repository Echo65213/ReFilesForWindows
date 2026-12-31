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

    internal SearchHit[] Search(string term,bool exact,int offset,int count,CancellationToken ct)
    {
        using var stop=ct.Register(()=>sqlite3_interrupt(db));
        ct.ThrowIfCancellationRequested();
        Exec("BEGIN; CREATE TEMP TABLE matches(row_id INTEGER PRIMARY KEY,born INTEGER,ended INTEGER);");
        // Materialize matching version IDs only. Never expand the entire snapshot × file history.
        var match=exact?"name=? COLLATE NOCASE":"instr(lower(name),lower(?))>0";
        Run($"INSERT INTO matches SELECT row_id,born,coalesce(ended,9223372036854775807) FROM versions WHERE folder=0 AND {match}",term);
        if(Number("SELECT count(*) FROM matches")==0)return [];

        var rows=Bind("""
            SELECT s.header,v.entry,v.parent FROM snapshots s
            CROSS JOIN matches m CROSS JOIN versions v
            WHERE s.seq>=(SELECT min(born) FROM matches) AND s.seq<(SELECT max(ended) FROM matches)
              AND m.born<=s.seq AND m.ended>s.seq AND v.row_id=m.row_id
            ORDER BY s.seq DESC,m.row_id DESC LIMIT ? OFFSET ?
            """,[count,offset]);
        var hits=new List<SearchHit>();
        var folders=new Dictionary<string,(string Parent,string Name)>();
        // A folder retains its Index across timestamp changes. A move or rename creates a new Index.
        var dirs=Bind("SELECT parent,entry FROM versions WHERE folder=1",[]);
        while(Row(rows)){
            ct.ThrowIfCancellationRequested();
            var snap=Parse<Snapshot>(Text(rows));
            var file=Parse<Entry>(Text(rows,1));
            var parent=Text(rows,2);
            var parts=new Stack<string>();
            while(parent!="root"){
                if(parts.Count>180)throw new IOException("目录层级异常");
                while(!folders.ContainsKey(parent)){
                    ct.ThrowIfCancellationRequested();
                    if(!Row(dirs))throw new IOException("备份索引缺少父目录");
                    var folder=Parse<Entry>(Text(dirs,1));
                    folders[folder.Index]=(Text(dirs),Name(folder.Name));
                }
                var node=folders[parent];
                parts.Push(node.Name);
                parent=node.Parent;
            }
            var path=parts.ToArray();
            var source=snap.Plan.Sources.Single(x=>x.Alias==path[0]);
            hits.Add(new(snap,file,path,Path.Combine(source.Path,Path.Combine(path[1..]),Name(file.Name))));
        }
        return hits.ToArray();
    }
}

public sealed partial class Engine
{
    public static SearchHit[] SearchHistory(Plan plan,string term,bool exact,int offset,int count,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        CheckRepo(plan);
        using var index=new DirectoryIndex(plan.Target);
        try{return index.Search(term,exact,offset,count,ct);}
        catch(IOException) when(ct.IsCancellationRequested){throw new OperationCanceledException(ct);}
    }
}
