namespace Tex1Tool;

public record Level(int Block, int Stride, int Width, int Height)
{
    public int Address(int format, int pixel) => GS.Address(Block, Stride, format, pixel % Width, pixel / Width);
    public override string ToString() => $"{Width} × {Height}   ·   BP {Block:X4}";
}
public record Palette(int Block, int Format, int Bank);
public record Key(int Offset, float Duration, int Data);
public record Channel(int Index, int Offset, int Id, int Mode, int Colors, int Destination, List<Key> Keys)
{
    public bool Contains(int pos) => pos >= Destination && pos < Destination + 4 * Colors;
    public override string ToString() => $"ID {Id}  /  C{Index}  ·  {Keys.Count} keys";

    public (int Current, int Next, float Blend) Sample(double seconds)
    {
        int k = 0, direction = 1;
        for (int steps = 0; steps < 65536; steps++)
        {
            float length = Keys[k].Duration;
            if (length <= 0 || Keys.Count == 1 || Mode > 2 || (Mode == 2 && k == Keys.Count - 1)) return (k, k, 0);
            if (Mode == 1) direction = k == Keys.Count - 1 ? -1 : k == 0 ? 1 : direction;
            int next = (k + direction) % Keys.Count;
            if (seconds < length) return (k, next, (float)(seconds / length));
            seconds -= length;
            k = next;
        }
        return (k, k, 0);
    }
}
public record Layer(string Label, string File, Palette? Palette, Channel? Animation = null, int KeyIndex = -1)
{
    public override string ToString() => Label;
    public int Resolve(int pos) => Animation is { } c && c.Contains(pos)
        ? c.Keys[KeyIndex].Data + pos - c.Destination : pos;
}
public class Texture(int index, int format, List<Level> levels, ulong[] registers)
{
    public int Index { get; } = index;
    public int Format { get; } = format;
    public List<Level> Levels { get; } = levels;
    public ulong[] Registers { get; } = registers;
    public List<Layer> Layers { get; } = [];
    public int Capacity => GS.Units(Format) switch { 1 => 16, 2 => 256, _ => 0 };
    public string Title => $"Texture {Index:D3}";
    public string Details => $"{Levels[0].Width} × {Levels[0].Height}    {GS.Name(Format)}";
    public string Summary => $"{Levels.Count} level{(Levels.Count == 1 ? "" : "s")}    /    {Layers.Count} view{(Layers.Count == 1 ? "" : "s")}";
}

public sealed class TextureSet
{
    public byte[] Data { get; }
    public List<Texture> Textures { get; } = [];
    public List<Transfer> Transfers { get; } = [];
    public List<Channel> Channels { get; } = [];
    public List<Dictionary<int, Palette>> Variations { get; } = [];
    public MemoryMap Map { get; }
    public int VramBlocks => U16(18);
    public int Size => I32(12);
    int U16(int p) => BinaryPrimitives.ReadUInt16LittleEndian(Data.AsSpan(p, 2));
    int I32(int p) => BinaryPrimitives.ReadInt32LittleEndian(Data.AsSpan(p, 4));
    int Pointer(int p, int size, bool optional = false)
    {
        int raw = I32(p);
        if (raw == 0 && optional) return 0;
        int pos = unchecked(raw - I32(4));
        if (pos < 0x30 || size < 0 || (long)pos + size > Size)
            throw new InvalidDataException($"Pointer at 0x{p:X} falls outside Tex1.");
        return pos;
    }
    static int Bits(ulong v, int shift, int mask) => (int)(v >> shift) & mask;
    public TextureSet(byte[] data)
    {
        Data = data;
        if (data.Length < 48 || !data.AsSpan(0, 4).SequenceEqual("Tex1"u8) || Size < 48 || Size > data.Length)
            throw new InvalidDataException("Expected an unpacked Tex1 file with a valid size field.");
        int nt = U16(20), nx = U16(22);
        int table = Pointer(24, nt * 40, nt == 0), transfers = Pointer(28, nx * 12, nx == 0);
        for (int i = 0; i < nx; i++)
        {
            int p = transfers + 12 * i;
            Transfers.Add(new(Pointer(p, 0), U16(p + 4) & 16383, data[p + 6] & 63, data[p + 7] & 63, U16(p + 8), U16(p + 10)));
        }
        Map = new(Transfers, Size);
        ReadPatches(nt);
        ReadChannels();
        for (int i = 0; i < nt; i++) Textures.Add(ReadTexture(i, table + i * 40));
    }

