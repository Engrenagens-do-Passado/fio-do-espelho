using System.Text.Json;
using System.Text.RegularExpressions;
using helengine.demake.unreal3;

namespace OpeningDiagnostic;

public sealed record Rules(string Id, int AppId, ushort Version, ushort Licensee, string[] CandidatePatterns,
    string EventClassPattern, string TrainingNamePattern, string Note);
public sealed record Candidate(string File, long Bytes, string? Hash, bool PriorTables, string? PriorFailure);
public sealed record ObjectEvidence(int Id, string Kind, string Name, string Path, int Parent, int Class,
    int Offset, int Bytes, string Sha256, bool TrainingNameCandidate);
public sealed record DependencyEvidence(int Id, string Kind, string Name, string Path, int Parent, string ClassPackage);
public sealed record PackageEvidence(string File, string Status, string? Error, string? Version, string? Sha256,
    string? ExpandedSha256, int Imports, int Exports, ObjectEvidence[] EventCandidates, DependencyEvidence[] ImportReferences);
public sealed record Report(string Id, int AppId, string InventorySha256, string RulesSha256,
    string ReaderAssemblySha256, int InventoryRows, int Candidates, int TablesRead, int Failed,
    bool TemporalCoverageConfirmed, string[] Limits, Candidate[] Selection, PackageEvidence[] Packages);

public static class Diagnostic {
    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true };
    static Regex Pattern(string value) => new(value, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromSeconds(2));
    public static string SafePath(string root, string relative) {
        if (Path.IsPathRooted(relative) || relative.Contains(':')) throw new InvalidDataException("Rooted inventory path.");
        string full = Path.GetFullPath(Path.Combine(root, relative.Replace('/', Path.DirectorySeparatorChar)));
        string prefix = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Inventory path escapes source root.");
        for (string? path = full; path != null && path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase); path = Path.GetDirectoryName(path))
            if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Reparse point in source path.");
        return full;
    }
    public static (int Rows, Candidate[] Selected) Select(string inventory, Rules rules) {
        var patterns = rules.CandidatePatterns.Select(Pattern).ToArray();
        var result = new List<Candidate>(); var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase); int rows = 0;
        foreach (string line in File.ReadLines(inventory)) {
            rows++; using var doc = JsonDocument.Parse(line); var row = doc.RootElement;
            string file = row.GetProperty("file").GetString() ?? throw new InvalidDataException("Null inventory path.");
            if (!seen.Add(file.Replace('\\', '/'))) throw new InvalidDataException("Duplicate inventory path: " + file);
            if (!patterns.Any(p => p.IsMatch(file.Replace('\\', '/')))) continue;
            string? hash = null;
            if (row.TryGetProperty("proof", out var proof) && proof.ValueKind == JsonValueKind.Object && proof.TryGetProperty("Sha256", out var sha)) hash = sha.GetString();
            result.Add(new(file, row.GetProperty("bytes").GetInt64(), hash,
                row.TryGetProperty("tablesRead", out var t) && t.GetInt32() > 0,
                row.TryGetProperty("failure", out var f) && f.ValueKind != JsonValueKind.Null ? f.ToString() : null));
        }
        return (rows, result.OrderBy(c => c.File, StringComparer.Ordinal).ToArray());
    }
    public static PackageEvidence Inspect(string root, Candidate c, Rules rules) {
        string? hash = null, version = null;
        try {
            string full = SafePath(root, c.File);
            var info = new FileInfo(full);
            if (info.Length != c.Bytes || info.Length > 512L * 1024 * 1024) throw new InvalidDataException("Source length changed or exceeds 512 MiB limit.");
            byte[] bytes = File.ReadAllBytes(full); hash = PackageTable.Hash(bytes);
            if (c.Hash == null || !StringComparer.OrdinalIgnoreCase.Equals(hash, c.Hash)) throw new InvalidDataException("Missing inventory full hash or changed source hash.");
            var v = PackageVersion.Read(bytes); version = v.ToString();
            if (v.BigEndian || v.Version != rules.Version || v.Licensee != rules.Licensee)
                throw new InvalidDataException("Package variant differs from configured verified variant.");
            var table = PackageTable.Open(c.File, bytes);
            var events = Pattern(rules.EventClassPattern); var training = Pattern(rules.TrainingNamePattern);
            var selected = table.Exports.Where(e => events.IsMatch(e.Kind)).Select(e =>
                new ObjectEvidence(e.Id,e.Kind,e.Name,table.ObjectPath(e.Id),e.Parent,e.Class,e.Offset,e.Bytes,e.Sha256,training.IsMatch(e.Name))).ToArray();
            var dependencies = table.Imports.Select(i => new DependencyEvidence(i.Id,i.Kind,i.Name,table.ObjectPath(i.Id),i.Parent,i.ClassPackage)).ToArray();
            return new(c.File,"tables-read",null,version,hash,table.ExpandedSha256,table.Imports.Length,table.Exports.Length,selected,dependencies);
        } catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException) {
            return new(c.File,"failure",ex.Message,version,hash,null,0,0,[],[]);
        }
    }
    public static Report Run(string root, string inventory, string rulesFile, bool inspect) {
        byte[] inventoryBytes = File.ReadAllBytes(inventory), rulesBytes = File.ReadAllBytes(rulesFile);
        var rules = JsonSerializer.Deserialize<Rules>(rulesBytes, Json) ?? throw new InvalidDataException("Missing rules.");
        var selection = Select(inventory,rules);
        // Verify that selection used the exact inventory snapshot named in the report.
        if (PackageTable.Hash(File.ReadAllBytes(inventory)) != PackageTable.Hash(inventoryBytes)) throw new InvalidDataException("Inventory changed during selection.");
        var packages = inspect ? selection.Selected.Select(c => Inspect(root,c,rules)).ToArray() : [];
        return new(rules.Id,rules.AppId,PackageTable.Hash(inventoryBytes),PackageTable.Hash(rulesBytes),
            PackageTable.Hash(File.ReadAllBytes(typeof(PackageTable).Assembly.Location)),selection.Rows,selection.Selected.Length,
            packages.Count(p => p.Status == "tables-read"),packages.Count(p => p.Status == "failure"),false,
            [rules.Note,"Imports are serialized references, not a resolved/transitive load graph. Export class matches are candidates, not executed events.",
             "No property offsets guessed; no Kismet links, streaming order, movement rules, assets, timing or first ten minutes confirmed.",
             "No decoding, Helengine conversion, game execution, video observation or platform build performed. Prior inventory tables are not current package verification."],selection.Selected,packages);
    }
}

