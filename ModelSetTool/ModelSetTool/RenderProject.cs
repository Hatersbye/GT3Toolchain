using YamlDotNet.Serialization;
using System.Globalization;
using static ModelSetTool.Bin;
namespace ModelSetTool;

public partial class RenderProject
{
    public Dictionary<string, ModelConfig> Models { get; set; } = [];
    public Dictionary<string, TextureConfig> Textures { get; set; } = [];
    public string[][] TextureTables { get; set; } = [];
    public Surface[][] Materials { get; set; } = [];
    public Dictionary<string, AnimationConfig> Animations { get; set; } = [];
    public static void Export(Model m, string folder)
    {
        folder = Path.GetFullPath(folder);
        Directory.CreateDirectory(folder);
        Require(!Directory.EnumerateFileSystemEntries(folder).Any(), "Choose an empty folder.");
        var project = new RenderProject();
        Dictionary<string, List<MeshGroup>?> jobs = [];
        for (int i = 0; i < m.Parts.Length; i++)
        {
            var part = m.Parts[i];
            var model = project.Models[$"model{i}"] = new() { Bounds = part.Sphere };
            var pcs = new HashSet<int>(); Flow.Walk(m, i, pcs);
            var levels = pcs.Select(pc => m.Commands[pc]).Where(c => c.Op == 7).OrderBy(c => c.Offset).ToArray();
            int count = Math.Max(1, levels.Select(c => c.Targets.Length).DefaultIfEmpty().Max());
            if (levels.Length > 0) model.LodSphere = levels[0].Floats;
            for (int lod = 0; lod < count; lod++)
            {
                string key = $"model{i}.lod{lod}";
                var section = model.LODs[key] = new() { RenderCommands = RenderScript.Dump(m, part.Entry, lod) };
                var bindings = Flow.Walk(m, i, null, lod);
                var groups = Fbx.Groups(m, bindings);
                foreach (var b in bindings)
                {
                    var shape = m.Shapes[m.ShapeOffsets[b.Shape]];
                    var config = section.MeshParameters[$"shape{b.Shape}"] = new() { Mode = shape.Mode, ScaleFlags = shape.ScaleFlags };
                    int tex = b.Texture, mat = b.Material;
                    foreach (var p in shape.Packets)
                    {
                        if (p.Texture != 0) tex = p.Texture; if (p.Material != 0) mat = p.Material;
                        var mesh = m.Meshes[p.Data];
                        string selector = $"{mat}_{tex}";
                        if (mesh.Tag == null) continue;
                        if (!config.GifTags.TryGetValue(selector, out var tags)) tags = config.GifTags[selector] = [];
                        tags.Add(ShapeConfig.Flags(mesh.Tag, mesh.Normal?.Address == 128));
                    }
                    foreach (var tags in config.GifTags.Values) if (tags.Distinct().Count() == 1) tags.RemoveRange(1, tags.Count - 1);
                }
                jobs.Add(Path.Combine(folder, key + ".fbx"), groups);
            }
        }
        project.Materials = m.MaterialBanks.Select(bank => bank.Select(p => Surface.From(m.Materials[p])).ToArray()).ToArray();
        for (int i = 0; i < m.Tracks.Length; i++)
        {
            var t = m.Tracks[i];
            project.Animations["track" + i] = new() { Type = t.Type, Speed = t.Speed, Start = t.Start, Min = t.Min, Max = t.Max };
        }
        project.ExportTextures(m, folder);
        Fbx.Run(jobs);
        project.SaveSettings(folder);
        var yaml = new SerializerBuilder().DisableAliases().ConfigureDefaultValuesHandling(DefaultValuesHandling.OmitNull).Build();
        var script = new
        {
            Models = project.Models.ToDictionary(model => model.Key, model => new
            {
                LODs = model.Value.LODs.ToDictionary(level => level.Key, level => new
                {
                    MeshParameters = level.Value.MeshParameters.ToDictionary(shape => shape.Key, shape => new { shape.Value.Mode }),
                    level.Value.RenderCommands
                })
            })
        };
        File.WriteAllText(Path.Combine(folder, "model_set.yaml"), yaml.Serialize(script));
    }

