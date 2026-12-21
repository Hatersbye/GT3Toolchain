using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using ModelSetTool;
using static ModelSetTool.Bin;
namespace CarFileTool;

public readonly record struct XYZ(float X, float Y, float Z);
public readonly record struct RGB(float R, float G, float B);
public readonly record struct XYZW(float X, float Y, float Z, float W);
public record Axle(int CaliperIndex, int DiscIndex, float DiscRadius, float DiscOffset, float CaliperAngleDegrees);
public record Camera(XYZ Position, float PitchDegrees, float YawDegrees, float RollDegrees, float Zoom, uint Flags, string? Reserved = null);
public record Lamp(XYZW Axis, XYZW Direction, XYZ Position, float SizeA, float SizeB, XYZ FlarePosition,
    RGB ColorRGB, uint Exponent, uint Flags, uint Blink, float BlinkOffsetSeconds,
    string? Reserved10 = null, uint Reserved3C = 0, uint Reserved48 = 0, string? Reserved74 = null);
public record PointD(XYZ Position, string? Reserved = null);
public record TireBank(int Normal, int Sports, int Hard, int Medium, int Soft, int SuperSoft, int Simulation, int Dirt);
public record TireSettings(uint Repeats = 2, uint Flags = 0, float SpecularPower = 8, uint SavedBase = 0, uint Reserved08 = 0, string Extension = "");
public record WheelSettings(uint Flags = 0, uint SavedBase = 0, uint Reserved08 = 0, uint Reserved14 = 0, uint Reserved18 = 0, string Extension = "");

public sealed class CarInfo
{
    public required Axle FrontAxle { get; set; }
    public required Axle RearAxle { get; set; }
    public int DefaultTire { get; set; }
    public Lamp[] DirectionalLampsA { get; set; } = [];
    public Lamp[] NonDirectionalLampsB { get; set; } = [];
    public Lamp[] SwitchedLampsC { get; set; } = [];
    public XYZW[] SparkPoints { get; set; } = [];
    public PointD[] ExhaustPointsD { get; set; } = [];
    public Camera[] CameraMounts { get; set; } = [];
    public TireBank[] TireBanks { get; set; } = [];
    public TireSettings Tire { get; set; } = new();
    public WheelSettings Wheel { get; set; } = new();
    public uint Version { get; set; } = 1;
    public uint SavedBase { get; set; }
    public uint Reserved08 { get; set; }
    public string HeaderExtension { get; set; } = new('0', 64);
    public string InfoTail { get; set; } = new('0', 128);
    public uint PackBase { get; set; }
    public string? PackReserved { get; set; }
    public string OptionalSection14 { get; set; } = "";
    public string? TirePadding { get; set; }
    public string? WheelPadding { get; set; }
    public string? InfoPadding { get; set; }

