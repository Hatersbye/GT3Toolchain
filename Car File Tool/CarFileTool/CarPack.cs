using System.IO;
using System.Text;
using ModelSetTool;
using Tex1Tool;
using static ModelSetTool.Bin;
namespace CarFileTool;

public sealed class CarPack
{
    public static readonly string[] Names = ["CarInfo.json", "CarModel.gtm1", "Tire.tex1", "Wheel.gtm1"];
    public CarInfo Info { get; }
    public Model Body { get; }
    public TextureSet Tread { get; }
    public Model Wheel { get; }
    public CarPack(CarInfo info, byte[] body, byte[] tire, byte[] wheel)
    {
        Info = info;
        Body = ModelData(body, "Body");
        try { Tread = new TextureSet(tire); }
        catch (Exception ex) { throw new InvalidDataException("Tire Tex1 – " + ex.Message, ex); }
        Require(Tread.Size == tire.Length, "Tire Tex1 size does not match its header.");
        Require(Tread.Textures.Count > 0, "The tire Tex1 needs at least one texture.");
        Wheel = ModelData(wheel, "Wheel");
    }
    static Model ModelData(byte[] data, string name)
    {
        try
        {
            var model = new Model(data);
            foreach (var p in model.Textures) _ = model.Texture(p);
            return model;
        }
        catch (Exception ex) { throw new InvalidDataException(name + " GTM1 – " + ex.Message, ex); }
    }
    public static CarPack FromFiles(string info, string body, string tire, string wheel)
        => new(CarInfo.Parse(File.ReadAllText(info)), File.ReadAllBytes(body), File.ReadAllBytes(tire), File.ReadAllBytes(wheel));
    static int Aligned(int n) => checked((n + 63) & ~63);
    static int Relative(Bin b, int field, int origin) => checked((int)unchecked(b.U(field) - b.U(origin)));
    public static CarPack Read(byte[] data)
    {
        var pack = new Bin(data);
        Require(data.Length >= 64, "Truncated car header.");
        int info = Relative(pack, 4, 0), body = Relative(pack, 8, 0), tire = Relative(pack, 12, 0), wheel = Relative(pack, 16, 0);
        int extra = pack.U(20) == 0 ? data.Length : Relative(pack, 20, 0);
        Require(info == 64 && body > info && tire > body && wheel > tire && extra > wheel && extra <= data.Length,
            "Expected a complete car pack in GTCI, body, GTTR, GTTW order.");
        Require((body | tire | wheel) % 64 == 0, "Unaligned car sections.");
        byte[] Section(int from, int to, ReadOnlySpan<byte> magic, out string? padding)
        {
            Require(to - from >= 32 && pack.Slice(from, 4).SequenceEqual(magic), $"Missing {Encoding.ASCII.GetString(magic)} at 0x{from:X}.");
            int size = checked((int)pack.U(from + 12));
            Require(size >= 32 && size <= to - from, $"Invalid section length at 0x{from:X}.");
            padding = CarInfo.Hex(pack.Slice(from + size, to - from - size));
            return pack.Slice(from, size).ToArray();
        }
        var config = CarInfo.Read(Section(info, body, "GTCI"u8, out var infoPad));
        var tr = new Bin(Section(tire, wheel, "GTTR"u8, out var tirePad));
        var wh = new Bin(Section(wheel, extra, "GTTW"u8, out var wheelPad));
        int tex = Relative(tr, 28, 4), model = Relative(wh, 28, 4);
        Require(tex >= 32 && tex <= tr.Data.Length - 48 && model >= 32 && model <= wh.Data.Length - 64, "Invalid nested tire or wheel pointer.");
        config.Tire = new(tr.U(16), tr.U(20), tr.F(24), tr.U(4), tr.U(8), Convert.ToHexString(tr.Slice(32, tex - 32)));
        config.Wheel = new(wh.U(16), wh.U(4), wh.U(8), wh.U(20), wh.U(24), Convert.ToHexString(wh.Slice(32, model - 32)));
        config.PackBase = pack.U(0); config.PackReserved = CarInfo.Hex(pack.Slice(24, 40));
        config.InfoPadding = infoPad; config.TirePadding = tirePad; config.WheelPadding = wheelPad;
        config.OptionalSection14 = Convert.ToHexString(data.AsSpan(extra));
        return new(config, data[body..tire], tr.Data[tex..], wh.Data[model..]);
    }