    public static Model Build(string path)
    {
        var cfg = new DeserializerBuilder().WithDuplicateKeyChecking().Build().Deserialize<RenderProject>(File.ReadAllText(path));
        string dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        cfg.LoadSettings(dir);
        var jobs = new Dictionary<string, List<MeshGroup>?>();
        for (int i = 0; i < cfg.Models.Count; i++)
        {
            var model = cfg.Models[$"model{i}"];
            for (int j = 0; j < model.LODs.Count; j++)
            {
                string name = $"model{i}.lod{j}";
                Require(model.LODs.ContainsKey(name), "Missing LOD " + name);
                jobs.Add(Path.Combine(dir, name + ".fbx"), null);
            }
        }
        var meshes = Fbx.Run(jobs);
        return cfg.Assemble(dir, meshes);
    }
    Model Assemble(string dir, Dictionary<string, List<MeshGroup>> meshes)
    {
        var cfg = this;
        var shapes = new Dictionary<int, (List<MeshGroup> Groups, ShapeConfig Config)>();
        var code = new CodeWriter();
        var starts = new List<int>();
        foreach (var (name, section) in cfg.Models.OrderBy(x => int.Parse(x.Key[5..], CultureInfo.InvariantCulture)))
        {
            var geometryBounds = Bounds.For(section.LODs.Keys.SelectMany(key => meshes[Path.Combine(dir, key + ".fbx")]));
            section.Bounds = section.LodSphere = geometryBounds.Sphere;
            starts.Add(code.Position);
            int n = section.LODs.Count;
            int fields = 0;
            if (n > 1)
            {
                code.Byte(7);
                var sphere = section.LodSphere ?? section.Bounds ?? [0, 0, 0, 1];
                Require(sphere.Length == 4, "Expected a four-component LOD sphere.");
                foreach (float f in sphere) code.Word(BitConverter.SingleToUInt32Bits(f));
                code.Byte(n); fields = code.Reserve(n * 2);
            }
            for (int i = 0; i < n; i++)
            {
                if (n > 1) code.Patch(fields + 2 * i);
                string key = $"{name}.lod{i}";
                var lod = section.LODs[key];
                foreach (var group in meshes[Path.Combine(dir, key + ".fbx")].GroupBy(g => g.Shape))
                {
                    var meta = lod.MeshParameters.GetValueOrDefault("shape" + group.Key) ?? new();
                    var order = meta.GifTags.Keys.Select((key, index) => (key, index)).ToDictionary(x => x.key, x => x.index);
                    var geometry = group.OrderBy(g => order.GetValueOrDefault($"{g.Material}_{g.Texture}", int.MaxValue)).ToList();
                    if (shapes.TryGetValue(group.Key, out var prev))
                    {
                        Require(Manifest.Format(prev.Groups) == Manifest.Format(geometry) && Manifest.Format(prev.Config) == Manifest.Format(meta),
                            $"Shape{group.Key} differs between FBXs. Give independent variants unique shape IDs and update their draw calls.");
                    }
                    else shapes[group.Key] = (geometry, meta);
                }
                RenderScript.Compile(code, lod.RenderCommands, corners: geometryBounds.Corners); code.Byte(0);
            }
            if (n == 0) code.Byte(0);
        }
        var writer = new ModelWriter();
        int count = shapes.Keys.DefaultIfEmpty(-1).Max() + 1;
        Require(count >= 0 && count <= 65535, "Invalid shape IDs.");
        int partTable = writer.Table(32, starts.Count), shapeTable = writer.Table(36, count);
        int bounds = writer.Table(48, starts.Count * 4);
        writer.Half(16, starts.Count); writer.Half(18, count);
        int start = writer.Add(code.Bytes.ToArray());
        for (int i = 0; i < starts.Count; i++)
        {
            writer.Address(partTable + i * 4, start + starts[i]);
            var sphere = cfg.Models[$"model{i}"].Bounds ?? [0, 0, 0, 1];
            writer.Vector(bounds + i * 16, sphere);
        }
        int matCount = cfg.Materials.FirstOrDefault()?.Length ?? 0;
        writer.Half(20, matCount);
        int alt = writer.Table(56, Math.Max(0, cfg.Materials.Length - 1));
        writer.Half(26, Math.Max(0, cfg.Materials.Length - 1));
        for (int i = 0; i < cfg.Materials.Length; i++)
        {
            var bank = cfg.Materials[i]; if (bank.Length == 0) continue;
            Require(bank.Length == matCount, "Material bank sizes disagree.");
            int pos = writer.Table(i == 0 ? 40 : alt + 4 * (i - 1), bank.Length * 20);
            for (int j = 0; j < bank.Length; j++) bank[j].Write(writer, pos + j * 80);
        }
        foreach (var (id, item) in shapes)
        {
            var data = Fbx.Encode(matCount, null, item.Groups.ToArray(), item.Config);
            writer.Address(shapeTable + 4 * id, writer.Add(data, 64));
        }
        cfg.WriteTextures(writer, dir);
        if (cfg.Animations.Count > 0)
        {
            int table = writer.Table(60, 1 + cfg.Animations.Count);
            writer.Address(table, cfg.Animations.Count); int index = 0;
            foreach (var (id, a) in cfg.Animations)
            {
                var targets = code.Targets.GetValueOrDefault(id) ?? [];
                Require(targets.All(t => t >= 1 && t + (a.Type == 6 ? 7 : a.Type == 5 ? 2 : 4) <= code.Position), "Invalid animation binding.");
                var tr = new Track(0, a.Type, a.Speed, a.Min, a.Max, a.Start, a.Start, targets.Select(t => start + t).ToArray());
                var b = new Bin(new byte[tr.Head + 4 * targets.Count]);
                b.Half(2, targets.Count);
                // Track pointers here are relative to the GTM1, not the track's speed field.
                tr.Write(b, relativeTargets: true);
                writer.Address(table + 4 + 4 * index++, writer.Add(b.Data));
            }
        }
        Require(code.Targets.Keys.All(cfg.Animations.ContainsKey), "Unknown animation binding.");
        var result = new Model(writer.Finish());
        foreach (var cmd in result.Commands.Values)
        {
            if (cmd.Op is 4 or 5 or 53)
            {
                int length = cmd.Op == 53 ? (int)cmd.Args[1] : 1;
                Require(length > 0 && Enumerable.Range((int)cmd.Args[0], length).All(shapes.ContainsKey), $"Missing FBX geometry for shape{cmd.Args[0]}.");
            }
            if (cmd.Op is 2 or 3) Require(cmd.Args[0] < result.Parts.Length, "Missing model reference.");
            if (cmd.Op is 43 or 44) Require(cmd.Args[0] < result.TextureBanks[0].Length, "Missing Tex1 slot.");
        }
        return MorphProgram.Expand(result, shapes.Where(x => x.Value.Groups.Any(g => g.Points.Any(p => p.Length == 15))).Select(x => x.Key).ToHashSet());
    }
}
public class ModelConfig
{
    public Dictionary<string, LodConfig> LODs { get; set; } = [];
    public float[]? Bounds { get; set; }
    public float[]? LodSphere { get; set; }
}
public class LodConfig
{
    public Dictionary<string, ShapeConfig> MeshParameters { get; set; } = [];
    public List<string> RenderCommands { get; set; } = [];
}
public class ShapeConfig
{
    public byte Mode { get; set; } = 5;
    public byte ScaleFlags { get; set; }
    public Dictionary<string, List<string>> GifTags { get; set; } = [];
    public static string Flags(GifTag t, bool normals)
    {
        var names = new[] { "Pre", "Eop", "IIP", "TME", "FGE", "ABE", "AA1", "FST", "CTXT", "FIX" };
        return string.Join(" ", names.Where(n => (bool)typeof(GifTag).GetProperty(n)!.GetValue(t)!)) +
            $" {t.Format} {t.Nreg} {t.Registers}" + (normals ? " Normals" : "");
    }
    public string[]? Settings(MeshGroup group, int batch)
    {
        var list = GifTags.GetValueOrDefault($"{group.Material}_{group.Texture}");
        return list == null || list.Count == 0 ? null : list[Math.Min(batch, list.Count - 1)].Split(' ', StringSplitOptions.RemoveEmptyEntries);
    }
    public static GifTag Tag(string[] fields, int n)
    {
        bool Has(string s) => fields.Contains(s);
        int p = Array.FindIndex(fields, x => int.TryParse(x, out _));
        Require(p >= 0 && p + 2 < fields.Length, "Expected GIF flags, format, register count and register list.");
        string regs = fields[p + 2];
        Require(regs.Length is 8 or 16, "Invalid GIF registers.");
        return new(4, 8 + regs.Length / 2, n, Has("Eop"), Has("Pre"), 4, Has("IIP"), Has("TME"), Has("FGE"), Has("ABE"), Has("AA1"), Has("FST"), Has("CTXT"), Has("FIX"), int.Parse(fields[p]), int.Parse(fields[p + 1]), regs);
    }
}
public class AnimationConfig
{
    public ushort Type { get; set; }
    public float Speed { get; set; }
    public float Start { get; set; }
    public ushort Min { get; set; }
    public ushort Max { get; set; }
}
public class Surface
{
    public float[] Ambient { get; set; } = [];
    public float[] Diffuse { get; set; } = [];
    public float[] Specular { get; set; } = [];
    public float[] Emission { get; set; } = [];
    public float Shininess { get; set; }
    public byte Flags { get; set; }
    public static Surface From(Material m) => new() { Ambient = m.Ambient, Diffuse = m.Diffuse, Specular = m.Specular, Emission = m.Emission, Shininess = m.Shininess, Flags = m.Flags };
    public void Write(ModelWriter w, int p)
    {
        w.Vector(p, Ambient); w.Vector(p + 16, Diffuse); w.Vector(p + 32, Specular); w.Vector(p + 48, Emission);
        w.Address(p + 64, BitConverter.SingleToInt32Bits(Shininess)); w.Address(p + 68, Flags);
        int bits = Math.Clamp((int)(Shininess * 16), 0, 2047), rev = 0;
        for (int i = 0; i < 4; i++) rev = (rev << 1) | ((bits >> i) & 1);
        w.Address(p + 76, (bits >> 4) | (rev << 6) | (BitOperations.Log2((uint)bits) << 16));
    }
}
public sealed class ModelWriter
{
    readonly MemoryStream data = new();
    public ModelWriter() { data.SetLength(64); Address(0, 0x314D5447); }
    public void Address(int p, int val) { data.Position = p; data.Write(BitConverter.GetBytes(val)); }
    public void Half(int p, int val) { data.Position = p; data.Write(BitConverter.GetBytes(checked((ushort)val))); }
    public void Vector(int p, float[] values)
    {
        Require(values.Length == 4, "Expected four components.");
        for (int i = 0; i < 4; i++) Address(p + 4 * i, BitConverter.SingleToInt32Bits(values[i]));
    }
    public int Add(byte[] bytes, int alignment = 16)
    {
        int p = checked(((int)data.Length + alignment - 1) & -alignment); data.Position = p; data.Write(bytes); return p;
    }
    public int Table(int field, int words)
    {
        if (words == 0) return 0;
        int p = Add(new byte[checked(words * 4)]); Address(field, p); return p;
    }
    public byte[] Finish() { data.SetLength((data.Length + 63) & ~63L); return data.ToArray(); }
}
