using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Buffers.Binary;
using Tex1Tool;

internal static class Program
{
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        Console.WriteLine("OK   " + message);
    }
    static Raster Pattern(int w, int h, Func<int, int, uint> color) =>
        new(w, h, Enumerable.Range(0, w * h).Select(i => color(i % w, i / w)).ToArray());
    static void Same(Raster a, Raster b, string message) => Check(a.Width == b.Width && a.Height == b.Height && a.Pixels.SequenceEqual(b.Pixels), message);
    static void Rejected(Action act, string message)
    {
        try { act(); } catch (InvalidDataException) { Check(true, message); return; }
        throw new Exception(message);
    }
    static Raster View(TextureSet s, int i, int l = 0, int m = 0) => s.Render(s.Textures[i], s.Textures[i].Layers[l], m);

    static void CheckNewLayouts()
    {
        var tile = Pattern(32, 16, (x, y) => 0xff000000u + (uint)((x + (x / 16) * 5 + 3 * y) % 16));
        var tileSet = new TextureSet(Builder.Build([new() { Base = tile, Format = GS.T4 }], true).Data);
        var transfer = tileSet.Transfers[0];
        Check(transfer is { Width: 8, Height: 8, Format: GS.Ct32 } &&
              tileSet.Data.AsSpan(transfer.Data, 8).SequenceEqual(new byte[] { 0xa0, 0x28, 0xf5, 0x7d, 0xb1, 0x39, 0x06, 0x8e }),
              "PSMT4 swizzled nibbles in CT32 transfer");
        Same(View(tileSet, 0), tile, "PSMT4 swizzled tile");

        Raster Paint(int seed) => Pattern(32, 16, (x, y) => 0xff000000u | (uint)seed << 8 | (uint)((x + y) & 15));
        var first = new Source { Base = Paint(1), Format = GS.T4 };
        first.Variations.Add(Paint(2));
        var second = new Source { Base = Paint(3), Format = GS.T4 };
        second.Clips.Add(new(8, 0, [Paint(6), Paint(7)], 0.1f));
        second.Variations.Add(Paint(4));
        var third = new Source { Base = Paint(5), Format = GS.T4 };
        var packed = new TextureSet(Builder.Build([first, second, third], true).Data);
        var a = packed.Textures[0].Layers[0].Palette!;
        var b = packed.Textures[1].Layers[0].Palette!;
        var c = packed.Textures[2].Layers[0].Palette!;
        Check(a.Bank == 6 && b == (a with { Bank = 2 }) && c.Bank == 0 && c.Block != a.Block,
            "base TEX0 CSA and fifth palette rollover");
        Check(packed.Variations[0][0] == a && packed.Variations[0][1] == b &&
              packed.Variations[1][0] == (a with { Bank = 4 }) && packed.Variations[1][1] == (a with { Bank = 0 }) &&
              packed.Variations[1][2] == c, "variation patch CSA 6/4/2/0 and fallback");
        var bank = packed.Transfers.Single(u => u.Block == a.Block);
        Check(bank is { Format: GS.Ct32, Width: 8, Height: 8 } && packed.VramBlocks == 5 &&
              packed.Channels.Single().Destination == bank.Data + 64, "packed CLUT footprint and animated sub-bank");
        for (int slot = 0; slot < 4; slot++)
            Check(packed.Data[bank.Data + slot * 64 + 1] == 4 - slot, $"packed CLUT row pair {slot}");
        Same(View(packed, 0, 1), Paint(2), "packed variation at CSA 4");
        Same(View(packed, 1, 2), Paint(7), "packed animation at CSA 2");
        Same(View(packed, 1, 3), Paint(4), "packed variation at CSA 0");
        var changed = new TextureSet(new Rebuild(packed, new() { { new(0, 1, 0), Paint(9) } }, new(true)).Run().Data);
        Same(View(changed, 0, 1), Paint(9), "rebuild edited packed variation");
        Same(View(changed, 1), Paint(3), "neighboring CLUT unchanged");

        foreach (int format in new[] { GS.T4, GS.T8, GS.Ct16, GS.Ct32 })
        {
            var input = Pattern(289, 271, (x, y) => ((x * 13 + y * 17) & 8) == 0 ? 0xff0000ffu : 0xff00ff00u);
            var doc = new TextureSet(Builder.Build([new() { Base = input, Format = format }], true).Data);
            Check(doc.Transfers.All(u => u.Format == GS.Ct32) && doc.Textures.Single().Format == format,
                $"{GS.Name(format)} transfer and sampling formats");
            Same(View(doc, 0), input, $"{GS.Name(format)} partial page edges");
        }
        var large = Pattern(1024, 1024, (x, y) => 0xff000000u | (uint)(x ^ y) % 256);
        var split = new TextureSet(Builder.Build([new() { Base = large, Format = GS.T8 }], true).Data);
        Check(split.Transfers.Count > 2 && split.Transfers.All(u => u.Width * u.Height / 4 <= 32767),
            "swizzled uploads respect GIF IMAGE limits");
        Same(View(split, 0), large, "large split texture");
    }

    [STAThread]
    static void Main(string[] args)
    {
        // Independent GS address examples, plus full-page bijections.
        Check(GS.Address(0, 2, GS.T8, 1, 2) == 74 && GS.Address(0, 2, GS.T4, 31, 3) == 63, "PSMT8 and PSMT4 column order");
        Check(GS.Palette(0, GS.Ct32, 2, 0) == 128 && GS.Palette(0, GS.Ct32, 0, 8) == 16, "CSA banks and CSM1 tile");
        foreach (var (p, w, h) in new[] { (0, 64, 32), (2, 64, 64), (10, 64, 64), (19, 128, 64), (20, 128, 128) })
        {
            var positions = new HashSet<int>();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++) positions.Add(GS.Address(0, w / 64, p, x, y));
            Check(positions.Count == w * h && positions.Max() < 16384, GS.Name(p) + " full page");
        }
        var red = 0xff0000ffu; var blue = 0xffff0000u; var white = 0xffffffffu;
        var a = Pattern(64, 64, (x, y) => x < 32 ? red : blue);
        var b = Pattern(64, 64, (x, y) => y < 32 ? white : 0);
        var c = Pattern(64, 64, (x, y) => x / 16 % 2 == 1 ? red : 0);
        var d = Pattern(64, 64, (x, y) => y / 16 % 2 == 1 ? white : blue);
        var source = new Source { Format = GS.T4, Base = a, Mips = 3 };
        source.Variations.Add(b);
        source.Clips.Add(new(7, 1, [c, d], 0.25f));
        var wide = Pattern(143, 79, (x, y) => 0xff000000u | (uint)((x + y * 17) % 230));
        var plain = Pattern(39, 23, (x, y) => (uint)(x + y * 256) | 0xff000000u);
        var source2 = new Source { Format = GS.T8, Base = wide };
        source2.Clips.Add(new(7, 0, [wide, wide], 0.5f));
        var result = Builder.Build([source,source2,new(){Base=plain,Format=GS.Ct32,Mips=4},
            new(){Base=b,Format=GS.Ct16}], true);
        var set = new TextureSet(result.Data);
        Check(set.Textures.Count == 4 && set.Channels.Count == 2 && set.Variations.Count == 2, "mixed set with two channels of ID 7");
        Same(View(set, 0), a, "shared bitmap base");
        Same(View(set, 0, 3), b, "unrelated picture in a variation");
        Same(View(set, 0, 1), c, "animation key 0");
        Same(View(set, 0, 2), d, "animation key 1");
        Same(View(set, 0, 3, 2), b.Down().Down(), "mipmaps across variants");
        Same(View(set, 1), wide, "odd extent, multiple pages");
        Same(View(set, 2, 0, 4), plain.Down().Down().Down().Down(), "direct mip level 4");
        Same(View(set, 3), b, "RGB5A1 and transparency");
        var t = set.Textures[0];
        Same(set.Render(t, t.Layers[0], 0, 7, 0.25), d, "channel preview");
        var sample = set.Channels[0].Sample(0.375);
        Check(sample == (1, 0, 0.5f), "ping-pong interpolation");
        Check(set.Render(t, t.Layers[0], 0, 7, 0.125).Pixels[0] == 0x807f0000u, "12-bit CLUT blend");
        var temp = Directory.CreateTempSubdirectory("tex1-check-");
        try
        {
            string folder = temp.FullName, manifest = Path.Combine(folder, Project.Manifest);
            Project.Dump(set, folder);
            var rebuilt = Project.Build(manifest, new());
            Check(rebuilt.Data.SequenceEqual(set.Data), "unchanged dump is byte identical");
            Same(Raster.Load(Path.Combine(folder, "texture_000/base_mip_0.png")), a, "PNG channels");
            var stripPath = Path.Combine(folder, "palettes/channel_000_key_000.png");
            var oldStrip = File.ReadAllBytes(stripPath);
            Pattern(16, 1, (_, _) => white).Save(stripPath);
            var stripSet = new TextureSet(Project.Build(manifest, new()).Data);
            Check(View(stripSet, 0, 1).Pixels.All(p => p == white), "raw channel strip import");
            File.WriteAllBytes(stripPath, oldStrip);
            var replacement = Pattern(64, 64, (x, y) => x < 32 ? blue : white);
            replacement.Save(Path.Combine(folder, "texture_000/base_channel_000_key_000_mip_0.png"));
            var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(manifest))!;
            json["Channels"]![0]!["Durations"]![1] = -0.75f;
            File.WriteAllText(manifest, json.ToJsonString());
            var changed = new TextureSet(Project.Build(manifest, new(true, true)).Data);
            Same(Raster.Load(Path.Combine(folder, "texture_000/base_channel_000_key_000_mip_0.png")), replacement, "PNG key input");
            Same(View(changed, 0, 1), replacement, "PNG key replacement");
            Same(View(changed, 0, 3), b, "unrelated palette preserved");
            Same(View(changed, 0, 1, 2), replacement.Down().Down(), "automatic mips");
            Check(changed.Channels[0].Keys[1].Duration == -0.75f, "signed holds");
            Same(View(changed, 0, 2), d, "second animation key preserved");
            var move = Pattern(64, 64, (x, y) => x < 32 ? 0 : blue);
            var reindex = new TextureSet(new Rebuild(set, new() { { new(0, 3, 0), move } }, new(true, true)).Run().Data);
            Same(View(reindex, 0, 3), move, "variation only");
        }
        finally { temp.Delete(true); }

        var shared = new TextureSet(Builder.Build([new(){Base=a,Format=GS.T4,Mips=1},
            new(){Base=b,Format=GS.T4,Mips=1,SharePrevious=true}], true).Data);
        Check(shared.Textures[0].Levels.SequenceEqual(shared.Textures[1].Levels) && shared.Transfers.Count == 3,
            "two slots share two bitmap uploads and one palette upload");
        Same(View(shared, 0), a, "first slot");
        Same(View(shared, 1), b, "independent second slot");
        var modified = new TextureSet(new Rebuild(shared, new() { { new(1, 0, 0), c } }, new(true, true)).Run().Data);
        Same(View(modified, 1), c, "joint reindex after import");
        Same(View(modified, 0), a, "shared neighbor retained");

        // A small palette loaded from sub-bank 2 of a larger CT32 transfer.
        var packed = Builder.Build([new() { Base = a, Format = GS.T4 }], true).Data;
        var original = new TextureSet(packed);
        int bank = original.Transfers[1].Data, tx = BitConverter.ToInt32(packed, 28);
        int register = BitConverter.ToInt32(packed, 24);
        var staging = new byte[packed.Length + 128];
        packed.CopyTo(staging, 0);
        BinaryPrimitives.WriteInt32LittleEndian(staging.AsSpan(12), staging.Length);
        staging[register + 7] |= 2;
        BinaryPrimitives.WriteInt32LittleEndian(staging.AsSpan(tx + 12), packed.Length);
        staging[tx + 22] = 4;
        Array.Copy(packed, bank, staging, packed.Length + 64, 64);
        Same(View(new TextureSet(staging), 0), a, "packed CSA palette");

        var auto = Builder.Build([new() { Base = a, Format = GS.Ct32, Mips = 3 }], true).Data;
        register = BitConverter.ToInt32(auto, 24);
        auto[register + 9] |= 2;
        Array.Clear(auto, register + 16, 8);
        Same(View(new TextureSet(auto), 0, 0, 3), a.Down().Down().Down(), "automatic mip addresses");
        var many = new Source { Base = wide, Format = GS.T4 };
        Rejected(() => Builder.Build([many], true), "strict overflow");
        var lossy = Builder.Build([many], false);
        Check(View(new TextureSet(lossy.Data), 0).Pixels.Distinct().Count() <= 16 && lossy.Notes.Count != 0, "joint quantizer");
        // Known CT32 transfer bytes for row-major, first-seen palette indices.
        var raw = Builder.Build([new() { Base = Pattern(16, 16, (x, y) => 0xff000000u + (uint)(x + y * 16)), Format = GS.T8 }], true).Data;
        int offset = BitConverter.ToInt32(raw, 28);
        int start = BitConverter.ToInt32(raw, offset);
        Check(raw[offset + 7] == GS.Ct32 && raw[offset + 8] == 8 && raw[offset + 10] == 8 &&
              raw.AsSpan(start, 8).SequenceEqual(new byte[] { 0, 36, 8, 44, 1, 37, 9, 45 }) &&
              raw.AsSpan(start + 32, 4).SequenceEqual(new byte[] { 16, 52, 24, 60 }), "PSMT8 swizzled host bytes");
        // Feed a separate linear sequence to test cross-format reads independently of the builder.
        for (int i = 0; i < 256; i++) raw[start + i] = (byte)i;
        var mixed = new TextureSet(raw);
        var pixels = View(mixed, 0).Pixels;
        Check(pixels[1] == 0xff000004 && pixels[16] == 0xff000020 && pixels[32] == 0xff000011, "cross-format transfer decoding");
        var linear = (byte[])raw.Clone();
        linear[offset + 6] = 2; linear[offset + 7] = GS.T8;
        linear[offset + 8] = 16; linear[offset + 10] = 16;
        var legacy = new TextureSet(linear);
        Same(View(legacy, 0), Pattern(16, 16, (x, y) => 0xff000000u + (uint)(x + y * 16)), "legacy linear transfer decoding");
        var edit = Pattern(16, 16, (x, y) => x % 2 == 0 ? red : blue);
        var editedLinear = new TextureSet(new Rebuild(legacy, new() { { new(0, 0, 0), edit } }, new()).Run().Data);
        Check(editedLinear.Transfers.SequenceEqual(legacy.Transfers), "existing linear upload layout preserved");
        Same(View(editedLinear, 0), edit, "legacy linear transfer edit");
        var converted = new TextureSet(new Rebuild(mixed, new() { { new(0, 0, 0), Pattern(16, 16, (x, y) => x < 4 ? red : white) } }, new()).Run().Data);
        Check(View(converted, 0).Pixels[0] == red && View(converted, 0).Pixels[4] == white, "cross-format inverse");
        BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(28), int.MaxValue);
        Rejected(() => new TextureSet(raw), "reject invalid pointer");
        CheckNewLayouts();
        var demo = Demo.Create();
        Check(demo.Channels.Count == 27 && demo.Channels.Select(c => c.Id).Distinct().Count() == 11, "27 channels, 11 IDs");
        Task.Run(() =>
        {
            var scratch = Directory.CreateTempSubdirectory("tex1-demo-");
            try
            {
                Project.Dump(demo, scratch.FullName);
                var saved = Project.Build(Path.Combine(scratch.FullName, Project.Manifest), new());
                Check(saved.Data.SequenceEqual(demo.Data), "full animated demo dump and rebuild on a worker thread");
                Same(Raster.Load(Path.Combine(scratch.FullName, "texture_000/base_mip_0.png")), View(demo, 0), "worker PNG decode");
            }
            finally { scratch.Delete(true); }
        }).GetAwaiter().GetResult();
        if (args.Length > 1) Project.Save(args[1], demo.Data);
        if (args.Length > 0)
        {
            var app = new App();
            app.InitializeComponent();
            var window = new MainWindow();
            var create = new CreateWindow();
            var options = new BuildOptions();
            window.ShowSet(demo, "Signal.img");
            var root = (FrameworkElement)window.Content;
            root.Measure(new Size(1190, 708)); root.Arrange(new Rect(0, 0, 1190, 708)); root.UpdateLayout();
            var image = new RenderTargetBitmap(1190, 708, 96, 96, PixelFormats.Pbgra32);
            image.Render(root);
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(args[0]);
            encoder.Save(file);
            Check(image.PixelWidth == 1190, "WPF UI layout");
        }
    }
}