    static Bin Wrap(ReadOnlySpan<byte> magic, byte[] payload, uint savedBase, uint reserved, string extension)
    {
        var bytes = CarInfo.Bytes(extension);
        int start = checked(32 + bytes.Length);
        Require(start % 16 == 0, "Wrapper payload must be 16-byte aligned.");
        var b = new Bin(new byte[checked(start + payload.Length)]);
        magic.CopyTo(b.Data); b.Word(4, savedBase); b.Word(8, reserved); b.Word(12, (uint)b.Data.Length);
        b.Pointer(28, start); bytes.CopyTo(b.Data, 32); payload.CopyTo(b.Data, start);
        return b;
    }
    public byte[] TireFile()
    {
        var t = Info.Tire;
        var b = Wrap("GTTR"u8, Tread.Data, t.SavedBase, t.Reserved08, t.Extension);
        b.Word(16, t.Repeats); b.Word(20, t.Flags); b.Float(24, t.SpecularPower); return b.Data;
    }
    public byte[] WheelFile()
    {
        var w = Info.Wheel;
        var b = Wrap("GTTW"u8, Wheel.File.Data, w.SavedBase, w.Reserved08, w.Extension);
        b.Word(16, w.Flags); b.Word(20, w.Reserved14); b.Word(24, w.Reserved18); return b.Data;
    }
    public byte[] Build()
    {
        byte[][] blocks = [Info.Encode(), Body.File.Data, TireFile(), WheelFile()];
        string?[] pads = [Info.InfoPadding, null, Info.TirePadding, Info.WheelPadding];
        var extra = CarInfo.Bytes(Info.OptionalSection14);
        int size = checked(64 + blocks.Sum(x => Aligned(x.Length)) + extra.Length);
        var pack = new Bin(new byte[size]);
        pack.Word(0, Info.PackBase); CarInfo.Reserved(pack, 24, 40, Info.PackReserved);
        int pos = 64;
        for (int i = 0; i < blocks.Length; i++)
        {
            var block = blocks[i]; pack.Word(4 + 4 * i, unchecked(Info.PackBase + (uint)pos));
            block.CopyTo(pack.Data, pos); pos += block.Length;
            if (pads[i] is string hex)
            {
                var bytes = CarInfo.Bytes(hex);
                Require(bytes.Length <= Aligned(pos) - pos, "Nonzero section padding no longer fits. Review the padding in CarInfo.json.");
                bytes.CopyTo(pack.Data, pos);
            }
            pos = Aligned(pos);
        }
        if (extra.Length != 0)
        {
            pack.Word(20, unchecked(Info.PackBase + (uint)pos)); extra.CopyTo(pack.Data, pos);
        }
        return pack.Data;
    }
    public void Dump(string folder, bool wrappers = false)
    {
        var dir = Directory.CreateDirectory(folder);
        Require(!dir.EnumerateFileSystemInfos().Any(), "Choose an empty project folder.");
        void Save(string name, byte[] bytes) => Project.Save(Path.Combine(dir.FullName, name), bytes);
        Save(Names[0], Encoding.UTF8.GetBytes(Info.Json()));
        Save(Names[1], Body.File.Data); Save(Names[2], Tread.Data); Save(Names[3], Wheel.File.Data);
        if (wrappers) { Save("Tire.gttr", TireFile()); Save("Wheel.gttw", WheelFile()); }
    }
    public void Save(string path)
    {
        var bytes = Build();
        _ = Read(bytes);
        Project.Save(path, bytes);
    }
}
