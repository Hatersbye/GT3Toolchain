using System.Globalization;
using System.Text;
using static ModelSetTool.Bin;
namespace ModelSetTool;

public record GifTag(int Offset, int Bytes, int Nloop, bool Eop, bool Pre, int Primitive, bool IIP, bool TME, bool FGE, bool ABE, bool AA1, bool FST, bool CTXT, bool FIX, int Format, int Nreg, string Registers)
{
    public static GifTag Read(Bin b, int p, int bytes)
    {
        ulong word = BinaryPrimitives.ReadUInt64LittleEndian(b.Slice(p, 8));
        int Field(int bit, int mask) => (int)(word >> bit) & mask;
        bool Test(int bit) => Field(bit, 1) != 0;
        return new(p, bytes, Field(0, 32767), Test(15), Test(46), Field(47, 7), Test(50), Test(51), Test(52), Test(53), Test(54), Test(55), Test(56), Test(57), Field(58, 3), Field(60, 15) == 0 ? 16 : Field(60, 15), Convert.ToHexString(b.Slice(p + 8, bytes - 8)));
    }
    public void Write(Bin b)
    {
        // V3-32 supplies only twelve bytes. Preserve reserved bits and the following VIF code.
        var dst = b.Slice(Offset, 8);
        ulong word = BinaryPrimitives.ReadUInt64LittleEndian(dst) & 0x00003FFFFFFF0000UL;
        Require((uint)Nloop < 32768 && (uint)Primitive < 8 && (uint)Format < 4 && Nreg is >= 1 and <= 16, "Invalid GIF tag field.");
        word |= (uint)Nloop | (Eop ? 1UL << 15 : 0) | (Pre ? 1UL << 46 : 0) | (ulong)Primitive << 47 | (ulong)Format << 58 | (ulong)(Nreg & 15) << 60;
        bool[] flags = [IIP, TME, FGE, ABE, AA1, FST, CTXT, FIX];
        for (int i = 0; i < flags.Length; i++) if (flags[i]) word |= 1UL << (50 + i);
        BinaryPrimitives.WriteUInt64LittleEndian(dst, word);
        byte[] regs = Convert.FromHexString(Registers);
        Require(regs.Length == Bytes - 8, "Keep the GIF register list width.");
        regs.CopyTo(b.Slice(Offset + 8, regs.Length));
    }
}
public record StreamData(int Offset, int Address, int Count, int Components, int Bits, bool Unsigned)
{
    public int ByteCount => Bits == 5 ? Count * 2 : Count * Components * Bits / 8;
    int At(int i, int j) => Offset + (i * Components + j) * (Bits / 8);
    public float Get(Bin b, int i, int j)
    {
        int p = At(i, j);
        return Bits switch { 32 => b.F(p), 16 => Unsigned ? (float)b.H(p) : (short)b.H(p), 8 => Unsigned ? (float)b.B(p) : (sbyte)b.B(p), _ => 0 };
    }
    public void Set(Bin b, int i, int j, float value)
    {
        Require(float.IsFinite(value), "Non-finite OBJ coordinate.");
        int p = At(i, j);
        if (Bits == 32) b.Float(p, value);
        else
        {
            Require(value == MathF.Round(value), "Packed integer streams require integral OBJ values.");
            if (Bits == 16) b.Half(p, Unsigned ? checked((ushort)value) : unchecked((ushort)checked((short)value)));
            else b.Byte(p, Unsigned ? checked((byte)value) : unchecked((byte)checked((sbyte)value)));
        }
    }
}
public sealed class Geometry(int data, int size)
{
    public int Data => data;
    public int Size => size;
    public GifTag? Tag { get; private set; }
    public List<StreamData> Streams { get; } = [];
    public StreamData? Position, Normal, UV, Color;
    public int[] Indices = [];
    public Vector3[] Vertices = [], Normals = [], End = [];
    public Vector2[] Coords = [];
    public string? Note;
    public static Geometry Read(Bin b, int start, int size, int format = 0)
    {
        var g = new Geometry(start, size);
        int end = start + size;
        int cl = 4, wl = 4;
        for (int p = start; p + 4 <= end;)
        {
            uint code = b.U(p); p += 4;
            int op = (int)(code >> 24) & 127, n = (int)(code >> 16) & 255, imm = (ushort)code;
            if (n == 0) n = 256;
            if (op == 1) { cl = imm & 255; wl = imm >> 8; if (wl == 0) wl = 256; }
            int length = op switch { 32 => 4, 48 or 49 => 16, 74 => 8 * n, 80 or 81 => (imm == 0 ? 65536 : imm) * 16, _ => 0 };
            if (op >= 96)
            {
                int count = wl <= cl ? n : n / wl * cl + Math.Min(n % wl, cl);
                var stream = new StreamData(p, imm & 1023, count, 1 + ((op >> 2) & 3), (op & 3) == 3 ? 5 : 32 >> (op & 3), (imm & 16384) != 0);
                length = stream.ByteCount;
                if (length > end - p) { g.Note = "Truncated UNPACK · raw only"; return g; }
                g.Streams.Add(stream);
                if (stream.Address == 192 && stream.Bits == 32 && count == 1 && stream.Components >= 3)
                    g.Tag ??= GifTag.Read(b, p, length);
            }
            if (length > end - p) { g.Note = "Incomplete VIF payload · raw only"; return g; }
            p += (length + 3) & ~3;
        }
        g.Position = g.Streams.FirstOrDefault(x => x.Address == 0 && x.Components >= 3 && x.Bits != 5 && x.Count > 0);
        if (g.Position is not { } xyz) { g.Note = "No supported XYZ stream · raw only"; return g; }
        int total = xyz.Count;
        bool paired = format is 1 or 2;
        if (paired && g.Tag?.Nloop * 2 == total) total /= 2;
        g.UV = g.Streams.FirstOrDefault(x => x.Address == 64 && x.Count == total && x.Components == 2 && x.Bits != 5);
        g.Normal = g.Streams.FirstOrDefault(x => x.Address is 128 or 64 && x.Count == total && x.Components == 3 && x.Bits != 5);
        g.Color = g.Streams.FirstOrDefault(x => x.Address == 128 && x.Count == total && x.Components == 4 && x.Bits == 8);
        Vector3[] Vectors(StreamData v) => Enumerable.Range(0, total).Select(i => new Vector3(v.Get(b, i, 0), v.Get(b, i, 1), v.Get(b, i, 2))).ToArray();
        g.Vertices = Vectors(xyz);
        if (paired)
        {
            var other = g.Streams.FirstOrDefault(x => x != xyz && (x.Address == 32 || x.Address == total || x.Address == 0) && x.Components == 3 && x.Count == total && x.Bits != 5);
            if (xyz.Count == total * 2) g.End = Vectors(xyz with { Offset = xyz.Offset + xyz.ByteCount / 2 });
            else if (other != null) g.End = Vectors(other);
            else g.Note = "Paired endpoint stream not recognized";
        }
        if (g.Normal != null) g.Normals = Vectors(g.Normal);
        if (g.UV is { } uv) g.Coords = Enumerable.Range(0, total).Select(i => new Vector2(uv.Get(b, i, 0), uv.Get(b, i, 1))).ToArray();
        List<int> indices = [];
        void Strip(int first, int count)
        {
            for (int j = 0; j < count - 2; j++)
            {
                int a = first + j;
                indices.Add(a + (j & 1)); indices.Add(a + 1 - (j & 1)); indices.Add(a + 2);
            }
        }
        var lengths = g.Streams.FirstOrDefault(x => x.Address == 64 && x.Components == 1 && x.Bits == 8 && x.Count > 0);
        if (lengths != null && b.B(lengths.Offset) > 0)
        {
            int n = b.B(lengths.Offset), baseIndex = 0;
            for (int i = 1; i <= n && i < lengths.Count; i++)
            {
                int count = b.B(lengths.Offset + i) / 3 + 2;
                if (baseIndex + count > total) break;
                Strip(baseIndex, count); baseIndex += count;
            }
            if (baseIndex != total) g.Note = "Strip lengths disagree with vertex count";
        }
        else switch (g.Tag?.Primitive)
            {
                case 3: indices.AddRange(Enumerable.Range(0, total - total % 3)); break;
                case 5: for (int i = 2; i < total; i++) indices.AddRange([0, i - 1, i]); break;
                case 4: case null: Strip(0, total); break;
                default: g.Note = "Non-triangle primitive"; break;
            }
        g.Indices = indices.ToArray();
        return g;
    }
    public string Obj()
    {
        StringBuilder o = new("# GTM1 packet · preserve vertex order, stream counts and face indices\n");
        foreach (var v in Vertices) o.AppendLine(FormattableString.Invariant($"v {v.X:R} {v.Y:R} {v.Z:R}"));
        foreach (var v in Coords) o.AppendLine(FormattableString.Invariant($"vt {v.X:R} {1.0 - v.Y:R}"));
        foreach (var v in Normals) o.AppendLine(FormattableString.Invariant($"vn {v.X:R} {v.Y:R} {v.Z:R}"));
        string Key(int index) => index + (Coords.Length != 0 ? $"/{index}" : Normals.Length != 0 ? "/" : "") + (Normals.Length != 0 ? $"/{index}" : "");
        for (int i = 0; i < Indices.Length; i += 3) o.AppendLine($"f {Key(1 + Indices[i])} {Key(1 + Indices[i + 1])} {Key(1 + Indices[i + 2])}");
        return o.ToString();
    }
    public void Import(Bin b, string file)
    {
        int v = 0, t = 0, n = 0, f = 0;
        foreach (string line in File.ReadLines(file))
        {
            string[] words = line.Split('#')[0].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) continue;
            void Copy(StreamData? stream, int i, int count)
            {
                if (stream == null || i >= stream.Count || words.Length != count + 1) throw new InvalidDataException($"Unexpected OBJ stream in {file}.");
                for (int j = 0; j < count; j++)
                {
                    double x = double.Parse(words[j + 1], CultureInfo.InvariantCulture);
                    stream.Set(b, i, j, (float)(count == 2 && j == 1 ? 1 - x : x));
                }
            }
            switch (words[0])
            {
                case "v": Copy(Position, v++, 3); break;
                case "vt": Copy(UV, t++, 2); break;
                case "vn": Copy(Normal, n++, 3); break;
                case "f":
                    Require(words.Length == 4, "Keep triangular OBJ faces.");
                    foreach (string w in words.Skip(1))
                    {
                        string[] refs = w.Split('/');
                        Require(f < Indices.Length && int.Parse(refs[0]) == Indices[f] + 1 && refs.Skip(1).All(r => r == "" || int.Parse(r) == Indices[f] + 1), "Keep the original triangle indices and attribute order.");
                        f++;
                    }
                    break;
            }
        }
        Require(v == Vertices.Length && t == Coords.Length && n == Normals.Length && f == Indices.Length, "OBJ vertex or face count changed.");
    }
}
