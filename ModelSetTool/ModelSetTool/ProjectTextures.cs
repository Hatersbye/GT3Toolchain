using Tex1Tool;
using static ModelSetTool.Bin;
namespace ModelSetTool;

public class TextureConfig
{
    public string Format { get; set; } = "SCE_GS_PSMT8";
    public int? ShareWith { get; set; }
    public bool? SharePrevious { get; set; }
    public string[]? Mipmaps { get; set; }
    public List<string>? Variations { get; set; }
    public List<ClipConfig>? Animations { get; set; }
    public string? WrapModeS { get; set; }
    public string? WrapModeT { get; set; }
}
public class ClipConfig
{
    public ushort Id { get; set; }
    public ushort Mode { get; set; }
    public float[] Durations { get; set; } = [];
    public string[] Keys { get; set; } = [];
}
public partial class RenderProject
{
    internal static int? BitmapOwner(TextureSet set, Texture t)
    {
        if (t.Capacity == 0) return null;
        return set.Textures.Take(t.Index).FirstOrDefault(other =>
            other.Format == t.Format && other.Levels.SequenceEqual(t.Levels))?.Index;
    }
    void ExportTextures(Model m, string dir)
    {
        Directory.CreateDirectory(Path.Combine(dir, "Textures"));
        TextureTables = new string[m.TextureBanks.Length][];
        var unique = new Dictionary<int, string>();
        for (int bank = 0; bank < m.TextureBanks.Length; bank++)
        {
            var table = m.TextureBanks[bank];
            TextureTables[bank] = new string[table.Length];
            for (int slot = 0; slot < table.Length; slot++)
            {
                int p = table[slot];
                string stem = bank == 0 ? $"{slot}" : $"lod{bank - 1}.{slot}";
                if (p == 0) { TextureTables[bank][slot] = "none"; continue; }
                if (bank != 0 && unique.TryGetValue(p, out var alias)) { TextureTables[bank][slot] = alias; continue; }
                unique.TryAdd(p, stem); TextureTables[bank][slot] = stem;
                var set = new TextureSet(m.Texture(p));
                foreach (var t in set.Textures)
                {
                    string Save(string suffix, Layer layer, int mip = 0)
                    {
                        string file = $"Textures/{stem}.{t.Index}{suffix}.png";
                        set.Render(t, layer, mip).Save(Path.Combine(dir, file)); return file;
                    }
                    var cfg = Textures[Save("", t.Layers[0])] = new() { Format = "SCE_GS_" + GS.Name(t.Format) };
                    cfg.ShareWith = BitmapOwner(set, t);
                    if ((t.Registers[4] & 3) == 0) cfg.WrapModeS = "SCE_GS_REPEAT";
                    if ((t.Registers[4] & 12) == 0) cfg.WrapModeT = "SCE_GS_REPEAT";
                    if (t.Levels.Count > 1) cfg.Mipmaps = Enumerable.Range(1, t.Levels.Count - 1).Select(i => Save(".mip" + i, t.Layers[0], i)).ToArray();
                    if (t.Capacity == 0) continue;
                    for (int i = 0; i < set.Variations.Count; i++)
                    {
                        var palette = set.Variations[i].GetValueOrDefault(t.Index) ?? t.Layers[0].Palette;
                        var layer = t.Layers.First(l => l.Animation == null && l.Palette == palette);
                        string target = Directory.CreateDirectory(Path.Combine(dir, "Variations", "Var" + i)).FullName;
                        set.Render(t, layer, 0).Save(Path.Combine(target, $"{stem}.{t.Index}.png"));
                    }
                    foreach (var channel in set.Channels)
                    {
                        var layers = t.Layers.Where(l => l.Palette == t.Layers[0].Palette && l.Animation == channel).ToList();
                        if (layers.Count == 0) continue;
                        (cfg.Animations ??= []).Add(new()
                        {
                            Id = (ushort)channel.Id,
                            Mode = (ushort)channel.Mode,
                            Durations = channel.Keys.Select(k => k.Duration).ToArray(),
                            Keys = layers.Select((layer, k) => Save($".clip{channel.Index}.key{k}", layer)).ToArray()
                        });
                    }
                }
            }
        }
    }
    void WriteTextures(ModelWriter writer, string dir)
    {
        Raster Load(string path)
        {
            if (imported.TryGetValue(path, out var loaded)) return loaded;
            Require(path == "Textures/" + Path.GetFileName(path) && path.EndsWith(".png", StringComparison.OrdinalIgnoreCase), "Invalid texture path.");
            return Raster.Load(Path.Combine(dir, path));
        }
        byte[] BuildSet(string stem)
        {
            var sources = new List<Source>();
            List<float> times = [];
            Dictionary<Frame, Raster> mipmaps = [];
            for (int i = 0; Textures.TryGetValue($"Textures/{stem}.{i}.png", out var cfg); i++)
            {
                int fmt = cfg.Format switch
                {
                    "SCE_GS_PSMT8" or "SCE_GS_PSMT8H" => GS.T8,
                    "SCE_GS_PSMT4" or "SCE_GS_PSMT4HL" or "SCE_GS_PSMT4HH" => GS.T4,
                    "SCE_GS_PSMCT32" or "SCE_GS_PSMCT24" => GS.Ct32,
                    "SCE_GS_PSMCT16" or "SCE_GS_PSMCT16S" => GS.Ct16,
                    _ => throw new InvalidDataException("Unsupported texture format " + cfg.Format)
                };
                var bitmap = Load($"Textures/{stem}.{i}.png");
                if (fmt is GS.Ct16 or GS.Ct32 && bankFolders.Any(folder =>
                {
                    var path = Path.Combine(folder, $"{stem}.{i}.png");
                    return File.Exists(path) && !SameImage(path, bitmap);
                })) fmt = GS.T8;
                var source = new Source { Base = bitmap, Format = fmt, Mips = cfg.Mipmaps?.Length ?? 0, ShareWith = cfg.ShareWith ?? (cfg.SharePrevious == true ? i - 1 : null) };
                for (int j = 0; j < source.Mips; j++) mipmaps[new(i, 0, j + 1)] = Load(cfg.Mipmaps![j]);
                if (bankFolders.Length > 0 && fmt is GS.T4 or GS.T8)
                {
                    foreach (var folder in bankFolders)
                    {
                        string image = Path.Combine(folder, $"{stem}.{i}.png");
                        source.Variations.Add(File.Exists(image) ? Raster.Load(image) : source.Base);
                    }
                }
                else foreach (string path in cfg.Variations ?? []) source.Variations.Add(Load(path));
                foreach (var clip in cfg.Animations ?? [])
                {
                    Require(clip.Keys.Length == clip.Durations.Length && clip.Keys.Length > 0, "Invalid clip key count.");
                    times.AddRange(clip.Durations);
                    source.Clips.Add(new(clip.Id, clip.Mode, clip.Keys.Select(Load).ToArray(), 1));
                }
                sources.Add(source);
            }
            if (sources.Count == 0) { var empty = new Bin(new byte[48]); empty.Word(0, 0x31786554); empty.Word(12, 48); return empty.Data; }
            var bytes = Builder.Build(sources, false, mipmaps, explicitBanks: bankFolders.Length > 0).Data;
            var bin = new Bin(bytes);
            var built = new TextureSet(bytes);
            int idx = 0;
            foreach (var channel in built.Channels) foreach (var key in channel.Keys) bin.Float(key.Offset, times[idx++]);
            foreach (var t in built.Textures)
            {
                var cfg = Textures[$"Textures/{stem}.{t.Index}.png"];
                int pos = (int)bin.U(24) + t.Index * 40 + 32;
                uint clamp = bin.U(pos);
                if (cfg.WrapModeS == "SCE_GS_REPEAT") clamp &= ~3u;
                if (cfg.WrapModeT == "SCE_GS_REPEAT") clamp &= ~12u;
                bin.Word(pos, clamp);
            }
            return bytes;
        }
        if (TextureTables.Length == 0) return;
        writer.Half(22, TextureTables[0].Length); writer.Half(24, TextureTables.Length - 1);
        int lodTable = writer.Table(52, TextureTables.Length - 1);
        Dictionary<string, int> blocks = [];
        for (int bank = 0; bank < TextureTables.Length; bank++)
        {
            var table = TextureTables[bank];
            if (table.Length == 0) continue;
            Require(table.Length == TextureTables[0].Length, "Inconsistent texture slot count.");
            int dest = writer.Table(bank == 0 ? 44 : lodTable + (bank - 1) * 4, table.Length);
            for (int i = 0; i < table.Length; i++)
            {
                string stem = table[i];
                if (stem == "none") continue;
                if (!blocks.TryGetValue(stem, out int addr)) blocks[stem] = addr = writer.Add(BuildSet(stem), 64);
                writer.Address(dest + 4 * i, addr);
            }
        }
    }
}
