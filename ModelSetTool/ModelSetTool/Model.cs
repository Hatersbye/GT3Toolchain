using System.Text.Json.Serialization;
namespace ModelSetTool;

public sealed class Bin(byte[] bytes)
{
    public byte[] Data => bytes;
    public Span<byte> Slice(int p, int size)
    {
        if (p < 0 || size < 0 || p > bytes.Length - size) throw new InvalidDataException($"Out of bounds at 0x{p:X} ({size} bytes).");
        return bytes.AsSpan(p, size);
    }
    public byte B(int p) => Slice(p, 1)[0];
    public ushort H(int p) => BinaryPrimitives.ReadUInt16LittleEndian(Slice(p, 2));
    public uint U(int p) => BinaryPrimitives.ReadUInt32LittleEndian(Slice(p, 4));
    public float F(int p) => BitConverter.UInt32BitsToSingle(U(p));
    public float[] Floats(int p, int n) => Enumerable.Range(0, n).Select(i => F(p + i * 4)).ToArray();
    public void Byte(int p, int x) => Slice(p, 1)[0] = checked((byte)x);
    public void Half(int p, int x) => BinaryPrimitives.WriteUInt16LittleEndian(Slice(p, 2), checked((ushort)x));
    public void Word(int p, uint x) => BinaryPrimitives.WriteUInt32LittleEndian(Slice(p, 4), x);
    public void Float(int p, float x) => Word(p, BitConverter.SingleToUInt32Bits(x));
    public void Vector(int p, float[] values, int n)
    {
        Require(values.Length == n, $"Expected {n} components at 0x{p:X}.");
        for (int i = 0; i < n; i++) Float(p + i * 4, values[i]);
    }
    public int Ptr(int p, int origin = 0)
    {
        uint raw = U(p);
        if (raw == 0) return 0;
        int pos = unchecked((int)(raw - U(origin == 0 ? 4 : origin)) + origin);
        Require(pos >= 64 && pos < bytes.Length, $"Invalid pointer at 0x{p:X}.");
        return pos;
    }
    public void Pointer(int p, int offset) => Word(p, offset == 0 ? 0 : unchecked(U(4) + (uint)offset));
    public int[] Table(int p, int n)
    {
        if (p == 0) return [];
        Slice(p, 4 * n);
        return Enumerable.Range(0, n).Select(i => Ptr(p + i * 4)).ToArray();
    }
    public static void Require(bool ok, string why)
    {
        if (!ok) throw new InvalidDataException(why);
    }
}
public record Part(int Entry, float[]? Sphere);
public record Material(int Offset, float[] Ambient, float[] Diffuse, float[] Specular, float[] Emission, float Shininess, byte Flags)
{
    public static Material Read(Bin b, int p)
    {
        b.Slice(p, 80);
        return new(p, b.Floats(p, 4), b.Floats(p + 16, 4), b.Floats(p + 32, 4), b.Floats(p + 48, 4), b.F(p + 64), b.B(p + 68));
    }
    public void Write(Bin b)
    {
        b.Vector(Offset, Ambient, 4); b.Vector(Offset + 16, Diffuse, 4); b.Vector(Offset + 32, Specular, 4);
        b.Vector(Offset + 48, Emission, 4); b.Float(Offset + 64, Shininess); b.Byte(Offset + 68, Flags);
    }
}
public record Shape(int Offset, byte Mode, byte ScaleFlags, int Vertices, int Primitives, Packet[] Packets);
public record Packet(int Data, int Qwc, int Texture, int Material);
public record Track(int Offset, ushort Type, float Speed, ushort Min, ushort Max, float Start, float Current, int[] Targets)
{
    [JsonIgnore] public int Head => Type is 5 or 6 ? 20 : 16;
    public static Track Read(Bin b, int p)
    {
        ushort type = b.H(p);
        int a = type is 5 or 6 ? 4 : 0;
        Bin.Require(type is >= 1 and <= 7, $"Unknown animation track {type} at 0x{p:X}.");
        var targets = b.Table(p + 16 + a, b.H(p + 2));
        foreach (int t in targets) b.Slice(t, type == 6 ? 7 : type == 5 ? 2 : 4);
        return new(p, type, b.F(p + 4), a == 4 ? b.H(p + 8) : (ushort)0, a == 4 ? b.H(p + 10) : (ushort)0, b.F(p + 8 + a), b.F(p + 12 + a), targets);
    }
    public void Write(Bin b, bool relativeTargets = false)
    {
        Bin.Require(Type is >= 1 and <= 7 && (Head == 20 ? Max > Min : Max == 0 && Min == 0), "Invalid track type or frame range.");
        b.Half(Offset, Type); b.Float(Offset + 4, Speed);
        if (Head == 20) { b.Half(Offset + 8, Min); b.Half(Offset + 10, Max); }
        b.Float(Offset + Head - 8, Start); b.Float(Offset + Head - 4, Current);
        for (int i = 0; i < Targets.Length; i++)
        {
            if (relativeTargets) b.Word(Offset + Head + 4 * i, checked((uint)Targets[i]));
            else b.Pointer(Offset + Head + 4 * i, Targets[i]);
        }
    }
    public void Sample(Bin b, double time)
    {
        double value = Start + Speed * time;
        int range = Max - Min;
        static double Mod(double v, double period) => v - Math.Floor(v / period) * period;
        foreach (int t in Targets)
        {
            if (t == 0) continue;
            if (Type == 5 && range > 0) b.Half(t, Min + (int)Mod(Math.Floor(value + .5) - Min, range));
            else if (Type == 6 && range > 0)
            {
                double frames = Mod(value, 1) * range;
                b.Float(t, (float)Mod(frames, 1)); b.Half(t + 5, Min + (int)frames);
            }
            else if (Type == 7) b.Float(t, (float)Mod(value, 1));
            else if (Type <= 4) b.Float(t, (float)Mod(value, 360));
        }
    }
}

