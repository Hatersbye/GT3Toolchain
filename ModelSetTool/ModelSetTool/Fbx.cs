using System.Diagnostics;
using System.Text.Json;
using static ModelSetTool.Bin;
namespace ModelSetTool;

public sealed class MeshGroup
{
    public int Shape { get; set; }
    public int Material { get; set; }
    public int Texture { get; set; }
    public int Slot { get; set; }
    public bool HasColors { get; set; }
    public bool Named { get; set; }
    public string MaterialName { get; set; } = "";
    public float[]? Diffuse { get; set; }
    public string? Image { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public Tex1Tool.Raster? Bitmap { get; set; }
    // xyz, st, normal, rgba, optional endpoint xyz
    public List<float[]> Points { get; set; } = [];
    public List<int> Indices { get; set; } = [];
}

public static class Fbx
{
    public static List<MeshGroup> Groups(Model m, IEnumerable<Binding> bindings)
    {
        var groups = new Dictionary<(int, int, int, bool), MeshGroup>();
        foreach (var binding in bindings)
        {
            var (id, slot, mat, tex) = binding;
            Shape shape = m.Shapes[m.ShapeOffsets[id]];
            foreach (var p in shape.Packets)
            {
                if (p.Texture != 0) tex = p.Texture;
                if (p.Material != 0) mat = p.Material;
                Geometry g = m.Meshes[p.Data];
                if (g.Indices.Length == 0) continue;
                if (!groups.TryGetValue((id, mat, tex, g.Color != null), out var group))
                    group = groups[(id, mat, tex, g.Color != null)] = new() { Shape = id, Slot = slot, HasColors = g.Color != null, Material = mat, Texture = tex };
                int first = group.Points.Count;
                for (int i = 0; i < g.Vertices.Length; i++)
                {
                    var v = g.Vertices[i]; var uv = g.Coords.ElementAtOrDefault(i); var n = g.Normals.ElementAtOrDefault(i);
                    float Color(int j) => g.Color == null ? 1 : Math.Min(1, m.File.B(g.Color.Offset + i * 4 + j) / (j == 3 ? 128f : 255f));
                    float[] point = [v.X, v.Y, v.Z, uv.X, uv.Y, n.X, n.Y, n.Z, Color(0), Color(1), Color(2), Color(3)];
                    if (g.End.Length > 0) { var e = g.End[i]; point = [.. point, e.X, e.Y, e.Z]; }
                    group.Points.Add(point);
                }
                group.Indices.AddRange(g.Indices.Select(i => first + i));
            }
        }
        foreach (var group in groups.Values)
        {
            var points = group.Points;
            var indices = group.Indices;
            group.Points = []; group.Indices = [];
            var welded = new Dictionary<string, int>();
            bool Same(int a, int b)
            {
                float[] x = points[a], y = points[b];
                if (!x.AsSpan(0, 3).SequenceEqual(y.AsSpan(0, 3))) return false;
                return x.AsSpan(x.Length == 15 ? 12 : 0, 3).SequenceEqual(y.AsSpan(y.Length == 15 ? 12 : 0, 3));
            }
            for (int i = 0; i < indices.Count; i += 3)
            {
                int a = indices[i], b = indices[i + 1], c = indices[i + 2];
                if (Same(a, b) || Same(b, c) || Same(a, c)) continue;
                for (int j = i; j < i + 3; j++)
                {
                    var point = points[indices[j]];
                    string key = Convert.ToHexString(System.Runtime.InteropServices.MemoryMarshal.AsBytes(point.AsSpan()));
                    if (!welded.TryGetValue(key, out int next))
                    {
                        welded.Add(key, next = group.Points.Count); group.Points.Add(point);
                    }
                    group.Indices.Add(next);
                }
            }
        }
        return groups.Values.Where(g => g.Indices.Count != 0).ToList();
    }
    public static Dictionary<string, List<MeshGroup>> Run(Dictionary<string, List<MeshGroup>?> jobs, bool extract = false, bool embed = false)
    {
        if (jobs.Count == 0) return [];
        string baseDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Blender Foundation");
        string? blender = Environment.GetEnvironmentVariable("GTM1_BLENDER");
        if (string.IsNullOrEmpty(blender) && Directory.Exists(baseDir))
            blender = Directory.GetDirectories(baseDir, "Blender *").OrderDescending().Select(p => Path.Combine(p, "blender.exe")).FirstOrDefault(File.Exists);
        Require(File.Exists(blender), "Install Blender or set GTM1_BLENDER to the full path of blender.exe.");
        var dir = Directory.CreateTempSubdirectory("gtm1-fbx-");
        try
        {
            string script = Path.Combine(dir.FullName, "bridge.py"), job = Path.Combine(dir.FullName, "job.json");
            using (var stream = typeof(Fbx).Assembly.GetManifestResourceStream("ModelSetTool.bridge.py")!)
            using (var dest = File.Create(script)) stream.CopyTo(dest);
            File.WriteAllBytes(job, JsonSerializer.SerializeToUtf8Bytes(jobs));
            var info = new ProcessStartInfo(blender!) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = dir.FullName };
            foreach (string arg in new[] { "--background", "--factory-startup", "--disable-autoexec", "--python-exit-code", "1", "--python", script, "--", job }) info.ArgumentList.Add(arg);
            if (extract) info.ArgumentList.Add("--images");
            if (embed) info.ArgumentList.Add("--embed");
            using var proc = Process.Start(info)!;
            var stdout = proc.StandardOutput.ReadToEndAsync(); var stderr = proc.StandardError.ReadToEndAsync();
            proc.WaitForExit();
            if (proc.ExitCode != 0 || !File.Exists(job + ".out"))
                throw new InvalidDataException("Blender FBX conversion failed. " + string.Join("\n", (stdout.Result + "\n" + stderr.Result).Split('\n').TakeLast(22)));
            var result = JsonSerializer.Deserialize<Dictionary<string, List<MeshGroup>>>(File.ReadAllBytes(job + ".out"))!;
            if (extract)
            {
                var cache = new Dictionary<string, Tex1Tool.Raster>(StringComparer.OrdinalIgnoreCase);
                foreach (var group in result.Values.SelectMany(g => g))
                {
                    if (group.Image is not string image) continue;
                    Require(Path.GetFileName(image) == image, "Invalid FBX image reference.");
                    if (!cache.TryGetValue(image, out var bitmap)) bitmap = cache[image] = Tex1Tool.Raster.Load(Path.Combine(dir.FullName, image));
                    group.Bitmap = bitmap;
                }
            }
            return result;
        }
        finally { dir.Delete(true); }
    }
    public static List<MeshGroup> Read(string path)
    {
        string file = Path.GetFullPath(path);
        return Run(new() { [file] = null })[file];
    }
    public static Model New(string path)
    {
        string file = Path.GetFullPath(path);
        return RenderProject.ImportFbx(file, Run(new() { [file] = null }, true)[file]);
    }
    public static Model Replace(Model m, List<MeshGroup> groups)
    {
        using var buffer = new MemoryStream();
        buffer.Write(m.File.Data);
        Bin header = new((byte[])m.File.Data.Clone());
        foreach (var shape in groups.GroupBy(g => g.Shape))
        {
            Require((uint)shape.Key < m.ShapeOffsets.Length, $"Shape{shape.Key} is absent. Use New from FBX for a new shape table.");
            var original = m.Shapes.GetValueOrDefault(m.ShapeOffsets[shape.Key]);
            var bytes = Encode(m.File.H(20), original, shape.ToArray(), null, m);
            int at = checked(((int)buffer.Length + 63) & ~63);
            buffer.Position = at; buffer.Write(bytes);
            header.Pointer(header.Ptr(36) + 4 * shape.Key, at);
        }
        buffer.Position = 0; buffer.Write(header.Data);
        var loaded = new Model(buffer.ToArray());
        var animated = groups.Where(g => g.Points.Any(p => p.Length == 15)).Select(g => g.Shape).ToHashSet();
        return MorphProgram.Expand(loaded, animated);
    }