    static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };
    public string Json() => JsonSerializer.Serialize(this, Options);
    public static CarInfo Parse(string json)
    {
        var info = JsonSerializer.Deserialize<CarInfo>(json, Options) ?? throw new InvalidDataException("Missing Car Info.");
        Require(typeof(CarInfo).GetProperties().Where(p => p.PropertyType.IsArray).All(p => p.GetValue(info) is Array a && !a.Cast<object?>().Contains(null)),
            "Use arrays without null entries for Car Info tables.");
        Require(info.FrontAxle != null && info.RearAxle != null && info.Tire != null && info.Wheel != null, "Missing axle or wrapper settings.");
        return info;
    }

    internal static string? Hex(ReadOnlySpan<byte> data) => data.IndexOfAnyExcept((byte)0) < 0 ? null : Convert.ToHexString(data);
    internal static byte[] Bytes(string hex)
    {
        if (hex is null) throw new InvalidDataException("Expected hexadecimal bytes.");
        return Convert.FromHexString(hex);
    }
    internal static void Reserved(Bin b, int p, int n, string? hex)
    {
        if (hex == null) return;
        var bytes = Bytes(hex);
        Require(bytes.Length == n, $"Expected {n} reserved bytes at 0x{p:X}.");
        bytes.CopyTo(b.Slice(p, n));
    }
    public static CarInfo Read(byte[] data)
    {
        var b = new Bin(data);
        Require(data.Length >= 0x74 && b.Slice(0, 4).SequenceEqual("GTCI"u8) && b.U(12) == data.Length, "Invalid GTCI header or size.");
        int Int(int p) => unchecked((int)b.U(p));
        XYZ V(int p) => new(b.F(p), b.F(p + 4), b.F(p + 8));
        XYZW Q(int p) => new(b.F(p), b.F(p + 4), b.F(p + 8), b.F(p + 12));
        Axle Ax(int p) => new(Int(p), Int(p + 4), b.F(p + 8), b.F(p + 12), b.F(p + 16));
        Lamp Light(int p) => new(Q(p), Q(p + 32), V(p + 48), b.F(p + 64), b.F(p + 68), V(p + 76), new RGB(b.F(p + 88), b.F(p + 92), b.F(p + 96)), b.U(p + 100), b.U(p + 104), b.U(p + 108), b.F(p + 112),
            Hex(b.Slice(p + 16, 16)), b.U(p + 60), b.U(p + 72), Hex(b.Slice(p + 116, 12)));
        int Offset(int field) => checked((int)unchecked(b.U(field) - b.U(4)));
        int first = data.Length, last = 0x74;
        var ranges = new List<(int Begin, int End)>();
        T[] ReadTable<T>(int field, int stride, Func<int, T> read)
        {
            int count = field == 112 ? (b.U(112) == 0 ? 0 : 2) : Int(field);
            if (count == 0) return [];
            int p = Offset(field == 112 ? field : field + 4);
            Require(count > 0 && p >= 0x74 && (long)p + (long)stride * count <= data.Length, $"GTCI table at +0x{field:X} is out of bounds.");
            int end = p + stride * count;
            Require(!ranges.Any(r => p < r.End && end > r.Begin), "Overlapping GTCI tables.");
            ranges.Add((p, end));
            first = Math.Min(first, p); last = Math.Max(last, end);
            return Enumerable.Range(0, count).Select(i => read(p + i * stride)).ToArray();
        }
        var info = new CarInfo
        {
            FrontAxle = Ax(20),
            RearAxle = Ax(40),
            DefaultTire = Int(60),
            Version = b.U(16),
            SavedBase = b.U(4),
            Reserved08 = b.U(8),
            DirectionalLampsA = ReadTable(64, 128, Light),
            NonDirectionalLampsB = ReadTable(72, 128, Light),
            SwitchedLampsC = ReadTable(80, 128, Light),
            SparkPoints = ReadTable(88, 16, Q),
            ExhaustPointsD = ReadTable(96, 32, p => new PointD(V(p), Hex(b.Slice(p + 12, 20)))),
            CameraMounts = ReadTable(104, 64, p => new Camera(V(p), b.F(p + 12), b.F(p + 16), b.F(p + 20), b.F(p + 24), b.U(p + 28), Hex(b.Slice(p + 32, 32)))),
            TireBanks = ReadTable(112, 32, p => new TireBank(Int(p), Int(p + 4), Int(p + 8), Int(p + 12), Int(p + 16), Int(p + 20), Int(p + 24), Int(p + 28)))
        };
        if (ranges.Count == 0) last = first;
        Require(ranges.Sum(r => r.End - r.Begin) == last - first, "Unsupported gaps between GTCI tables.");
        info.HeaderExtension = Convert.ToHexString(b.Slice(0x74, first - 0x74));
        info.InfoTail = Convert.ToHexString(data.AsSpan(last));
        return info;
    }
    public byte[] Encode()
    {
        Require(TireBanks.Length is 0 or 2, "Provide two tire banks of eight IDs each, or an empty array.");
        var extension = Bytes(HeaderExtension); var tail = Bytes(InfoTail);
        int pos = checked(0x74 + extension.Length);
        Require(pos % 4 == 0, "GTCI tables must be word aligned.");
        int size = checked(pos + 128 * (DirectionalLampsA.Length + NonDirectionalLampsB.Length + SwitchedLampsC.Length)
            + 16 * SparkPoints.Length + 32 * ExhaustPointsD.Length + 64 * CameraMounts.Length + 32 * TireBanks.Length + tail.Length);
        var b = new Bin(new byte[size]);
        "GTCI"u8.CopyTo(b.Data); b.Word(4, SavedBase); b.Word(8, Reserved08); b.Word(12, (uint)size); b.Word(16, Version);
        extension.CopyTo(b.Data, 0x74);
        void Int(int p, int value) => b.Word(p, unchecked((uint)value));
        void V(int p, XYZ v) => b.Vector(p, [v.X, v.Y, v.Z], 3);
        void Q(int p, XYZW v) => b.Vector(p, [v.X, v.Y, v.Z, v.W], 4);
        void Ax(int p, Axle a) { Int(p, a.CaliperIndex); Int(p + 4, a.DiscIndex); b.Vector(p + 8, [a.DiscRadius, a.DiscOffset, a.CaliperAngleDegrees], 3); }
        void Light(int p, Lamp l)
        {
            Q(p, l.Axis); Reserved(b, p + 16, 16, l.Reserved10); Q(p + 32, l.Direction); V(p + 48, l.Position); b.Word(p + 60, l.Reserved3C);
            b.Float(p + 64, l.SizeA); b.Float(p + 68, l.SizeB); b.Word(p + 72, l.Reserved48); V(p + 76, l.FlarePosition); b.Vector(p + 88, [l.ColorRGB.R, l.ColorRGB.G, l.ColorRGB.B], 3);
            b.Word(p + 100, l.Exponent); b.Word(p + 104, l.Flags); b.Word(p + 108, l.Blink); b.Float(p + 112, l.BlinkOffsetSeconds); Reserved(b, p + 116, 12, l.Reserved74);
        }
        void Table<T>(int field, int stride, T[] rows, Action<int, T> write)
        {
            if (field == 112) b.Pointer(112, rows.Length == 0 ? 0 : pos);
            else { Int(field, rows.Length); b.Pointer(field + 4, pos); }
            foreach (var row in rows) { write(pos, row); pos += stride; }
        }
        Ax(20, FrontAxle); Ax(40, RearAxle); Int(60, DefaultTire);
        Table(64, 128, DirectionalLampsA, Light); Table(72, 128, NonDirectionalLampsB, Light); Table(80, 128, SwitchedLampsC, Light);
        Table(88, 16, SparkPoints, Q);
        Table(96, 32, ExhaustPointsD, (p, d) => { V(p, d.Position); Reserved(b, p + 12, 20, d.Reserved); });
        Table(104, 64, CameraMounts, (p, c) =>
        {
            V(p, c.Position); b.Vector(p + 12, [c.PitchDegrees, c.YawDegrees, c.RollDegrees, c.Zoom], 4); b.Word(p + 28, c.Flags); Reserved(b, p + 32, 32, c.Reserved);
        });
        Table(112, 32, TireBanks, (p, t) =>
        {
            int[] ids = [t.Normal, t.Sports, t.Hard, t.Medium, t.Soft, t.SuperSoft, t.Simulation, t.Dirt];
            for (int i = 0; i < ids.Length; i++) Int(p + 4 * i, ids[i]);
        });
        tail.CopyTo(b.Data, pos);
        return b.Data;
    }
}