public sealed class Model
{
    public Bin File { get; }
    public Part[] Parts { get; }
    public int[] ShapeOffsets { get; }
    public Dictionary<int, Shape> Shapes { get; } = [];
    public Dictionary<int, Geometry> Meshes { get; } = [];
    public Dictionary<int, Command> Commands { get; } = [];
    public Dictionary<int, Material> Materials { get; } = [];
    public int[][] MaterialBanks { get; }
    public int[] TextureTables { get; }
    public int[][] TextureBanks { get; }
    public Track[] Tracks { get; }
    public List<string> Warnings { get; } = [];
    public IEnumerable<int> Textures => TextureBanks.SelectMany(x => x).Where(x => x != 0).Distinct();
    public byte[] Texture(int p)
    {
        Bin.Require(File.Slice(p, 4).SequenceEqual("Tex1"u8) && File.U(p + 12) >= 48, $"Expected Tex1 at 0x{p:X}.");
        return File.Slice(p, checked((int)File.U(p + 12))).ToArray();
    }
    public Model(byte[] data)
    {
        Bin b = File = new(data);
        Bin.Require(data.Length >= 64 && b.Slice(0, 4).SequenceEqual("GTM1"u8), "Open an unpacked GTM1 model set.");
        int bounds = b.Ptr(48);
        Parts = b.Table(b.Ptr(32), b.H(16)).Select((p, i) => new Part(p, bounds == 0 ? null : b.Floats(bounds + 16 * i, 4))).ToArray();
        ShapeOffsets = b.Table(b.Ptr(36), b.H(18));
        foreach (int p in ShapeOffsets.Distinct().Where(p => p != 0))
        {
            var entries = new Packet[b.H(p + 10)];
            b.Slice(p + 16, 8 * entries.Length);
            for (int i = 0; i < entries.Length; i++)
            {
                int e = p + 16 + i * 8, d = b.Ptr(e, p), q = b.H(e + 4), s = b.H(e + 6);
                Bin.Require(d != 0 || q == 0, $"Missing packet data at 0x{e:X}.");
                b.Slice(d, q * 16);
                entries[i] = new(d, q, s & 511, s >> 9);
                if (Meshes.TryGetValue(d, out var old)) Bin.Require(old.Size == q * 16, "Shared VIF packet with conflicting sizes.");
                else
                {
                    var mesh = Meshes[d] = Geometry.Read(b, d, q * 16, b.B(p + 8) >> 5);
                    if (mesh.Note != null) Warnings.Add($"VIF 0x{d:X} · {mesh.Note}");
                }
            }
            Shapes[p] = new(p, b.B(p + 8), b.B(p + 9), b.H(p + 12), b.H(p + 14), entries);
        }
        int[] banks = [b.Ptr(40), .. b.Table(b.Ptr(56), b.H(26))];
        MaterialBanks = banks.Select(p => p == 0 ? Array.Empty<int>() : Enumerable.Range(0, b.H(20)).Select(i => p + i * 80).ToArray()).ToArray();
        foreach (int p in MaterialBanks.SelectMany(x => x).Distinct()) Materials[p] = Material.Read(b, p);
        TextureTables = [b.Ptr(44), .. b.Table(b.Ptr(52), b.H(24))];
        TextureBanks = TextureTables.Select(p => b.Table(p, b.H(22))).ToArray();
        int anim = b.Ptr(60);
        Tracks = anim == 0 ? [] : b.Table(anim + 4, checked((int)b.U(anim))).Where(p => p != 0).Distinct().Select(p => Track.Read(b, p)).ToArray();
        var pending = new Stack<int>(Parts.Select(x => x.Entry).Where(x => x != 0));
        while (pending.TryPop(out int pc))
        {
            if (Commands.ContainsKey(pc)) continue;
            Bin.Require(pc >= 64 && Commands.Count < 1000000, "Invalid command graph.");
            var c = Commands[pc] = Command.Read(b, pc);
            foreach (var dest in c.Targets) pending.Push(dest);
            if (c.FallsThrough) pending.Push(c.Next);
        }
    }
}
