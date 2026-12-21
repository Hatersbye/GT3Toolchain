using CarFileTool;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.IO;
using ModelSetTool;
static class Program
{
    static byte[] Input(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, name));
    static void Check(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
    }
    static void Preview(string file, string? screenshot)
    {
        var window = new CarFileTool.MainWindow();
        window.LoadPath(file);
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(1170, 736)); root.Arrange(new Rect(0, 0, 1170, 736)); root.UpdateLayout();
        var pick = (ComboBox)window.FindName("Asset");
        foreach (int index in new[] { 1, 2, 0 })
        {
            pick.SelectedIndex = index; root.UpdateLayout();
            Check(((Image)window.FindName("Screen")).Source != null && ((TextBlock)window.FindName("Empty")).Text == "", "Failed preview " + index + " " + ((TextBlock)window.FindName("Empty")).Text);
        }
        if (screenshot != null)
        {
            var bmp = new RenderTargetBitmap(1170, 736, 96, 96, PixelFormats.Pbgra32); bmp.Render(root);
            var png = new PngBitmapEncoder(); png.Frames.Add(BitmapFrame.Create(bmp));
            using var stream = File.Create(screenshot); png.Save(stream);
        }
        Console.WriteLine("PASS WPF body, tire and wheel preview");
    }
    static void Files(CarPack car, byte[] original, bool preview = false)
    {
        var tmp = Directory.CreateTempSubdirectory("car-check-");
        try
        {
            string FileIn(string name) => Path.Combine(tmp.FullName, name);
            car.Dump(tmp.FullName, true);
            string[] inputs = CarPack.Names.Select(FileIn).ToArray();
            var read = CarPack.FromFiles(inputs[0], inputs[1], inputs[2], inputs[3]);
            var output = FileIn("output.bin");
            read.Save(output);
            Check(File.ReadAllBytes(output).SequenceEqual(original), "Dump/build differs");
            Check(File.ReadAllBytes(FileIn("Tire.gttr")).SequenceEqual(read.TireFile()) && File.ReadAllBytes(FileIn("Wheel.gttw")).SequenceEqual(read.WheelFile()), "Wrapper export");
            if (preview)
            {
                Preview(output, null);
                Preview(inputs[0], null);
            }
        }
        finally { tmp.Delete(true); }
    }
    static void VerifyEdits(CarPack car)
    {
        var cfg = CarInfo.Parse(car.Info.Json());
        cfg.FrontAxle = cfg.FrontAxle with { DiscRadius = .29f };
        cfg.CameraMounts = [.. cfg.CameraMounts, new Camera(new XYZ(.5f, 1.25f, -3), 5, 13, 4, 1.55f, 8)];
        cfg.DirectionalLampsA = [.. cfg.DirectionalLampsA, new Lamp(new(0, 0, 1, 0), new(0, 0, 1, 0), new(.5f, .6f, 2), 1, 2, new(0, 1, 2), new(1, .2f, .3f), 32, 1, 2, .125f)];
        cfg.Wheel = cfg.Wheel with { Flags = 6, SavedBase = 0x1800 };
        cfg.Tire = cfg.Tire with { Repeats = 5, Flags = 1, SpecularPower = 11, SavedBase = 0x3100 };
        cfg.PackBase = 0x4800; cfg.SavedBase = 0x9A00;
        var revised = new CarPack(cfg, car.Wheel.File.Data, Input("Signal.img"), car.Body.File.Data);
        var bytes = revised.Build();
        var copy = CarPack.Read(bytes);
        Check(copy.Info.Json() == cfg.Json(), "Edited GTCI and wrapper settings");
        Check(copy.Wheel.File.Data.SequenceEqual(car.Body.File.Data) && copy.Tread.Data.SequenceEqual(revised.Tread.Data) && copy.Body.File.Data.AsSpan(0, car.Wheel.File.Data.Length).SequenceEqual(car.Wheel.File.Data), "Nested assets changed");
        Check(copy.Build().SequenceEqual(bytes), "Repack with shifted tables");
        var bad = (byte[])bytes.Clone(); var corrupt = new Bin(bad); corrupt.Word(12, corrupt.U(8));
        Reject(() => CarPack.Read(bad));
        Reject(() => CarPack.Read(bytes[..(bytes.Length / 2)]));
        Reject(() => new CarPack(cfg, car.Body.File.Data, car.TireFile(), car.Wheel.File.Data));
        Reject(() => new CarPack(cfg, car.Body.File.Data, car.Tread.Data, car.WheelFile()));
        Console.WriteLine("PASS edited lamps, cameras, saved bases, resized assets and bad input checks");
    }
    static void Reject(Action read)
    {
        try { read(); } catch (InvalidDataException) { return; }
        throw new Exception("Invalid input was accepted.");
    }
    [STAThread]
    static void Main(string[] args)
    {
        _ = new CarFileTool.App();
        var info = new CarInfo
        {
            FrontAxle = new(1, 3, .145f, -.03f, 10),
            RearAxle = new(1, 3, .13f, -.02f, 0),
            CameraMounts = [new(new(0, -.8f, 0), 0, 0, 0, 1.4f, 8), new(new(0, -1.5f, -6), 0, 0, 0, 1.4f, 8)],
            DirectionalLampsA = [new(new(1, 0, 0, 0), new(0, 0, -1, 0), new(-.45f, 0, -1), 1, 1, new(-.45f, 0, -1), new(1, 1, 1), 3, 0, 0, 0)],
            TireBanks = [new(1, 2, 3, 3, 3, 3, 1, 5), new(1, 2, 4, 4, 4, 4, 1, 5)],
            DefaultTire = 1
        };
        var demo = new CarPack(info, Input("Animated.gtm1"), Input("Signal.img"), Input("Display.gtm1"));
        VerifyEdits(demo);
        Files(demo, demo.Build(), preview: true);
        if (args.Length > 0 && args[0] == "--example")
        {
            Directory.CreateDirectory("Examples");
            if (!File.Exists("Examples/Display.bin")) demo.Save("Examples/Display.bin");
            if (!Directory.Exists("Examples/Display")) demo.Dump("Examples/Display");
            Preview("Examples/Display/CarInfo.json", "Examples/Preview.png"); args = args[1..];
        }
        int failures = 0;
        foreach (string path in args)
        {
            try
            {
                var bytes = File.ReadAllBytes(path);
                var car = CarPack.Read(bytes);
                var copy = new CarPack(CarInfo.Parse(car.Info.Json()), car.Body.File.Data, car.Tread.Data, car.Wheel.File.Data);
                var built = copy.Build();
                int diff = Enumerable.Range(0, Math.Min(bytes.Length, built.Length)).FirstOrDefault(i => bytes[i] != built[i], -1);
                Check(diff < 0 && bytes.Length == built.Length, $"different at {diff:X} {bytes.Length}/{built.Length}");
                bool pod = Path.GetFileName(path).StartsWith("ty0150");
                Files(car, bytes, pod);
                if (pod) VerifyEdits(car);
                Console.WriteLine($"PASS {Path.GetFileName(path)} {bytes.Length} bytes");
            }
            catch (Exception e) { failures++; Console.WriteLine($"FAIL {Path.GetFileName(path)} {e.Message}"); }
        }
        if (failures > 0) throw new Exception(failures + " failures.");
    }
}
