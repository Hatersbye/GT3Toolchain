namespace Tex1Tool;

public class Source
{
    public required Raster Base { get; init; }
    public required int Format { get; init; }
    public List<Raster> Variations { get; } = [];
    public List<Clip> Clips { get; } = [];
    public int Mips { get; init; }
    public bool SharePrevious { get; set; }
    public int? ShareWith { get; set; }
    public bool CanShare(Source other) => Format is GS.T4 or GS.T8 && Format == other.Format &&
        Mips == other.Mips && Base.Width == other.Base.Width && Base.Height == other.Base.Height;
    public string Name { get; init; } = "";
    public override string ToString() => $"{(SharePrevious ? "↳ Shared   " : "")}{Name}    {Base.Width} × {Base.Height}    {GS.Name(Format)}    +{Mips} mips    {Variations.Count} variants    {Clips.Count} clips";
}
public record Clip(ushort Id, ushort Mode, Raster[] Frames, float Seconds);

public static class Builder
{
    // Texture coordinates use the sampling PSM. Transfers use CT32 coordinates.
    // Rebuild.Pixel scatters the quantized indices through the inverse transfer
    // map, so the data is already swizzled when it reaches the file.
    public static Result Build(IReadOnlyList<Source> items, bool exact, IReadOnlyDictionary<Frame,Raster>? mipImages = null, bool explicitBanks = false)
    {
        if (items.Count is 0 or > 512) throw new InvalidDataException("Choose between 1 and 512 base images.");
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        int Reserve(int size, int alignment = 16)
        {
            int pos = checked(((int)buffer.Length + alignment - 1) & -alignment);
            buffer.SetLength(checked(pos + size));
            return pos;
        }
        void Word(int at, int value) { buffer.Position = at; writer.Write(value); }
        void Short(int at, int value) { buffer.Position = at; writer.Write(checked((ushort)value)); }
        void Reg(int at, ulong value) { buffer.Position = at; writer.Write(value); }
        int variantCount = items.Max(s => s.Variations.Count);
        int clips = items.Sum(s => s.Clips.Count);
        Reserve(48);
        Word(0, 0x31786554);
        Short(20, items.Count);
        int regs = Reserve(items.Count * 40);
        Word(24, regs);
        var uploads = new List<Transfer>();
        var patches = new List<List<int>>();
        if (variantCount > 0) for (int i = 0; i < variantCount + (explicitBanks ? 0 : 1); i++) patches.Add([]);
        int channels = 0;
        if (clips > 0)
        {
            int p = Reserve(8);
            Word(36, p); Short(p, clips);
            channels = Reserve(clips * 32);
            Word(p + 4, channels);
        }
        int block = 0, channel = 0;
        int Allocate(int count)
        {
            if (count > 16384 - block)
                throw new InvalidDataException("The texture set exceeds 4 MiB of GS VRAM.");
            int start = block;
            block += count;
            return start;
        }

        int Upload32(int bp, int width, int height)
        {
            int data = Reserve(width * height * 4, 64);
            uploads.Add(new(data, bp, 1, GS.Ct32, width, height));
            return data;
        }

        (int BP, int BW) Bitmap(int width, int height, int format)
        {
            // Each page is 32 blocks. CT16 and T4 transpose the CT32 block grid.
            // Keep the original texture pitch, even for a narrow last column.
            bool transpose = format is GS.T4 or GS.Ct16;
            int pageWidth = format is GS.T8 or GS.T4 ? 128 : 64;
            int pageHeight = transpose ? pageWidth : pageWidth / 2;
            int cols = (width + pageWidth - 1) / pageWidth;
            int bw = cols * (pageWidth / 64);
            int bp = Allocate(1 + GS.Address(0, bw, format, width - 1, height - 1) / 512);
            int full = 0;
            void FlushPages(int end)
            {
                // One CT32 page is 512 quadwords. GIF IMAGE has a 15-bit count.
                while (full > 0)
                {
                    int pages = Math.Min(full, 63);
                    Upload32(end - full * 32, 64, pages * 32);
                    full -= pages;
                }
            }
            int page = bp;
            for (int y = 0; y < height; y += pageHeight)
            for (int x = 0; x < width; x += pageWidth, page += 32)
            {
                int w = Math.Min(pageWidth, width - x);
                int h = Math.Min(pageHeight, height - y);
                if (w == pageWidth && h == pageHeight)
                {
                    full++;
                    continue;
                }
                FlushPages(page);
                int blockWidth = pageWidth / (transpose ? 4 : 8);
                int blockHeight = pageHeight / (transpose ? 8 : 4);
                int across = (w + blockWidth - 1) / blockWidth;
                int down = (h + blockHeight - 1) / blockHeight;
                Upload32(page, 8 * (transpose ? down : across), 8 * (transpose ? across : down));
            }
            FlushPages(page);
            return (bp, bw);
        }

        // One 8x8 CT32 block holds four 8x2 palettes. Each pair of rows is a
        // contiguous 64-byte CLUT destination in the host transfer as well.
        // Keep unchanged paint banks on the original CLUT so they still see
        // palette animation writes. A different image needs its own CLUT.
        bool Separate(Source s, Raster v) => !explicitBanks || v.Width != s.Base.Width ||
            v.Height != s.Base.Height || !v.Pixels.AsSpan().SequenceEqual(s.Base.Pixels);
        int remaining = items.Where(t => t.Format == GS.T4).Sum(t => 1 + t.Variations.Count(v => Separate(t, v)));
        int clutBlock = 0, clutData = 0, free = 0;
        (int BP, int CSA, int Offset) Bank(int format)
        {
            if (format == GS.T8)
            {
                int bp = Allocate(4);
                return (bp, 0, Upload32(bp, 16, 16));
            }
            if (free == 0)
            {
                free = Math.Min(4, remaining);
                clutBlock = Allocate(1);
                clutData = Upload32(clutBlock, 8, 2 * free);
            }
            remaining--;
            int slot = --free;
            return (clutBlock, slot * 2, clutData + slot * 64);
        }
        var edits = new Dictionary<Frame, Raster>();
        var locations = new (ulong Bitmap, ulong[] Mips)[items.Count];
        for (int i = 0; i < items.Count; i++)
        {
            var s = items[i];
            int w = s.Base.Width, h = s.Base.Height, fmt = s.Format;
            if (w is < 1 or > 1024 || h is < 1 or > 1024 || s.Mips is < 0 or > 6 || s.Mips > BitOperations.Log2((uint)Math.Max(w, h)))
                throw new InvalidDataException($"Invalid dimensions or mip count on texture {i}.");
            if (fmt is not (GS.T4 or GS.T8 or GS.Ct16 or GS.Ct32)) throw new InvalidDataException("Unsupported new pixel format.");
            bool indexed = fmt is GS.T4 or GS.T8;
            if (!indexed && (s.Variations.Count + s.Clips.Count) > 0)
                throw new InvalidDataException("Palette variations and clips require PSMT4 or PSMT8.");
            int p = regs + i * 40;
            ulong tex0 = (ulong)fmt << 20 | (ulong)BitOperations.Log2(BitOperations.RoundUpToPowerOf2((uint)w)) << 26
                | (ulong)BitOperations.Log2(BitOperations.RoundUpToPowerOf2((uint)h)) << 30 | 1UL << 34;
            ulong[] mips = new ulong[2];
            if (s.ShareWith.HasValue || s.SharePrevious)
            {
                int owner = s.ShareWith ?? i - 1;
                if (owner < 0 || owner >= i || !s.CanShare(items[owner]))
                    throw new InvalidDataException($"Texture {i} must reference an earlier indexed texture with matching format, dimensions and mip count.");
                tex0 |= locations[owner].Bitmap;
                mips = locations[owner].Mips;
            }
            else for (int m = 0; m <= s.Mips; m++)
                {
                    var img = Bitmap(Math.Max(1, w >> m), Math.Max(1, h >> m), fmt);
                    ulong loc = (uint)(img.BP | img.BW << 14);
                    if (m == 0) tex0 |= loc;
                    else mips[(m - 1) / 3] |= loc << (20 * ((m - 1) % 3));
                }
            locations[i] = (tex0 & 0xfffff, mips);
            edits[new(i, 0, 0)] = s.Base;
            if (indexed)
            {
                int colors = fmt == GS.T8 ? 256 : 16;
                var bank = Bank(fmt);
                tex0 |= (ulong)bank.BP << 37 | (ulong)bank.CSA << 56 | (1UL << 61);
                int view = 1;
                foreach (var clip in s.Clips)
                {
                    if (clip.Frames.Length < 2 || clip.Mode > 2 || !float.IsFinite(clip.Seconds) || clip.Seconds <= 0)
                        throw new InvalidDataException("Clips need at least two PNGs and a positive duration.");
                    int c = channels + 32 * channel++;
                    Short(c, clip.Id); Short(c + 2, clip.Mode); Short(c + 4, colors); Short(c + 6, clip.Frames.Length);
                    Word(c + 8, bank.Offset);
                    int keys = Reserve(clip.Frames.Length * 8);
                    Word(c + 12, keys);
                    for (int j = 0; j < clip.Frames.Length; j++)
                    {
                        Word(keys + j * 8, BitConverter.SingleToInt32Bits(clip.Seconds));
                        Word(keys + j * 8 + 4, Reserve(colors * 4));
                        edits[new(i, view++, 0)] = clip.Frames[j];
                    }
                }
                for (int v = 0; v < patches.Count; v++)
                {
                    var selection = bank;
                    int index = explicitBanks ? v : v - 1;
                    if (index >= 0 && index < s.Variations.Count && Separate(s, s.Variations[index]))
                    {
                        selection = Bank(fmt);
                        edits[new(i, view++, 0)] = s.Variations[index];
                    }
                    patches[v].Add(i << 23 | selection.BP << 5 | selection.CSA);
                }
            }
            Reg(p, tex0);
            Reg(p + 8, (ulong)(uint)((s.Mips > 0 ? 0x1e0 : 0x60) | s.Mips << 2));
            Reg(p + 16, mips[0]); Reg(p + 24, mips[1]);
            Reg(p + 32, 10UL | ((ulong)(w - 1) << 14) | ((ulong)(h - 1) << 34));
        }
        if (patches.Count > 0)
        {
            int table = Reserve(4 + 4 * patches.Count); Word(32, table); Word(table, patches.Count);
            for (int i = 0; i < patches.Count; i++)
            {
                var list = patches[i];
                int p = Reserve(4 + 4 * list.Count, 4);
                Word(table + 4 + i * 4, p); Word(p, list.Count);
                for (int j = 0; j < list.Count; j++) Word(p + 4 + j * 4, list[j]);
            }
        }
        int xfer = Reserve(uploads.Count * 12);
        Word(28, xfer); Short(22, uploads.Count);
        for (int i = 0; i < uploads.Count; i++)
        {
            int p = xfer + i * 12;
            var u = uploads[i];
            Word(p, u.Data); Word(p + 4, u.Block | u.Stride << 16 | u.Format << 24);
            Short(p + 8, u.Width); Short(p + 10, u.Height);
        }
        Short(18, block);
        Word(12, Reserve(0, 64));
        if (mipImages != null)
            foreach (var (frame, image) in mipImages) edits.Add(frame, image);
        return new Rebuild(new TextureSet(buffer.ToArray()), edits, new(exact, true)).Run();
    }
}
