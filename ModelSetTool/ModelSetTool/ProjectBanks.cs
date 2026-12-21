using System.Text.Json;
using System.Text.RegularExpressions;
using Tex1Tool;
using static ModelSetTool.Bin;
namespace ModelSetTool;

public partial class RenderProject
{
    // Keep non-script settings out of the render language, even when an FBX
    // editor removes custom properties. The tool owns this companion file.
    sealed class Settings
    {
        public Dictionary<string, TextureConfig> Textures { get; set; } = [];
        public string[][] Tables { get; set; } = [];
        public Dictionary<string, AnimationConfig> Tracks { get; set; } = [];
        public Dictionary<string, ShapeConfig> Shapes { get; set; } = [];
    }
    static readonly JsonSerializerOptions Pretty = new() { WriteIndented = true };
    string[] bankFolders = [];
    readonly Dictionary<string, Raster> imported = [];
    static Surface White() => new() { Ambient = [.2f, .2f, .2f, 1], Diffuse = [1, 1, 1, 1], Specular = [0, 0, 0, 1], Emission = [0, 0, 0, 1] };
    static void SaveMaterials(string dir, Surface[] surfaces) => File.WriteAllText(Path.Combine(dir, "materials.txt"), JsonSerializer.Serialize(surfaces, Pretty));
    static Surface[] ReadMaterials(string dir, Surface[] fallback)
    {
        string file = Path.Combine(dir, "materials.txt");
        if (!File.Exists(file)) return fallback;
        return JsonSerializer.Deserialize<Surface[]>(File.ReadAllText(file)) ?? throw new InvalidDataException("Invalid material bank " + file);
    }
    void SaveSettings(string dir)
    {
        var settings = new Settings { Textures = Textures, Tables = TextureTables, Tracks = Animations };
        foreach (var level in Models.Values.SelectMany(m => m.LODs.Values))
            foreach (var (key, shape) in level.MeshParameters) settings.Shapes.TryAdd(key, shape);
        File.WriteAllText(Path.Combine(dir, "model_set.settings"), JsonSerializer.Serialize(settings, Pretty));
        var common = Materials.FirstOrDefault() ?? [];
        SaveMaterials(dir, common);
        int count = Math.Max(Materials.Length - 1, VariationFolders(dir).Length);
        for (int i = 0; i < count; i++)
        {
            var dest = Directory.CreateDirectory(Path.Combine(dir, "Variations", "Var" + i)).FullName;
            foreach (string src in Directory.EnumerateFiles(Path.Combine(dir, "Textures"), "*.png"))
            {
                string name = Path.GetFileName(src);
                if (!Regex.IsMatch(name, @"^(lod\d+\.)?\d+\.\d+\.png$")) continue;
                string file = Path.Combine(dest, name);
                if (!File.Exists(file)) File.Copy(src, file);
            }
            SaveMaterials(dest, Materials.ElementAtOrDefault(i + 1) is { Length: > 0 } values ? values : common);
        }
    }
    static string[] VariationFolders(string dir)
    {
        string root = Path.Combine(dir, "Variations");
        if (!Directory.Exists(root)) return [];
        var sorted = Directory.EnumerateDirectories(root).Where(d => Regex.IsMatch(Path.GetFileName(d), @"^Var\d+$", RegexOptions.IgnoreCase))
            .ToDictionary(d => int.Parse(Path.GetFileName(d)[3..]));
        if (sorted.Count == 0) return [];
        int max = sorted.Keys.Max();
        Require(max < 4096, "Too many variations.");
        return Enumerable.Range(0, max + 1).Select(i => sorted.GetValueOrDefault(i, Path.Combine(root, "Var" + i))).ToArray();
    }
    void LoadBanks(string dir, Surface[] fallback)
    {
        var common = ReadMaterials(dir, fallback);
        bankFolders = VariationFolders(dir);
        Materials = [common, .. bankFolders.Select(p => ReadMaterials(p, common))];
    }
    void LoadSettings(string dir)
    {
        string path = Path.Combine(dir, "model_set.settings");
        if (File.Exists(path))
        {
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(path)) ?? throw new InvalidDataException("Invalid tool settings.");
            Textures = s.Textures; TextureTables = s.Tables; Animations = s.Tracks;
            foreach (var lod in Models.Values.SelectMany(m => m.LODs.Values))
                foreach (var (name, shape) in lod.MeshParameters)
                {
                    if (!s.Shapes.TryGetValue(name, out var saved)) continue;
                    shape.ScaleFlags = saved.ScaleFlags; shape.GifTags = saved.GifTags;
                }
        }
        if (File.Exists(Path.Combine(dir, "materials.txt")) || Directory.Exists(Path.Combine(dir, "Variations"))) LoadBanks(dir, Materials.FirstOrDefault() ?? []);
    }

    public static Model ImportFbx(string file, List<MeshGroup> groups)
    {
        Require(groups.Count > 0, "No triangles in FBX.");
        string dir = Path.GetDirectoryName(file)!;
        var project = new RenderProject();
        var surfaces = new List<Surface>();
        var names = new Dictionary<string, int>();
        var assigned = new Dictionary<(int Slot, Raster Image), int>();
        var textures = new Dictionary<(int Slot, int Index), Raster>();
        int nextMaterial = groups.Where(g => g.Named && g.Material < 127).Select(g => g.Material).DefaultIfEmpty().Max() + 1;
        foreach (var group in groups)
        {
            Require(group.Slot is >= 0 and < 512, "Invalid FBX texture set.");
            if (!group.Named)
            {
                if (!names.TryGetValue(group.MaterialName, out var id)) names[group.MaterialName] = id = nextMaterial++;
                group.Material = id;
            }
            Require((uint)group.Material < 128 && nextMaterial <= 127, "Too many FBX materials.");
            if (group.Material is > 0 and < 127)
            {
                while (surfaces.Count < group.Material) surfaces.Add(White());
                if (group.Diffuse is { Length: 4 } diffuse) surfaces[group.Material - 1].Diffuse = diffuse;
            }
            if (group.Bitmap == null) continue;
            Require(group.Texture is >= 0 and <= 511, "Invalid FBX image selector.");
            var image = group.Bitmap;
            var identity = (group.Slot, image);
            int index = group.Texture - 1;
            if (index is < 0 or >= 510 || (textures.TryGetValue((group.Slot, index), out var used) && (used.Width != image.Width || !used.Pixels.SequenceEqual(image.Pixels))))
            {
                if (!assigned.TryGetValue(identity, out index))
                {
                    index = 0; while (textures.ContainsKey((group.Slot, index))) index++;
                }
            }
            Require(index < 510, "Too many textures in one slot.");
            assigned[identity] = index; group.Texture = index + 1;
            textures[(group.Slot, index)] = image;
        }
        project.LoadBanks(dir, surfaces.ToArray());
        if (project.Materials[0].Length < surfaces.Count)
        {
            for (int i = 0; i < project.Materials.Length; i++) project.Materials[i] = [.. project.Materials[i], .. surfaces.Skip(project.Materials[i].Length)];
        }
        int slots = groups.Max(g => g.Slot) + 1;
        project.TextureTables = [Enumerable.Range(0, slots).Select(i => i.ToString()).ToArray()];
        var settingsFile = Path.Combine(dir, "model_set.settings");
        var saved = File.Exists(settingsFile) ? JsonSerializer.Deserialize<Settings>(File.ReadAllText(settingsFile)) : null;
        for (int slot = 0; slot < slots; slot++)
        {
            int last = groups.Where(g => g.Slot == slot && g.Texture is > 0 and < 511).Select(g => g.Texture - 1).DefaultIfEmpty(-1).Max();
            string root = Path.Combine(dir, "Textures");
            if (Directory.Exists(root))
            {
                while (File.Exists(Path.Combine(root, $"{slot}.{last + 1}.png"))) last++;
            }
            for (int j = 0; j <= last; j++)
            {
                string name = $"Textures/{slot}.{j}.png";
                if (textures.TryGetValue((slot, j), out var image)) project.imported[name] = image;
                else if (!File.Exists(Path.Combine(dir, name)))
                {
                    Require(!groups.Any(g => g.Slot == slot && g.Texture == j + 1), $"Missing {name}. Link the FBX material's base color or restore the PNG.");
                    project.imported[name] = new(1, 1, [0xffffffff]);
                }
                var config = saved?.Textures.GetValueOrDefault(name) ?? new TextureConfig { Format = "SCE_GS_PSMCT32" };
                project.Textures.Add(name, config);
            }
        }
        var part = project.Models["model0"] = new();
        var section = part.LODs["model0.lod0"] = new();
        int previous = -1;
        foreach (var g in groups.GroupBy(x => x.Shape).OrderBy(x => x.Key))
        {
            int slot = g.First().Slot;
            Require(g.All(x => x.Slot == slot), "One shape cannot bind multiple texture sets.");
            if (slot != previous) { section.RenderCommands.Add($"pgluSetTexTable16({slot});"); previous = slot; }
            string key = "shape" + g.Key;
            section.MeshParameters[key] = saved?.Shapes.GetValueOrDefault(key) ?? new() { Mode = (byte)(g.Any(x => x.HasColors) ? 5 : 1), ScaleFlags = 1 };
            section.RenderCommands.Add($"pgluCallShape(\"{key}\");");
        }
        return project.Assemble(dir, new() { [Path.Combine(dir, "model0.lod0.fbx")] = groups });
    }
    static bool SameImage(string path, Raster original)
    {
        var other = Raster.Load(path);
        return other.Width == original.Width && other.Height == original.Height && other.Pixels.SequenceEqual(original.Pixels);
    }
}