public static class Program {
    public static void Summarize(Report report, int limit) {
        Console.WriteLine($"{report.Id}: rows={report.InventoryRows} candidates={report.Candidates} tables={report.TablesRead} failures={report.Failed} temporalCoverageConfirmed={report.TemporalCoverageConfirmed.ToString().ToLowerInvariant()}");
        Console.WriteLine($"Table evidence: exports={report.Packages.Sum(p=>p.Exports)} importReferences={report.Packages.Sum(p=>p.Imports)} eventClassCandidates={report.Packages.Sum(p=>p.EventCandidates.Length)} trainingNamedEventCandidates={report.Packages.Sum(p=>p.EventCandidates.Count(e=>e.TrainingNameCandidate))}");
        foreach (var p in report.Packages.OrderByDescending(p=>p.EventCandidates.Length).ThenBy(p=>p.File,StringComparer.Ordinal).Take(limit))
            Console.WriteLine($"{p.File}: {p.Status}; events={p.EventCandidates.Length}; imports={p.Imports}; {p.Error}");
        foreach (var group in report.Packages.SelectMany(p=>p.EventCandidates).GroupBy(e=>e.Kind).OrderByDescending(g=>g.Count()).ThenBy(g=>g.Key,StringComparer.Ordinal).Take(limit))
            Console.WriteLine($"Candidate class {group.Key}: {group.Count()}");
    }
    public static int Main(string[] args) {
        try {
            if (args.Length == 2 && args[0] == "self-test") return SyntheticTests.Run(args[1]);
            if (args.Length == 3 && args[0] == "summarize") {
                var saved=JsonSerializer.Deserialize<Report>(File.ReadAllBytes(args[1]),Diagnostic.Json) ?? throw new InvalidDataException("Missing report.");
                int summaryLimit=int.Parse(args[2]); if(summaryLimit<0 || summaryLimit>50) throw new ArgumentException("Summary limit must be 0..50.");
                if(saved.Candidates!=saved.Selection.Length || saved.TablesRead!=saved.Packages.Count(p=>p.Status=="tables-read") || saved.Failed!=saved.Packages.Count(p=>p.Status=="failure")) throw new InvalidDataException("Report totals disagree.");
                Summarize(saved,summaryLimit); return saved.Failed>0 ? 1 : saved.Candidates==0 ? 3 : 2;
            }
            if (args.Length != 6 || args[0] is not ("survey" or "inspect")) {
                Console.Error.WriteLine("OpeningDiagnostic survey|inspect <source-root> <inventory.jsonl> <rules.json> <new-report.json> <max-summary-lines>\nOpeningDiagnostic summarize <private-report.json> <limit>\nOpeningDiagnostic self-test <new-private-folder>"); return 1;
            }
            int limit = int.Parse(args[5]); if (limit < 0 || limit > 50) throw new ArgumentException("Summary limit must be 0..50.");
            if (File.Exists(args[4])) throw new IOException("Report already exists.");
            var report = Diagnostic.Run(args[1],args[2],args[3],args[0] == "inspect");
            using (var stream = new FileStream(args[4],FileMode.CreateNew)) JsonSerializer.Serialize(stream,report,Diagnostic.Json);
            Summarize(report,limit);
            Console.WriteLine("Private report: " + Path.GetFullPath(args[4]));
            return report.Failed > 0 ? 1 : report.Candidates == 0 ? 3 : 2;
        } catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}
