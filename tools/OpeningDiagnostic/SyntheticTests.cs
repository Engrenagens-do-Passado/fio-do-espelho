using System.Text;
using System.Text.Json;
using helengine.demake.unreal3;

namespace OpeningDiagnostic;

public static class SyntheticTests {
    // Independent minimal 536/43 package: one class import, one empty event export.
    static byte[] Fixture(ushort licensee = 43) {
        string[] names = ["Core","Class","SeqEvent_Synthetic","TrainingCandidate","None"];
        using var stream = new MemoryStream(); using var w = new BinaryWriter(stream,Encoding.UTF8,true);
        w.Write(new byte[109]);
        foreach (string name in names) { w.Write(name.Length + 1); w.Write(Encoding.Latin1.GetBytes(name + "\0")); w.Write(0L); }
        int imports = (int)stream.Position;
        foreach (int n in new[] {0,0,1,0,0,2,0}) w.Write(n);
        int exports = (int)stream.Position, end = exports + 72;
        foreach (int n in new[] {-1,0,0,3,0,0,0,0,0,end}) w.Write(n);
        w.Write(new byte[32]);
        stream.Position=0; w.Write(PackageVersion.Tag); w.Write(((int)licensee<<16)|536); w.Write(end); w.Write(5); w.Write("None\0"u8); w.Write(0);
        foreach (int n in new[] {names.Length,109,1,exports,1,imports,end}) w.Write(n);
        stream.Position=69; w.Write(1);
        return stream.ToArray();
    }
    public static int Run(string folder) {
        if (Directory.Exists(folder) || File.Exists(folder)) throw new IOException("Test folder must be new.");
        Directory.CreateDirectory(folder); int checks=0;
        void Require(bool value,string name) { if (!value) throw new InvalidDataException("Test failed: "+name); checks++; }
        void Reject(Action action,string name) { bool rejected=false; try { action(); } catch (Exception e) when (e is InvalidDataException or IOException or JsonException) {rejected=true;} Require(rejected,name); }
        var rules = new Rules("synthetic",1,536,43,["^fixture\\.me1$"],"^SeqEvent_","training","Synthetic only");
        string source=Path.Combine(folder,"fixture.me1"); byte[] bytes=Fixture(); File.WriteAllBytes(source,bytes);
        Candidate candidate = new("fixture.me1",bytes.Length,PackageTable.Hash(bytes),true,null);
        var p = Diagnostic.Inspect(folder,candidate,rules);
        Require(p.Status=="tables-read" && p.Imports==1 && p.Exports==1,"verified table read");
        Require(p.EventCandidates.Length==1 && p.EventCandidates[0].Id==1 && p.EventCandidates[0].TrainingNameCandidate,"event candidate provenance");
        Require(p.ImportReferences.Length==1 && p.ImportReferences[0].Id==-1 && p.ImportReferences[0].Kind=="Class","signed import evidence");
        Require(p.EventCandidates[0].Path=="fixture.TrainingCandidate","qualified export path");
        Require(Diagnostic.Inspect(folder,candidate with { Hash=new string('0',64) },rules).Status=="failure","changed hash rejected");
        Require(Diagnostic.Inspect(folder,candidate with { Hash=null },rules).Status=="failure","missing hash rejected");
        Require(Diagnostic.Inspect(folder,candidate with { Bytes=bytes.Length+1 },rules).Status=="failure","changed length rejected");
        Require(Diagnostic.Inspect(folder,candidate with { File="missing.me1" },rules).Status=="failure","missing source distinguished");
        Require(Diagnostic.Inspect(folder,candidate,rules with {Licensee=44}).Status=="failure","neighboring variant rejected");
        Require(Diagnostic.Inspect(folder,candidate,rules with {EventClassPattern="^Never$"}).EventCandidates.Length==0,"second criterion empty without reader failure");
        Reject(()=>Diagnostic.SafePath(folder,"../escape.me1"),"parent traversal rejected");
        Reject(()=>Diagnostic.SafePath(folder,source),"absolute path rejected");
        string inventory=Path.Combine(folder,"inventory.jsonl"), ruleFile=Path.Combine(folder,"rules.json");
        string row=JsonSerializer.Serialize(new {file="fixture.me1",bytes=bytes.Length,tablesRead=1,proof=new {Sha256=candidate.Hash},failure=(string?)null});
        File.WriteAllText(inventory,row+Environment.NewLine); File.WriteAllText(ruleFile,JsonSerializer.Serialize(rules));
        var report=Diagnostic.Run(folder,inventory,ruleFile,true);
        Require(report.Candidates==1 && report.TablesRead==1 && !report.TemporalCoverageConfirmed,"report never claims temporal coverage");
        Require(Diagnostic.Run(folder,inventory,ruleFile,false).TablesRead==0,"survey does not claim current table verification");
        var empty=Diagnostic.Select(inventory,rules with {CandidatePatterns=["^absent$"]});
        Require(empty.Selected.Length==0 && empty.Rows==1,"no candidate distinct from malformed inventory");
        File.AppendAllText(inventory,row+Environment.NewLine); Reject(()=>Diagnostic.Select(inventory,rules),"duplicate rows rejected");
        File.WriteAllText(inventory,"{"); Reject(()=>Diagnostic.Select(inventory,rules),"malformed inventory rejected");
        byte[] bad=Fixture(44); File.WriteAllBytes(source,bad);
        Require(Diagnostic.Inspect(folder,candidate with {Bytes=bad.Length,Hash=PackageTable.Hash(bad)},rules).Status=="failure","actual neighboring variant rejected");
        File.WriteAllBytes(source,bytes[..^1]); Require(Diagnostic.Inspect(folder,candidate with {Bytes=bytes.Length-1,Hash=PackageTable.Hash(bytes[..^1])},rules).Status=="failure","truncated table rejected");
        Console.WriteLine($"PASS {checks} synthetic diagnostic checks; private fixtures: {Path.GetFullPath(folder)}"); return 0;
    }
}
