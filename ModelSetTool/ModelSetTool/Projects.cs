using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using static ModelSetTool.Bin;
namespace ModelSetTool;

// Keep each aliased resource once. Pointers and array sizes stay under the original file's control.
public record Manifest(int Version, string Sha256, Part[] Parts, Command[] Commands, int[] ShapeOffsets, Shape[] Shapes,
    GifTag[] Tags, int[][] MaterialBanks, Material[] Materials, int[][] TextureBanks, Track[] Tracks)
{
    public static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    public static string Format(object value) => JsonSerializer.Serialize(value, Json);
    public static Manifest From(Model m) => new(1, Convert.ToHexString(SHA256.HashData(m.File.Data)), m.Parts.ToArray(),
        m.Commands.Values.OrderBy(c => c.Offset).ToArray(), m.ShapeOffsets, m.Shapes.Values.ToArray(),
        m.Meshes.Values.Select(g => g.Tag).OfType<GifTag>().ToArray(), m.MaterialBanks, m.Materials.Values.ToArray(), m.TextureBanks.ToArray(), m.Tracks.ToArray());

    static IEnumerable<(T, T)> Changes<T>(T[] before, T[] after)
    {
        Require(before.Length == after.Length, $"Keep the original number of {typeof(T).Name} records.");
        for (int i = 0; i < before.Length; i++)
            if (!ReferenceEquals(before[i], after[i]) && Format(before[i]!) != Format(after[i]!)) yield return (before[i], after[i]);
    }
    public Bin Apply(Model m)
    {
        var original = From(m);
        Require(Version == 1 && Sha256 == original.Sha256, "Project checksum or version mismatch.");
        Require(ShapeOffsets.SequenceEqual(m.ShapeOffsets) && Format(MaterialBanks) == Format(m.MaterialBanks), "Shape offsets and material bank maps are read-only.");
        var b = new Bin((byte[])m.File.Data.Clone());
        foreach (var (old, c) in Changes(original.Commands, Commands))
        {
            Require(c.Targets.All(m.Commands.ContainsKey), "Branch destinations must be valid command addresses.");
            long limit = c.Op switch { 2 or 3 => Parts.Length, 4 or 5 or 53 => ShapeOffsets.Length, 43 or 44 => b.H(22), _ => -1 };
            if (limit >= 0 && !old.Args.SequenceEqual(c.Args))
                Require(c.Args[0] >= 0 && c.Args[0] + (c.Op == 53 ? c.Args[1] : 1) <= limit, "Invalid part, shape or texture reference.");
            c.Write(b, old);
        }
        Require(Parts.Length == original.Parts.Length, "Keep the original part count.");
        for (int i = 0; i < Parts.Length; i++)
        {
            var part = Parts[i];
            if (part.Entry != m.Parts[i].Entry)
            {
                Require(part.Entry == 0 || m.Commands.ContainsKey(part.Entry), "Invalid part entry.");
                b.Pointer(b.Ptr(32) + 4 * i, part.Entry);
            }
            Require((part.Sphere == null) == (original.Parts[i].Sphere == null), "Keep the original sphere layout.");
            if (part.Sphere != null && !part.Sphere.SequenceEqual(original.Parts[i].Sphere!)) b.Vector(b.Ptr(48) + 16 * i, part.Sphere, 4);
        }
        foreach (var (old, shape) in Changes(original.Shapes, Shapes))
        {
            int p = old.Offset;
            Require(p == shape.Offset && old.Vertices == shape.Vertices && old.Primitives == shape.Primitives && old.Packets.Length == shape.Packets.Length, "Keep the original shape layout.");
            b.Byte(p + 8, shape.Mode); b.Byte(p + 9, shape.ScaleFlags);
            for (int i = 0; i < shape.Packets.Length; i++)
            {
                var a = old.Packets[i]; var v = shape.Packets[i];
                Require(a.Data == v.Data && a.Qwc == v.Qwc && (uint)v.Texture < 512 && (uint)v.Material < 128, "Invalid packet address, size or selector.");
                b.Half(p + 22 + i * 8, v.Texture | (v.Material << 9));
            }
        }
        foreach (var (old, tag) in Changes(original.Tags, Tags))
        {
            Require(tag.Offset == old.Offset && tag.Bytes == old.Bytes, "Keep the original GIF tag layout.");
            tag.Write(b);
        }
        foreach (var (old, material) in Changes(original.Materials, Materials))
        {
            Require(old.Offset == material.Offset, "Keep the original material address.");
            material.Write(b);
            if (!old.Shininess.Equals(material.Shininess))
            {
                Require(material.Shininess is >= 0 and <= 128, "Shininess is in the range 0–128.");
                int bits = Math.Min(2047, (int)(material.Shininess * 16)), reverse = 0;
                for (int i = 0; i < 4; i++) reverse = (reverse << 1) | ((bits >> i) & 1);
                b.Word(material.Offset + 76, (uint)((bits >> 4) | (reverse << 6) | (BitOperations.Log2((uint)bits) << 16)));
            }
        }
        foreach (var (old, t) in Changes(original.Tracks, Tracks))
        {
            Require(t.Offset == old.Offset && t.Head == old.Head && t.Targets.Length == old.Targets.Length, "Keep the original animation track layout.");
            if (!old.Targets.SequenceEqual(t.Targets) || old.Type != t.Type)
                foreach (int a in t.Targets)
                {
                    bool Operand(int p, int n) => m.Commands.Values.Any(c => p > c.Offset && p + n <= c.Next);
                    Require(Operand(a, t.Type == 5 ? 2 : 4) && (t.Type != 6 || Operand(a + 5, 2)), "Targets must fit inside command operands.");
                }
            t.Write(b);
        }
        Require(TextureBanks.Length == m.TextureBanks.Length, "Keep the original texture LOD count.");
        var slots = new Dictionary<int, int>();
        var textures = m.Textures.ToHashSet();
        for (int i = 0; i < TextureBanks.Length; i++)
        {
            Require(TextureBanks[i].Length == m.TextureBanks[i].Length, "Keep the original texture slot count.");
            for (int j = 0; j < TextureBanks[i].Length; j++)
            {
                int val = TextureBanks[i][j], addr = m.TextureTables[i] + 4 * j;
                Require(val == 0 || textures.Contains(val), "Unknown Tex1 address.");
                Require(val != 0 || m.TextureBanks[i][j] == 0 || m.TextureTables[i] == m.TextureTables[0], "The engine dereferences every slot in an alternate texture table.");
                Require(!slots.TryGetValue(addr, out int prev) || val == prev, "Inconsistent edits to aliased texture slots.");
                slots[addr] = val;
                if (val != m.TextureBanks[i][j]) b.Pointer(addr, val);
            }
        }
        return b;
    }
}
public static class Projects
{
    public static void Dump(Model m, string folder) => RenderProject.Export(m, folder);
    public static Model Build(string manifest)
    {
        if (Path.GetExtension(manifest).Equals(".yaml", StringComparison.OrdinalIgnoreCase)) return File.Exists(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(manifest))!, "gtm1.json")) && File.ReadAllText(manifest).Contains("FbxSha256:") ? LegacyProgramFile.Build(manifest) : RenderProject.Build(manifest);
        string folder = Path.GetDirectoryName(Path.GetFullPath(manifest))!;
        var m = new Model(File.ReadAllBytes(Path.Combine(folder, "original.bin")));
        var doc = JsonSerializer.Deserialize<Manifest>(File.ReadAllBytes(manifest), Manifest.Json) ?? throw new InvalidDataException("Empty project.");
        Bin b = doc.Apply(m);
        foreach (var g in m.Meshes.Values)
        {
            string path = Path.Combine(folder, "packets", $"{g.Data:X8}");
            byte[] raw = File.ReadAllBytes(path + ".vif");
            bool edited = !m.File.Slice(g.Data, g.Size).SequenceEqual(raw);
            bool obj = g.Vertices.Length != 0 && File.ReadAllText(path + ".obj") != g.Obj();
            if (edited)
            {
                Require(raw.Length == g.Size && !obj && b.Slice(g.Data, g.Size).SequenceEqual(m.File.Slice(g.Data, g.Size)), $"Edit VIF {g.Data:X} at its original length, separately from OBJ and GIF changes.");
                raw.CopyTo(b.Slice(g.Data, g.Size));
            }
            if (obj) g.Import(b, path + ".obj");
        }
        foreach (int p in m.Textures)
        {
            string tex = Path.Combine(folder, $"tex_{p:X8}");
            byte[] original = m.Texture(p);
            byte[] output;
            if (File.Exists(tex + ".bin")) output = File.ReadAllBytes(tex + ".bin");
            else
            {
                Require(File.ReadAllBytes(Path.Combine(tex, "original.bin")).SequenceEqual(original), "Wrong embedded Tex1 project.");
                output = Tex1Tool.Project.Build(Path.Combine(tex, "tex1.json"), new()).Data;
            }
            Require(original.Length == output.Length && output.AsSpan(0, 4).SequenceEqual("Tex1"u8) && BitConverter.ToUInt32(output, 12) == output.Length, "Keep the embedded Tex1 size.");
            if (!output.SequenceEqual(original)) output.CopyTo(b.Slice(p, output.Length));
        }
        return new Model(b.Data);
    }
}