    void ReadPatches(int nt)
    {
        int p = Pointer(32, 4, true);
        if (p == 0) return;
        int count = I32(p);
        if ((uint)count > 4096 || p + 4L + 4L * count > Size) throw new InvalidDataException("Invalid variation count.");
        for (int i = 0; i < count; i++)
        {
            var patch = new Dictionary<int, Palette>();
            Variations.Add(patch);
            int rec = Pointer(p + 4 + 4 * i, 4, true);
            if (rec == 0) continue;
            int n = U16(rec);
            if (rec + 4L + n * 4L > Size) throw new InvalidDataException("Truncated palette variation.");
            for (int j = 0; j < n; j++)
            {
                int value = I32(rec + 4 + 4 * j), idx = (int)((uint)value >> 23);
                if (idx >= nt) throw new InvalidDataException($"Variation {i} points at missing texture {idx}.");
                patch[idx] = new(((value >> 5) + U16(16)) & 16383, (value >> 19) & 15, value & 31);
            }
        }
    }
    void ReadChannels()
    {
        int p = Pointer(36, 8, true);
        if (p == 0) return;
        int n = U16(p), start = Pointer(p + 4, n * 32, n == 0);
        for (int i = 0; i < n; i++)
        {
            int c = start + i * 32, colors = U16(c + 4), nk = U16(c + 6);
            int dest = Pointer(c + 8, colors * 4), keys = Pointer(c + 12, nk * 8);
            var list = new List<Key>();
            for (int j = 0; j < nk; j++)
            {
                int q = keys + 8 * j;
                float time = BitConverter.Int32BitsToSingle(I32(q));
                if (!float.IsFinite(time)) throw new InvalidDataException("Invalid animation duration.");
                list.Add(new(q, time, Pointer(q + 4, colors * 4)));
            }
            Channels.Add(new(i, c, U16(c), U16(c + 2), colors, dest, list));
        }
    }
    Texture ReadTexture(int i, int p)
    {
        ulong[] regs = Enumerable.Range(0, 5).Select(k => BinaryPrimitives.ReadUInt64LittleEndian(Data.AsSpan(p + 8 * k, 8))).ToArray();
        ulong t = regs[0], clamp = regs[4];
        int format = Bits(t, 20, 63), mips = Bits(regs[1], 2, 7);
        GS.Units(format);
        if (mips > 6) throw new InvalidDataException($"Texture {i} has more than six mip levels.");
        int Dim(int shift, int maxShift, int modeShift)
        {
            int nominal = 1 << Bits(t, shift, 15), max = Bits(clamp, maxShift, 1023);
            if (nominal > 1024) throw new InvalidDataException("Invalid TEX0 dimensions.");
            int mode = Bits(clamp, modeShift, 3);
            return mode != 3 && (max > 0 || mode == 2) ? Math.Min(nominal, max + 1) : nominal;
        }
        int w = Dim(26, 14, 0), h = Dim(30, 34, 2);
        var levels = new List<Level>();
        // MTBA computes only MIPTBP1, using TEX0 width even on rectangular images.
        int bits = Bits(t, 26, 15), side = 1 << bits;
        int storage = format switch { GS.T4 => 1, GS.T8 => 2, GS.Ct16 or GS.Ct16S => 4, _ => 8 };
        bool auto = (regs[1] & 512) != 0 && bits >= 5 && bits <= (storage == 8 ? 9 : 10);
        int nextBlock = Bits(t, 0, 16383), blocks = side * side * storage / 512;
        for (int l = 0; l <= mips; l++)
        {
            ulong a = l == 0 ? t : regs[2 + (l - 1) / 3] >> (20 * ((l - 1) % 3));
            if (auto && l is >= 1 and <= 3)
            {
                nextBlock = (nextBlock + blocks) & 16383;
                blocks = Math.Max(1, blocks / 4);
                a = (uint)(nextBlock | Math.Max(1, side >> (6 + l)) << 14);
            }
            levels.Add(new(Bits(a, 0, 16383), Bits(a, 14, 63), Math.Max(1, w >> l), Math.Max(1, h >> l)));
        }
        var texture = new Texture(i, format, levels, regs);
        if (texture.Capacity == 0)
        {
            texture.Layers.Add(new("Base", "base", null));
            return texture;
        }
        if (Bits(t, 55, 1) != 0) throw new InvalidDataException($"Texture {i} uses CSM2. TEXCLUT addressing is external.");
        var original = new Palette(Bits(t, 37, 16383), Bits(t, 51, 15), Bits(t, 56, 31));
        var banks = new Dictionary<Palette, string> { [original] = "Base" };
        for (int v = 0; v < Variations.Count; v++)
            if (Variations[v].TryGetValue(i, out var bank))
                banks[bank] = banks.TryGetValue(bank, out var label) ? label + $" · V{v}" : $"Variation {v}";
        foreach (var (bank, label) in banks)
        {
            if (bank.Format is not (GS.Ct32 or GS.Ct16 or GS.Ct16S))
                throw new InvalidDataException($"Texture {i} has unsupported CPSM {bank.Format}.");
            string stem = bank == original ? "base" : $"variation_{Variations.FindIndex(v => v.TryGetValue(i, out var b) && b == bank):D3}";
            texture.Layers.Add(new(label, stem, bank));
            foreach (var channel in Channels)
            {
                if (!Enumerable.Range(0, texture.Capacity).Any(k => channel.Contains(Map.Source(GS.Palette(bank.Block, bank.Format, bank.Bank, k)) / 2))) continue;
                for (int j = 0; j < channel.Keys.Count; j++)
                    texture.Layers.Add(new($"{label}  /  ID {channel.Id} · C{channel.Index} · Key {j}",
                        $"{stem}_channel_{channel.Index:D3}_key_{j:D3}", bank, channel, j));
            }
        }
        return texture;
    }

