using System.Security.Cryptography;
using System.Text.Json;

namespace Tex1Tool;

public static class Project
{
    public const string Manifest = "tex1.json";
    static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    static string HashFile(string path)
    {
        using var file = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(file));
    }
    static IEnumerable<Frame> Frames(TextureSet set)
    {
        foreach (var t in set.Textures)
            for (int j = 0; j < t.Layers.Count; j++)
                for (int m = 0; m < t.Levels.Count; m++) yield return new(t.Index, j, m);
    }

    // In transfer order, including colors the current texture never samples.
    static IEnumerable<(string Name, int Data, int Count)> Strips(TextureSet set)
    {
        foreach (var c in set.Channels.Where(c => c.Colors is > 0 and <= 1024))
            for (int k = 0; k < c.Keys.Count; k++)
                yield return ($"palettes/channel_{c.Index:D3}_key_{k:D3}.png", c.Keys[k].Data, c.Colors);
    }

    public static void Dump(TextureSet set, string folder, IProgress<string>? progress = null)
    {
        Directory.CreateDirectory(folder);
        if (Directory.EnumerateFileSystemEntries(folder).Any()) throw new IOException("Choose an empty dump folder.");
        File.WriteAllBytes(Path.Combine(folder, "original.bin"), set.Data);
        var pngs = new Dictionary<string, string>();
        foreach (var f in Frames(set))
        {
            string name = f.Name(set), path = Path.Combine(folder, name);
            progress?.Report($"Exporting {name}");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var t = set.Textures[f.Texture];
            set.Render(t, t.Layers[f.Layer], f.Mip).Save(path);
            pngs[name] = HashFile(path);
        }
        foreach (var (name, data, count) in Strips(set))
        {
            string path = Path.Combine(folder, name);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var colors = Enumerable.Range(0, count).Select(i => GS.Decode(set.RawColor(data + i * 4, GS.Ct32), GS.Ct32)).ToArray();
            new Raster(count, 1, colors).Save(path);
            pngs[name] = HashFile(path);
        }
        var manifest = new
        {
            Version = 1,
            OriginalSha256 = Hash(set.Data),
            set.Size,
            set.VramBlocks,
            Textures = set.Textures.Select(t => new
            {
                t.Index,
                Format = GS.Name(t.Format),
                Registers = t.Registers.Select(r => r.ToString("X16")),
                t.Levels,
                Views = t.Layers.Select(l => new { l.Label, l.File, l.Palette, Channel = l.Animation?.Index, l.KeyIndex })
            }),
            set.Transfers,
            set.Variations,
            Channels = set.Channels.Select(c => new
            {
                c.Index,
                c.Id,
                c.Mode,
                c.Colors,
                c.Destination,
                Durations = c.Keys.Select(k => k.Duration),
                KeyOffsets = c.Keys.Select(k => k.Data)
            }),
            PngSha256 = pngs
        };
        File.WriteAllText(Path.Combine(folder, Manifest), JsonSerializer.Serialize(manifest, new JsonSerializerOptions { WriteIndented = true }));
    }

    public static Result Build(string manifest, Options settings, IProgress<string>? progress = null)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        using var json = JsonDocument.Parse(File.ReadAllBytes(manifest));
        var root = json.RootElement;
        var bytes = File.ReadAllBytes(Path.Combine(dir, "original.bin"));
        if (root.GetProperty("Version").GetInt32() != 1 || Hash(bytes) != root.GetProperty("OriginalSha256").GetString())
            throw new InvalidDataException("Wrong project version or original.bin checksum mismatch.");
        var set = new TextureSet(bytes);
        var hashes = root.GetProperty("PngSha256");
        var changes = new Dictionary<Frame, Raster>();
        foreach (var f in Frames(set))
        {
            string name = f.Name(set), path = Path.Combine(dir, name);
            if (HashFile(path) == hashes.GetProperty(name).GetString()) continue;
            progress?.Report($"Importing {name}");
            changes[f] = Raster.Load(path);
        }
        progress?.Report("Rebuilding palettes and transfers…");
        var result = new Rebuild(set, changes, settings).Run();
        int strips = 0;
        foreach (var (name, data, count) in Strips(set))
        {
            string path = Path.Combine(dir, name);
            if (HashFile(path) == hashes.GetProperty(name).GetString()) continue;
            if (changes.Count != 0) throw new InvalidDataException("Edit raw palette strips separately from rendered texture PNGs. Re-dump between operations to keep the index order consistent.");
            var image = Raster.Load(path);
            if (image.Width != count || image.Height != 1) throw new InvalidDataException($"{name} must be {count} × 1.");
            for (int i = 0; i < count; i++)
            {
                int p = data + i * 4;
                uint raw = set.RawColor(p, GS.Ct32);
                if (GS.Decode(raw, GS.Ct32) == image.Pixels[i]) continue;
                uint target = GS.Encode(image.Pixels[i], GS.Ct32);
                uint existing = BinaryPrimitives.ReadUInt32LittleEndian(result.Data.AsSpan(p));
                if (existing != raw && existing != target) throw new InvalidDataException("Aliased key palettes have conflicting edits.");
                BinaryPrimitives.WriteUInt32LittleEndian(result.Data.AsSpan(p), target);
            }
            strips++;
        }
        var channels = root.GetProperty("Channels");
        if (channels.GetArrayLength() != set.Channels.Count) throw new InvalidDataException("Channel count changed.");
        foreach (var c in set.Channels)
        {
            var record = channels[c.Index];
            ushort id = record.GetProperty("Id").GetUInt16(), mode = record.GetProperty("Mode").GetUInt16();
            var times = record.GetProperty("Durations");
            if (record.GetProperty("Index").GetInt32() != c.Index || times.GetArrayLength() != c.Keys.Count || (mode > 2 && mode != c.Mode))
                throw new InvalidDataException($"Invalid structure or mode on channel {c.Index}.");
            BinaryPrimitives.WriteUInt16LittleEndian(result.Data.AsSpan(c.Offset), id);
            BinaryPrimitives.WriteUInt16LittleEndian(result.Data.AsSpan(c.Offset + 2), mode);
            for (int i = 0; i < c.Keys.Count; i++)
            {
                float duration = times[i].GetSingle();
                if (!float.IsFinite(duration) || (duration == 0 && c.Keys[i].Duration != 0))
                    throw new InvalidDataException("Key durations must be finite and nonzero.");
                BinaryPrimitives.WriteSingleLittleEndian(result.Data.AsSpan(c.Keys[i].Offset), duration);
            }
        }
        result.Notes.Insert(0, set.Data.AsSpan().SequenceEqual(result.Data) ? "Byte-identical to original.bin." : $"{changes.Count + strips} PNG inputs processed.");
        return result;
    }

    public static void Save(string path, byte[] data)
    {
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try { File.WriteAllBytes(temp, data); File.Move(temp, path, true); }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
