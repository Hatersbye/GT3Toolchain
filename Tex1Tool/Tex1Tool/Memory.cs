global using System.IO;
global using System.Buffers.Binary;
global using System.Numerics;
using System.Windows.Media.Imaging;
using System.Windows.Media;

namespace Tex1Tool;

// Addresses are in 4-bit units so a packed 4-bit transfer never loses half a byte.
public static class GS
{
    public const int Vram = 0x800000;
    public const int Ct32 = 0, Ct24 = 1, Ct16 = 2, Ct16S = 10, T8 = 19, T4 = 20, T8H = 27, T4HL = 36, T4HH = 44;
    public static int Units(int p) => p switch
    {
        Ct32 => 8,
        Ct24 => 6,
        Ct16 or Ct16S => 4,
        T8 or T8H => 2,
        T4 or T4HL or T4HH => 1,
        _ => throw new InvalidDataException($"Unsupported GS format 0x{p:X2}.")
    };
    public static string Name(int p) => p switch
    {
        Ct32 => "PSMCT32",
        Ct24 => "PSMCT24",
        Ct16 => "PSMCT16",
        Ct16S => "PSMCT16S",
        T8 => "PSMT8",
        T4 => "PSMT4",
        T8H => "PSMT8H",
        T4HL => "PSMT4HL",
        T4HH => "PSMT4HH",
        _ => "?"
    };

    // Page -> block -> column. T4 and T8 interleave rows within each 256-byte block.
    public static int Address(int bp, int bw, int p, int x, int y)
    {
        bool packed = p is T8 or T4;
        bool tall = p is Ct16 or Ct16S or T4;
        int pw = packed ? 7 : 6, ph = pw - (tall ? 0 : 1);
        int page = (x >> pw) + (y >> ph) * (packed ? bw >> 1 : bw);
        int bx = (x >> (pw - (tall ? 2 : 3))) & (tall ? 3 : 7);
        int by = (y >> (ph - (tall ? 3 : 2))) & (tall ? 7 : 3);
        int a = tall ? by : bx, b = tall ? bx : by;
        int block = (a & 1) | ((b & 1) << 1) | ((a & 2) << 1) | ((b & 2) << 2) | ((a & 4) << 2);
        if (p == Ct16S) block = (block & 3) | ((block & 16) >> 2) | ((block & 12) << 1);
        int start = ((bp + page * 32 + block) & 0x3fff) * 512;
        int word = (x & 1) | ((y & 1) << 1) | ((x & 6) << 1);
        if (packed)
        {
            word ^= ((y ^ (y >> 1)) & 2) << 2;
            int lane = ((y & 2) >> 1) | ((x & 8) >> 2);
            if (p == T4) lane |= (x & 16) >> 2;
            return start + ((y & 12) << 5) + word * 8 + (p == T4 ? lane : lane * 2);
        }
        start += (word + ((y & 6) << 3)) * 8;
        return start + (p switch { Ct16 or Ct16S => (x & 8) >> 1, T8H or T4HL => 6, T4HH => 7, _ => 0 });
    }

    // GT3 gfx_set_texture_regs loads the full bank as T8 when CSA is nonzero.
    public static int Palette(int bp, int p, int csa, int i)
    {
        int k = i + 16 * (csa & (p == Ct32 ? 15 : 31));
        int tile = (k & ~24) | ((k & 8) << 1) | ((k & 16) >> 1);
        return Address(bp, 1, p, tile & 15, tile >> 4);
    }

    // Packed uint colors use R in the least significant byte throughout the editor.
    public static uint Decode(uint v, int p)
    {
        if (p == Ct24) return v | 0xff000000;
        if (p == Ct32) return (v & 0xffffff) | Math.Min(255u, ((v >> 24) * 255 + 64) / 128) << 24;
        static uint Five(uint a) => ((a & 31) * 255 + 15) / 31;
        return Five(v) | Five(v >> 5) << 8 | Five(v >> 10) << 16 | ((v & 32768) != 0 ? 0xff000000u : 0);
    }
    public static uint Encode(uint rgba, int p)
    {
        if (p == Ct24) return rgba & 0xffffff;
        if (p == Ct32) return (rgba & 0xffffff) | (((rgba >> 24) * 128 + 127) / 255) << 24;
        static uint Five(uint a) => ((a & 255) * 31 + 127) / 255;
        return Five(rgba) | Five(rgba >> 8) << 5 | Five(rgba >> 16) << 10 | ((rgba >> 16) & 32768);
    }
}