    // Preserve face order for blending. Extend the current strip only across matching
    // corner attributes and winding. Split between triangles at the VU limit.
    static IEnumerable<(List<int> Indices, List<int> Lengths)> Batches(List<int> input, int limit)
    {
        List<int> vertices = [], lengths = [];
        Require(input.Count % 3 == 0, "Expected triangulated mesh.");
        for (int i = 0; i < input.Count; i += 3)
        {
            int next = -1;
            if (vertices.Count > 0 && vertices.Count < limit)
            {
                int a = vertices[^2], b = vertices[^1];
                if ((lengths[^1] & 1) != 0) (a, b) = (b, a);
                for (int j = 0; j < 3; j++)
                    if (input[i + j] == a && input[i + (j + 1) % 3] == b) { next = input[i + (j + 2) % 3]; break; }
            }
            if (next >= 0) { vertices.Add(next); lengths[^1]++; continue; }
            if (vertices.Count + 3 > limit) { yield return (vertices, lengths); vertices = []; lengths = []; }
            vertices.AddRange(input.GetRange(i, 3)); lengths.Add(3);
        }
        if (vertices.Count > 0) yield return (vertices, lengths);
    }
    internal static byte[] Encode(int matCount, Shape? original, MeshGroup[] groups, ShapeConfig? config, Model? m = null)
    {
        bool animated = groups.Any(g => g.Points.Any(p => p.Length == 15));
        byte mode = (byte)((config?.Mode ?? original?.Mode ?? 5) & 31);
        if (animated) mode |= (byte)(((config?.Mode ?? original?.Mode) >> 5) == 2 ? 64 : 32);
        byte flags = config?.ScaleFlags ?? original?.ScaleFlags ?? 0;
        var packets = new List<(int selector, byte[] data)>();
        int total = 0;
        foreach (var group in groups)
        {
            Require((uint)group.Material < 128 && (uint)group.Texture < 512, "FBX selectors outside GS range.");
            Require(group.Material <= matCount || group.Material == 127, "FBX references missing material.");
            int selector = group.Texture | (group.Material << 9);
            var templates = original?.Packets.Where(p => p.Texture == group.Texture && p.Material == group.Material).ToArray() ?? [];
            int batch = 0;
            foreach (var (indices, lengths) in Batches(group.Indices, animated ? 32 : 64))
            {
                var points = indices.Select(i => group.Points[i]).ToArray();
                int n = points.Length;
                Require(points.All(p => p.Length is 12 or 15 && p.All(float.IsFinite)), "Invalid triangle data.");
                total += n;
                Packet? template = templates.ElementAtOrDefault(batch++) ?? templates.LastOrDefault() ?? original?.Packets.FirstOrDefault();
                var source = template == null ? null : m!.Meshes[template.Data];
                var tag = source?.Tag ?? new GifTag(4, 16, n, true, true, 4, true, group.Texture != 0, false, points.Any(p => p[11] < .999f), false, false, false, false, 0, 3, "1204000000000000");
                var settings = config?.Settings(group, batch - 1);
                if (settings != null) tag = ShapeConfig.Tag(settings, n);
                var tmp = new Bin(new byte[8192]);
                int q = 0;
                void Code(int op, int count, int dest) { tmp.Word(q, ((uint)op << 24) | ((uint)count << 16) | 0xC000u | (uint)dest); q += 4; }
                Code(tag.Bytes == 12 ? 0x68 : 0x6c, 1, 192);
                (tag with { Offset = 4, Nloop = n, Primitive = 4 }).Write(tmp); q += tag.Bytes;
                void Floats(int op, int address, int start, int components)
                {
                    Code(op, n, address);
                    foreach (var point in points) for (int j = 0; j < components; j++)
                        {
                            tmp.Float(q, point[(start == 12 && point.Length == 12 ? 0 : start) + j]); q += 4;
                        }
                }
                Floats(0x68, 0, 0, 3);
                if (animated) Floats(0x68, 32, 12, 3);
                Code(0x62, lengths.Count + 1, 64); tmp.Byte(q++, lengths.Count);
                foreach (int length in lengths) tmp.Byte(q++, 3 * (length - 2));
                q = (q + 3) & ~3;
                bool normals = !group.HasColors;
                if (normals) Floats(0x68, 128, 5, 3);
                else
                {
                    Code(0x6e, n, 128);
                    foreach (var point in points) for (int j = 0; j < 4; j++)
                            tmp.Byte(q++, (int)Math.Round(Math.Clamp(point[8 + j], 0, 1) * (j == 3 ? 128 : 255)));
                }
                if (source?.Normal?.Address == 64 || (mode & 31) is 2 or 3) Floats(0x78, 64, 5, 3);
                else if (source?.UV != null || group.Texture != 0 || original == null) Floats(0x74, 64, 3, 2);
                packets.Add((selector, tmp.Data[..((q + 15) & ~15)]));
            }
        }
        int offset = (16 + 8 * packets.Count + 15) & ~15;
        var result = new Bin(new byte[offset + packets.Sum(p => p.data.Length)]);
        result.Byte(8, mode); result.Byte(9, flags); result.Half(10, packets.Count);
        result.Half(12, total); result.Half(14, groups.Sum(g => g.Indices.Count / 3));
        int entry = 16;
        foreach (var p in packets)
        {
            result.Word(entry, (uint)offset); result.Half(entry + 4, p.data.Length / 16); result.Half(entry + 6, p.selector);
            p.data.CopyTo(result.Data, offset); offset += p.data.Length; entry += 8;
        }
        return result.Data;
    }
}