static class Bounds
{
    public static (float[] Sphere, float[] Corners) For(IEnumerable<MeshGroup> groups)
    {
        var low = new Vector3(float.PositiveInfinity); var high = new Vector3(float.NegativeInfinity);
        var points = groups.SelectMany(g => g.Points).ToList();
        void Include(Vector3 point) { low = Vector3.Min(point, low); high = Vector3.Max(point, high); }
        foreach (var p in points)
        {
            Include(new(p[0], p[1], p[2]));
            if (p.Length == 15) Include(new(p[12], p[13], p[14]));
        }
        if (points.Count == 0) low = high = Vector3.Zero;
        var center = (low + high) / 2;
        float radius = 0;
        foreach (var p in points)
        {
            radius = Math.Max(radius, Vector3.Distance(center, new(p[0], p[1], p[2])));
            if (p.Length == 15) radius = Math.Max(radius, Vector3.Distance(center, new(p[12], p[13], p[14])));
        }
        List<float> corners = [];
        for (int i = 0; i < 8; i++) corners.AddRange([(i & 1) == 0 ? low.X : high.X, (i & 2) == 0 ? low.Y : high.Y, (i & 4) == 0 ? low.Z : high.Z]);
        return ([center.X, center.Y, center.Z, radius], corners.ToArray());
    }
}