    // A palette color is addressed in file bytes, also for channels covering only a subrange.
    public int ColorOffset(Layer layer, int k)
    {
        var b = layer.Palette!;
        int addr = GS.Palette(b.Block, b.Format, b.Bank, k);
        int first = Map.Source(addr);
        if (first == 0) return -1;
        for (int i = 1; i < GS.Units(b.Format); i++)
            if (Map.Source(addr + i) != first + i) throw new InvalidDataException("Fragmented palette entry.");
        return layer.Resolve(first / 2);
    }
    public uint RawColor(int offset, int format)
    {
        if (offset < 0) return 0;
        return format == GS.Ct32 ? (uint)I32(offset) : (uint)U16(offset);
    }
    public uint[] Colors(Texture texture, Layer layer, int playId = -1, double time = 0)
    {
        int format = layer.Palette!.Format;
        uint[] result = new uint[texture.Capacity];
        var active = Channels.Where(c => c.Id == playId && c.Keys.Count > 0).Select(c => (c, s: c.Sample(time))).ToArray();
        for (int k = 0; k < result.Length; k++)
        {
            int pos = ColorOffset(layer, k);
            uint value = RawColor(pos, format);
            foreach (var (c, s) in active)
            {
                if (!c.Contains(pos) || format != GS.Ct32) continue;
                uint a = RawColor(c.Keys[s.Current].Data + pos - c.Destination, format);
                uint b = RawColor(c.Keys[s.Next].Data + pos - c.Destination, format);
                uint w = (uint)((1 - s.Blend) * 4096);
                value = 0;
                for (int shift = 0; shift < 32; shift += 8)
                    value |= ((((a >> shift) & 255) * w + ((b >> shift) & 255) * (4096 - w)) >> 12) << shift;
            }
            result[k] = GS.Decode(value, format);
        }
        return result;
    }
    public Raster Render(Texture texture, Layer layer, int mip, int playId = -1, double time = 0)
    {
        var level = texture.Levels[mip];
        var pixels = new uint[level.Width * level.Height];
        var palette = texture.Capacity == 0 ? null : Colors(texture, layer, playId, time);
        int p = texture.Format, n = GS.Units(p);
        for (int i = 0; i < pixels.Length; i++)
        {
            uint raw = Map.Read(Data, level.Address(p, i), n);
            pixels[i] = palette == null ? GS.Decode(raw, p) : palette[raw];
        }
        return new(level.Width, level.Height, pixels);
    }
}