public record Transfer(int Data, int Block, int Stride, int Format, int Width, int Height);

// Reverse mapping makes mixed-format uploads and overlapping transfers editable.
// Zero denotes unmapped VRAM. Later transfers win, just as on the GS.
public sealed class MemoryMap
{
    readonly int[] map = new int[GS.Vram];
    public MemoryMap(IEnumerable<Transfer> transfers, int fileSize)
    {
        long total = 0;
        foreach (var t in transfers)
        {
            int n = GS.Units(t.Format);
            long size = (long)t.Width * t.Height * n;
            if (t.Data < 0 || t.Data * 2L + size > fileSize * 2L || (total += size) > 16L * GS.Vram)
                throw new InvalidDataException("Invalid image transfer extent.");
            int src = 2 * t.Data;
            for (int y = 0; y < t.Height; y++)
                for (int x = 0; x < t.Width; x++)
                {
                    int dst = GS.Address(t.Block, t.Stride, t.Format, x, y);
                    for (int j = 0; j < n; j++) map[dst + j] = src++;
                }
        }
    }
    public int Source(int address) => map[address];
    public static int Nibble(byte[] data, int i) => (data[i >> 1] >> ((i & 1) * 4)) & 15;
    public uint Read(byte[] data, int address, int n)
    {
        uint v = 0;
        for (int i = n - 1; i >= 0; i--)
        {
            int s = map[address + i];
            v = (v << 4) | (s == 0 ? 0 : (uint)Nibble(data, s));
        }
        return v;
    }
}

public sealed record Raster(int Width, int Height, uint[] Pixels)
{
    public static Raster Load(string path)
    {
        using var file = File.OpenRead(path);
        var image = new PngBitmapDecoder(file, BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile,
            BitmapCacheOption.OnDemand).Frames[0];
        int w = image.PixelWidth, h = image.PixelHeight;
        if (w is < 1 or > 1024 || h is < 1 or > 1024)
            throw new InvalidDataException($"{Path.GetFileName(path)} must be within 1–1024 pixels per axis.");
        var source = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        var data = new uint[w * h];
        source.CopyPixels(data, w * 4, 0);
        return new(w, h, Swap(data));
    }
    static uint[] Swap(uint[] pixels)
    {
        for (int i = 0; i < pixels.Length; i++)
        {
            uint c = pixels[i];
            pixels[i] = (c & 0xff00ff00) | ((c >> 16) & 255) | ((c & 255) << 16);
        }
        return pixels;
    }
    public BitmapSource Bitmap()
    {
        var bitmap = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, Swap((uint[])Pixels.Clone()), 4 * Width);
        bitmap.Freeze();
        return bitmap;
    }
    public void Save(string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(Bitmap()));
        using var stream = File.Create(path);
        encoder.Save(stream);
    }
    public Raster Down()
    {
        int w = Math.Max(1, Width / 2), h = Math.Max(1, Height / 2);
        var result = new uint[w * h];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                uint r = 0, g = 0, b = 0, a = 0, count = 0;
                for (int j = y * Height / h; j < (y + 1) * Height / h; j++)
                    for (int i = x * Width / w; i < (x + 1) * Width / w; i++)
                    {
                        uint c = Pixels[j * Width + i], alpha = c >> 24;
                        r += (c & 255) * alpha; g += ((c >> 8) & 255) * alpha; b += ((c >> 16) & 255) * alpha; a += alpha; count++;
                    }
                result[y * w + x] = a == 0 ? 0 : (r / a | g / a << 8 | b / a << 16 | ((a + count / 2) / count) << 24);
            }
        return new(w, h, result);
    }
}
