using System.Security.Cryptography;
using YamlDotNet.Serialization;
using static ModelSetTool.Bin;
namespace ModelSetTool;

public class LegacyProgramFile
{
    public Dictionary<string, ProgramSection> Models { get; set; } = [];
    public Dictionary<string, string> Textures { get; set; } = [];
    static string Hash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));
    static string Label(Command c, int i) => c.Op switch { 6 => $"Arm{i}", 7 => $"LOD{i}", 10 => "Culled", _ => "Jump" };
    public static Model Build(string path)
    {
        string folder = Path.GetDirectoryName(Path.GetFullPath(path))!;
        var config = new DeserializerBuilder().WithDuplicateKeyChecking().Build().Deserialize<LegacyProgramFile>(File.ReadAllText(path));
        Model m = Projects.Build(Path.Combine(folder, "gtm1.json"));
        Require(config.Models.Count == m.Parts.Length, "One YAML section per model is required.");
        var doc = Manifest.From(m);
        var lookup = doc.Commands.Select((c, i) => (c.Offset, i)).ToDictionary(t => t.Offset, t => t.i);
        var jobs = new Dictionary<string, List<MeshGroup>?>();
        var allowed = new Dictionary<string, HashSet<int>>();
        var changes = new Dictionary<int, string>();
        for (int i = 0; i < m.Parts.Length; i++)
        {
            var section = config.Models[$"model{i}"];
            Require(section.Fbx == $"model{i}.fbx", "Keep the model FBX filenames.");
            string file = Path.Combine(folder, section.Fbx);
            if (Hash(file) != section.FbxSha256) jobs.Add(file, null);
            var pc = new HashSet<int>();
            var bindings = Flow.Walk(m, i, pc);
            allowed[file] = bindings.Select(b => b.Shape).ToHashSet();
            Require(section.MeshParameters.Count == bindings.Count && bindings.All(b => section.MeshParameters.TryGetValue($"Shape{b.Shape}", out int slot) && slot == b.Slot), "MeshParameters lists the original bindings. Change Texture slot commands to rebind.");
            Require(pc.SetEquals(section.RenderCommands.Keys), "Preserve command addresses in each model section.");
            doc.Parts[i] = doc.Parts[i] with { Entry = section.Entry };
            foreach (var (address, node) in section.RenderCommands)
            {
                var old = m.Commands[address];
                var cmd = old.Name == node.Command ? old : old.Alternatives().FirstOrDefault(x => x.Name == node.Command) ?? throw new InvalidDataException($"Incompatible command at {address}.");
                var arms = node.Branches ?? [];
                Require(arms.Count == old.Targets.Length && (old.Op == 6 ? node.Fallthrough == old.Next && node.CallbackID != null && node.Args == null : node.CallbackID == null && node.Fallthrough == null), "Invalid branch layout.");
                var updated = cmd with { Args = node.CallbackID is int id ? [id] : node.Args ?? [], Floats = node.Values ?? [], Targets = Enumerable.Range(0, arms.Count).Select(k => arms[Label(old, k)]).ToArray() };
                string json = Manifest.Format(updated);
                Require(!changes.TryGetValue(address, out string? prev) || json == prev, "Conflicting shared command edits.");
                changes[address] = json; doc.Commands[lookup[address]] = updated;
            }
        }
        var result = doc.Apply(m);
        var pngs = new Dictionary<int, Dictionary<Tex1Tool.Frame, Tex1Tool.Raster>>();
        foreach (var (name, hash) in config.Textures)
        {
            string[] key = name.Split('.');
            Require(key.Length == 3 && key[2] == "png" && name == $"{int.Parse(key[0])}.{int.Parse(key[1])}.png", "Invalid texture filename.");
            int p = m.TextureBanks[0][int.Parse(key[0])], idx = int.Parse(key[1]);
            string png = Path.Combine(folder, "Textures", name);
            if (hash == Hash(png)) continue;
            Require(idx >= 0 && idx < m.File.H(p + 20), "Missing texture.");
            if (!pngs.TryGetValue(p, out var edits)) edits = pngs[p] = [];
            edits.Add(new(idx, 0, 0), Tex1Tool.Raster.Load(png));
        }
        foreach (var (p, edits) in pngs)
        {
            var bytes = new Tex1Tool.Rebuild(new(m.Texture(p)), edits, new(GenerateMips: true)).Run().Data;
            bytes.CopyTo(result.Data, p);
        }
        var model = new Model(result.Data);
        List<MeshGroup> replace = [];
        foreach (var (file, groups) in Fbx.Run(jobs))
        {
            Require(groups.Select(x => x.Shape).ToHashSet().SetEquals(allowed[file].Where(id => m.Shapes[m.ShapeOffsets[id]].Packets.Any(p => m.Meshes[p.Data].Indices.Length > 0))), "Keep the original ShapeN IDs in edited FBX files. Use New from FBX for a new shape table.");
            Require(!replace.Select(g => g.Shape).Intersect(groups.Select(g => g.Shape)).Any(), "Edit shared shapes in only one FBX per build.");
            replace.AddRange(groups);
        }
        return replace.Count == 0 ? model : Fbx.Replace(model, replace);
    }
}
public class ProgramSection
{
    public string Fbx { get; set; } = "";
    public string FbxSha256 { get; set; } = "";
    public int Entry { get; set; }
    public Dictionary<string, int> MeshParameters { get; set; } = [];
    public Dictionary<int, Instruction> RenderCommands { get; set; } = [];
}
public class Instruction
{
    public string Command { get; set; } = "";
    public int? CallbackID { get; set; }
    public long[]? Args { get; set; }
    public float[]? Values { get; set; }
    public Dictionary<string, int>? Branches { get; set; }
    public int? Fallthrough { get; set; }
}
