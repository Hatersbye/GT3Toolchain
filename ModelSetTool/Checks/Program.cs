using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ModelSetTool;

static class Program
{
    static void Test(bool ok, string message)
    {
        if (!ok) throw new Exception(message);
        Console.WriteLine("Pass · " + message);
    }
    static void Reject(Action f, string message)
    {
        try { f(); } catch (InvalidDataException) { Test(true, message); return; }
        throw new Exception(message);
    }
    static void Corners(Model m, string file, int lod)
    {
        var before = Fbx.Groups(m, Flow.Walk(m, 0, null, lod));
        var after = Fbx.Read(file);
        Test(before.Count == after.Count, "FBX mesh group count");
        Test(before.Count(g => g.HasColors) == after.Count(g => g.HasColors), "FBX color layers match C080 color streams");
        int total = 0;
        foreach (var g in before)
        {
            var other = after.Single(x => x.Shape == g.Shape && x.Material == g.Material && x.Texture == g.Texture && x.HasColors == g.HasColors);
            if (other.Indices.Count != g.Indices.Count) throw new Exception("Triangle count changed");
            for (int i = 0; i < g.Indices.Count; i++)
            {
                var a = g.Points[g.Indices[i]]; var b = other.Points[other.Indices[i]];
                for (int j = 0; j < 5; j++) if (Math.Abs(a[j] - b[j]) > 0.00002) throw new Exception($"Shape {g.Shape} corner {i} component {j}: {a[j]} to {b[j]}");
                total++;
            }
        }
        Test(total > 0, $"All {total} Blender corner positions and UVs match");
    }
    static void RoundTrip(Model m, bool demo)
    {
        var dir = Directory.CreateTempSubdirectory("render-test-");
        try
        {
            Projects.Dump(m, dir.FullName);
            string yaml = Path.Combine(dir.FullName, "model_set.yaml");
            string file = Path.Combine(dir.FullName, "model0.lod0.fbx");
            Test(dir.GetDirectories().All(d => d.Name is "Textures" or "Variations") && dir.GetFiles().All(f => f.Extension is ".yaml" or ".fbx" or ".settings" or ".txt"), "Portable project contents");
            Test(!System.Text.RegularExpressions.Regex.IsMatch(File.ReadAllText(yaml), @"(Materials|Bounds|Animations|Textures|GifTags|ScaleFlags|LodSphere|TextureTables):"), "Command and mode only YAML");
            Corners(m, file, 0);
            var loaded = Projects.Build(yaml);
            Test(loaded.Parts.Length == 1 && loaded.Shapes.Count == m.Shapes.Count, "Rebuilt without binary template");
            if (!demo) { Test(new Scene(loaded, new() { SkipCull = true }).Draws.Count == 0, "Cull branch rebuilt"); return; }
            Corners(m, Path.Combine(dir.FullName, "model0.lod1.fbx"), 1);
            Test(new Scene(loaded, new() { Lod = 1 }).Draws.All(d => d.Shape == 1) && new Scene(loaded, new() { Lod = 0 }).Draws.All(d => d.Shape == 0), "LOD routing");
            Test(new Tex1Tool.TextureSet(loaded.Texture(loaded.TextureBanks[0][0])).Channels.Count == 27, "Rebuilt all palette clips");
            foreach (var id in new[] { "Var0", "Var1" })
            {
                var bank = Path.Combine(dir.FullName, "Variations", id);
                Test(File.Exists(Path.Combine(bank, "materials.txt")) && Enumerable.Range(0, 3).All(i => File.Exists(Path.Combine(bank, $"0.{i}.png"))), id + " layout");
            }
            var standalone = Fbx.New(file);
            var set = new Tex1Tool.TextureSet(standalone.Texture(standalone.TextureBanks[0][0]));
            Test(set.Textures.Count == 3 && set.Channels.Count == 27 && set.Variations.Count == 2 && standalone.MaterialBanks.Length == 3, "FBX imports images, clips and both banks");
            var text = File.ReadAllText(yaml);
            Test(!text.Contains("Entry:") && !text.Contains("Sha256") && text.Contains("modelCallback(ActiveWing);"), "Sequential callback syntax");
            File.WriteAllText(yaml, text.Replace("modelCallback(ActiveWing)", "modelCallback(Steering)").Replace("pgluSetTexTable(0);", "glDisable(GL_ALPHA_TEST);\n        - pgluSetTexTable(0);"));
            var groups = Fbx.Read(file);
            var group = groups.Single();
            group.Points = group.Points.Select(p => p.Concat(new float[] { p[0] + 1, p[1], p[2] }).ToArray()).ToList();
            Fbx.Run(new() { [file] = groups });
            loaded = Projects.Build(yaml);
            Test(loaded.Commands.Values.Any(c => c.Op == 27) && !loaded.Commands.Values.Any(c => c.Op == 6 && c.Args[0] == 6), "Sequence insertion and callback edit");
            Test(loaded.Tracks.Length == 2 && new Scene(loaded, new() { Seconds = 1 }).Draws.First().Weight == .5f, "Relocated angle and morph");
            Test(Fbx.New(file).Meshes.Values.Any(g => g.End.Length > 0), "Standalone key import");
            Directory.CreateDirectory("Examples");
            var second = Path.Combine(dir.FullName, "second");
            Projects.Dump(loaded, second);
            Test(Projects.Build(Path.Combine(second, "model_set.yaml")).Meshes.Values.Any(g => g.End.Length > 0), "Paired keys survive another FBX round trip");
        }
        finally { dir.Delete(true); }
    }
    static void TestFbxImages()
    {
        var dir = Directory.CreateTempSubdirectory("fbx-images-");
        try
        {
            string src = Directory.CreateDirectory(Path.Combine(dir.FullName, "Textures")).FullName;
            string png = Path.Combine(src, "0.0.png");
            var raster = new Tex1Tool.Raster(16, 16, Enumerable.Repeat(0xff123456u, 256).ToArray());
            raster.Save(png);
            string file = Path.Combine(dir.FullName, "linked.fbx");
            string packed = Path.Combine(dir.FullName, "embedded.fbx");
            MeshGroup Triangle(int id) => new()
            {
                Shape = id,
                Texture = 1,
                Material = 1,
                HasColors = id == 1,
                Points = [[0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1], [6, 0, 0, 1, 0, 0, 0, 1, 1, 1, 1, 1], [0, 8, 0, 0, 1, 0, 0, 1, 1, 1, 1, 1]],
                Indices = [0, 1, 2]
            };
            Fbx.Run(new() { [file] = [Triangle(0), Triangle(1)] });
            Fbx.Run(new() { [packed] = [Triangle(0), Triangle(1)] }, embed: true);
            var linked = Fbx.Run(new() { [file] = null }, extract: true)[file];
            Test(linked.All(g => g.Bitmap != null && g.Bitmap.Pixels.SequenceEqual(raster.Pixels)), "Linked material image read through Blender");
            File.Delete(png);
            var imported = Fbx.New(packed);
            var tex = TexturePopup.FromSet(imported, 0, 0).Single();
            Test(tex.Base.Pixels.SequenceEqual(raster.Pixels), "Embedded image without external source");
            Test(imported.Parts.Single().Sphere!.Zip(new float[] { 3, 4, 0, 5 }).All(p => Math.Abs(p.First - p.Second) < .0001), "Automatic model bounds");
            var mesh = imported.Meshes.Values.Single(x => x.Color != null);
            Test(imported.Meshes.Values.Single(x => x.Color == null).Normal?.Address == 128 && imported.File.Data.AsSpan(mesh.Color!.Offset, 4).SequenceEqual(new byte[] { 255, 255, 255, 128 }), "Normals and FF FF FF 80 use different C080 types");
            var project = Path.Combine(dir.FullName, "project");
            Projects.Dump(imported, project);
            for (int i = 0; i < 2; i++)
            {
                var folder = Directory.CreateDirectory(Path.Combine(project, "Variations", "Var" + i)).FullName;
                new Tex1Tool.Raster(16, 16, Enumerable.Repeat(0xff0000ffu + (uint)(i * 256), 256).ToArray()).Save(Path.Combine(folder, "0.0.png"));
                var values = Surface.From(imported.Materials.Values.First()); values.Shininess = 20 + i;
                File.WriteAllText(Path.Combine(folder, "materials.txt"), System.Text.Json.JsonSerializer.Serialize(new[] { values }));
            }
            foreach (var built in new[] { Fbx.New(Path.Combine(project, "model0.lod0.fbx")), Projects.Build(Path.Combine(project, "model_set.yaml")) })
            {
                var output = Path.Combine(dir.FullName, "saved.gtm1"); File.WriteAllBytes(output, built.File.Data);
                var saved = new Model(File.ReadAllBytes(output));
                var banks = TexturePopup.FromSet(saved, 0, 0).Single().Variations;
                Test(banks.Count == 2 && banks[0].Pixels[0] == 0xff0000ff && banks[1].Pixels[0] == 0xff0001ff && saved.Materials[saved.MaterialBanks[1][0]].Shininess == 20 && saved.Materials[saved.MaterialBanks[2][0]].Shininess == 21, "Both edited palette and material banks survive GTM1 save and reopen");
            }
        }
        finally { dir.Delete(true); }
    }
    static void TestSharing()
    {
        var items = Enumerable.Range(0, 4).Select(i => new Tex1Tool.Source
        {
            Base = new Tex1Tool.Raster(32, 32, Enumerable.Repeat(0xff111111u + (uint)i, 1024).ToArray()),
            Format = Tex1Tool.GS.T4,
            Mips = 2
        }).ToList();
        var initial = Tex1Tool.Builder.Build(items, true).Data;
        var m = Fixture.Create(initial);
        var popup = new TexturePopup(m, 0);
        var body = (StackPanel)((ScrollViewer)popup.Content).Content;
        var list = body.Children.OfType<ListBox>().Single();
        void Click(string caption) => body.Children.OfType<StackPanel>().SelectMany(row => row.Children.OfType<Button>()).Single(b => b.Content.ToString() == caption).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        list.SelectedItems.Clear();
        foreach (int index in new[] { 3, 0, 2 }) list.SelectedItems.Add(list.Items[index]);
        Click("Share BP with selected");
        Test(popup.Items.Select(s => s.ShareWith).SequenceEqual(new int?[] { null, null, 0, 0 }), "Ctrl selection groups 0, 2 and 3 without touching 1");
        var smaller = Tex1Tool.Builder.Build(popup.Items, true).Data;
        var replaced = TexturePopup.Replace(m, 0, 0, smaller);
        var reopened = TexturePopup.FromSet(replaced, 0, 0);
        Test(smaller.Length < initial.Length && replaced.File.Data.Length == 4096 + smaller.Length && replaced.TextureBanks[1][0] == 4096 &&
            reopened.Select(s => s.ShareWith).SequenceEqual(new int?[] { null, null, 0, 0 }) && reopened.Zip(items).All(p => p.First.Base.Pixels.SequenceEqual(p.Second.Base.Pixels) && p.First.Mips == 2),
            "Selected bitmap and mips shared with distinct palettes, stable slot and smaller file");
        list.SelectedItems.Clear(); list.SelectedItems.Add(list.Items[0]); Click("Unshare BP");
        Test(popup.Items.Select(s => s.ShareWith).SequenceEqual(new int?[] { null, null, null, 2 }), "Detaching leader preserves remaining group");
        Click("Remove");
        Test(popup.Items.Select(s => s.ShareWith).SequenceEqual(new int?[] { null, null, 1 }), "Removal reindexes BP groups");
        var dir = Directory.CreateTempSubdirectory("bp-");
        try
        {
            Projects.Dump(replaced, dir.FullName);
            var built = Projects.Build(Path.Combine(dir.FullName, "model_set.yaml"));
            Test(TexturePopup.FromSet(built, 0, 0).Select(s => s.ShareWith).SequenceEqual(new int?[] { null, null, 0, 0 }), "Nonconsecutive BP groups survive dump and rebuild");
        }
        finally { dir.Delete(true); }

        int second = m.File.Data.Length;
        var bytes = new Bin([.. m.File.Data, .. smaller, .. new byte[64]]);
        int table = second + smaller.Length;
        bytes.Half(22, 2); bytes.Pointer(44, table); bytes.Pointer(80, table);
        bytes.Pointer(table, 4096); bytes.Pointer(table + 4, second);
        var two = new Model(bytes.Data);
        var edited = TexturePopup.Replace(two, 0, 0, smaller);
        Test(edited.TextureTables[0] == table + smaller.Length - initial.Length && edited.TextureBanks[1][1] == 4096 + smaller.Length &&
            edited.Texture(edited.TextureBanks[0][1]).SequenceEqual(smaller), "Resize shifts the next Tex1 and aliased pointer tables");
        for (int i = 0; i < 4; i++) edited = TexturePopup.Replace(edited, 0, 0, smaller);
        Test(TexturePopup.Replace(edited, 0, 0, initial).File.Data.SequenceEqual(bytes.Data), "Repeated replacements and growth restore exact original file");
        var animated = new Model(File.ReadAllBytes("Examples/Animated.gtm1"));
        var start = animated.TextureBanks[0][0];
        var old = animated.Texture(start);
        var shrunk = TexturePopup.Replace(animated, 0, 0, smaller);
        Test(shrunk.Tracks.Length == animated.Tracks.Length && new Scene(shrunk, new() { Seconds = 1 }).Draws.Count > 0 &&
            TexturePopup.Replace(shrunk, 0, 0, old).File.Data.SequenceEqual(animated.File.Data), "Animation tracks survive editing the preceding Tex1");
    }
    static void TestScene(Model m)
    {
        var s = new Controls(); var scene = new Scene(m, s);
        Test(scene.Draws.Count == 6 && scene.Draws[0].Material == 128 && scene.Draws[0].Tex1 == 4096, "Selectors and shared Tex1");
        s.Lod = 2; s.TextureBank = 1; s.MaterialBank = 1;
        Test(new Scene(m, s).Draws is [{ Shape: 1, Material: 208, Tex1: 4096 }], "Geometry clamp and alternative material bank");
        s.Seconds = 1;
        Test(new Scene(m, s).Draws[0].Matrix != scene.Draws[0].Matrix && m.File.F(386) == 0, "Animated matrix and unmodified source");
        s.Brake = 1; s.Morphs[6] = .75f; s.Lean = -15; s.Hold = 30; s.Previous = 4; s.Emotion = 10; s.Face = 10;
        Test(s.Switch(0) == (1, null) && Enumerable.Range(1, 5).All(i => s.Switch(i) == (0, .5f)) && s.Switch(6) == (0, .75f), "Brake, four wheels, steer and wing");
        Test(s.Switch(7) == (0, .75f) && s.Switch(8) == (1, .5f) && s.Switch(9) == (10, null) && s.Switch(10) == (10, null), "Pod lean, blend, state and face");
        s.Lean = 0; s.Hold = 0; s.Seconds = .2; s.Face = -1;
        Test(s.Switch(7) == (1, 1f) && s.Switch(8) == (3, 1f) && s.Switch(10) == (-1, null), "Pod bob, current color and fallthrough");
        s.Lod = -1; s.TextureBank = -1; s.ProjectedSize = 80;
        Test(s.Level(false) == 1 && s.Level(true) == 4, "Independent projected LOD thresholds");
        byte[] morphBytes = (byte[])m.File.Data.Clone();
        var program = new Bin(morphBytes);
        program.Pointer(64, 520);
        program.Byte(520, 6); program.Half(521, 6); program.Byte(523, 1); program.Half(524, 2);
        program.Byte(526, 53); program.Half(529, 2);
        var morphModel = new Model(morphBytes);
        Test(new Scene(morphModel, s).Draws is [{ Shape: 1, Weight: .5f }], "Wing callback drives draw morph");
        s.Morphs[6] = 1;
        Test(new Scene(morphModel, s).Draws is [{ Shape: 1, Weight: 1 }], "Morph endpoint");
        program.Byte(520, 14); program.Byte(521, 2); program.Byte(522, 17);
        program.Vector(523, [.5f, .25f, 0], 3);
        program.Byte(535, 4); program.Byte(536, 0);
        var transformed = new Scene(new Model(morphBytes), s).Draws.First();
        Test(transformed.Matrix.IsIdentity && transformed.TextureMatrix.M41 == .5f, "Texture matrix independent of modelview");
        var v = new Viewer(m);
        var first = v.Texture(4096, 0, new() { Face = 1 })!;
        var second = v.Texture(4096, 0, new() { Face = 10 })!;
        Test(!first.Pixels.SequenceEqual(second.Pixels), "Face selector changes rendered CLUT");
        var b = new Bin(new byte[64]); b.Byte(15, 0xAB);
        for (ushort type = 1; type <= 7; type++)
        {
            new Track(0, type, .75f, 2, 5, .75f, 0, [11]).Sample(b, 1);
            Test(type switch { 5 => b.H(11) == 2, 6 => b.F(11) == .5f && b.B(15) == 0xAB && b.H(16) == 3, 7 => b.F(11) == .5f, _ => b.F(11) == 1.5f }, "Track " + type);
        }
        var doc = Manifest.From(m);
        int rotation = Array.FindIndex(doc.Commands, c => c.Op == 0x15);
        doc.Commands[rotation] = doc.Commands[rotation].Alternatives().First();
        Test(new Model(doc.Apply(m).Data).Commands[385].Op == 0x14, "Same-width command replacement");
        doc.Materials[0] = doc.Materials[0] with { Shininess = 12.5f };
        doc.Tracks[0] = doc.Tracks[0] with { Speed = 65 };
        int id = Array.FindIndex(doc.Commands, c => c.Op == 7);
        doc.Commands[id] = doc.Commands[id] with { Targets = doc.Commands[id].Targets.Reverse().ToArray() };
        var rebuilt = new Model(doc.Apply(m).Data);
        Test(rebuilt.File.U(204) == 0x7004c && rebuilt.Tracks[0].Speed == 65 && new Scene(rebuilt, new()).Draws.Count == 1, "Shininess encoding, track speed and LOD rewiring");
        doc.Commands[id] = doc.Commands[id] with { Targets = [1, 2] };
        Reject(() => doc.Apply(m), "Reject branch into header");
    }
    [STAThread]
    static void Main(string[] args)
    {
        if (args is ["--sharing"])
        {
            var testApp = new App(); testApp.InitializeComponent();
            TestSharing(); return;
        }
        if (args is ["--example", var folder])
        {
            Projects.Dump(new Model(File.ReadAllBytes("Examples/Animated.gtm1")), folder);
            args = [Path.Combine(folder, "model_set.yaml")];
        }
        if (args.Length > 0 && args[0].EndsWith(".yaml"))
        {
            var demo = Projects.Build(args[0]);
            Test(demo.Tracks.Length == 2 && demo.Meshes.Values.Any(g => g.End.Length > 0), "Example animated project");
            return;
        }
        if (args.Length > 0)
        {
            var sample = new Model(File.ReadAllBytes(args[0]));
            Console.WriteLine($"Sample shapes {sample.Shapes.Count}, warnings {sample.Warnings.Count}");
            var dir = Directory.CreateTempSubdirectory();
            try
            {
                Projects.Dump(sample, dir.FullName);
                var imported = Fbx.New(Path.Combine(dir.FullName, "model0.lod0.fbx"));
                Test(imported.MaterialBanks.Length >= sample.MaterialBanks.Length && imported.Textures.Any(), "Car FBX import with material and texture banks");
                Corners(sample, Path.Combine(dir.FullName, "model0.lod0.fbx"), 0);
                var reimport = Projects.Build(Path.Combine(dir.FullName, "model_set.yaml"));
                foreach (int brake in new[] { 0, 1 })
                {
                    var control = new Controls { Brake = brake };
                    Test(new Scene(sample, control).Draws.Select(d => d.Shape).Distinct().SequenceEqual(new Scene(reimport, control).Draws.Select(d => d.Shape).Distinct()), "Brake arm " + brake);
                }
                Test(sample.ShapeOffsets.Select((p, id) => sample.Shapes[p].Primitives == reimport.Shapes[reimport.ShapeOffsets[id]].Packets.Sum(packet => reimport.Meshes[packet.Data].Indices.Length / 3)).All(x => x), "Sample FBX reimport matches each shape's primitive count");
            }
            finally { dir.Delete(true); }
            return;
        }
        TestFbxImages();
        var env = new Model(File.ReadAllBytes("Checks/environment.gtm1"));
        Test(env.Meshes.Count == 9 && env.Meshes.Values.Sum(g => g.Vertices.Length) == 440 && env.Meshes.Values.Sum(g => g.Indices.Length) == 1200, "Embedded environment mesh · 440 vertices / 400 triangles");
        Test(new Scene(env, new()).Draws.Count == 9 && new Scene(env, new() { SkipCull = true }).Draws.Count == 0, "Both cull branches");
        RoundTrip(env, false);
        var m = Fixture.Create(File.ReadAllBytes("../Tex1Tool/Examples/Signal.img"));
        TestScene(m);
        var extra = (byte[])m.File.Data.Clone();
        var slotModel = new Bin(extra);
        slotModel.Half(22, 2); slotModel.Pointer(44, 256); slotModel.Pointer(80, 256); slotModel.Pointer(260, 4096); slotModel.Byte(391, 1);
        var withSlots = new Model(extra);
        Test(new Scene(withSlots, new() { Shape = 0 }).Draws[0].Tex1 == 4096 && new Scene(withSlots, new() { Shape = 1 }).Draws[0].Tex1 == 4096, "Solo active and inactive LOD texture slot");
        var glass = new Model((byte[])m.File.Data.Clone());
        var props = Manifest.From(glass); props.Materials[0].Diffuse[3] = .35f;
        glass.File.Float(128 + 28, .35f);
        var view = new Viewer(glass) { NoTextures = true, Yaw = 0, Pitch = 0 }; var scene = new Scene(glass, new() { Shape = 1 });
        view.Fit(scene);
        int Pixel()
        {
            var image = view.Render(scene, new(), 200, 200);
            int[] dest = new int[1]; image.CopyPixels(new Int32Rect(100, 100, 1, 1), dest, 4, 0); return dest[0];
        }
        int solid = Pixel(); view.PreviewTag = glass.Meshes[1024].Tag! with { ABE = true };
        Test(solid != Pixel(), "Live ABE blends translucent material");
        var source = TexturePopup.FromSet(m, 0, 0);
        var updated = TexturePopup.Replace(m, 0, 0, Tex1Tool.Builder.Build(source, false, explicitBanks: true).Data);
        Test(new Tex1Tool.TextureSet(updated.Texture(updated.TextureBanks[0][0])).Channels.Count == 27 && source[2].ShareWith != null, "Texture editor keeps shared BP and animation IDs");
        Task.Run(() => RoundTrip(m, true)).GetAwaiter().GetResult();
        Directory.CreateDirectory("Examples");
        File.WriteAllBytes("Examples/Display.gtm1", m.File.Data);
        var app = new App(); app.InitializeComponent();
        TestSharing();
        var window = new MainWindow(); window.ShowModel(m, "Display.gtm1");
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(1280, 772)); root.Arrange(new Rect(0, 0, 1280, 772)); root.UpdateLayout();
        var section = (ComboBox)window.FindName("Section");
        Test(section.Items.Count == 8 && ((ListBox)window.FindName("Rows")).Items.Cast<object>().Select(r => r.ToString()).SequenceEqual(RenderScript.Dump(m, m.Parts[0].Entry, 0)), "Model commands UI matches YAML sequence");
        for (int i = 0; i < section.Items.Count; i++) section.SelectedIndex = i;
        Test(((TextBlock)window.FindName("LiveTrace")).Text.Contains("Switch"), "Live branch trace");
        section.SelectedIndex = 1; ((ListBox)window.FindName("Rows")).SelectedIndex = 1;
        root.UpdateLayout();
        Test(((WrapPanel)window.FindName("Flags")).Children.Count == 10 && ((Image)window.FindName("Screen")).Source != null, "WPF viewer and GIF inspector");
        var image = new RenderTargetBitmap(1280, 772, 96, 96, PixelFormats.Pbgra32); image.Render(root);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create("Examples/Preview.png"); encoder.Save(file);
        var popup = new TexturePopup(m, 0);
        Test(popup.Items.Count == 3, "Texture popup initialized");
        var controls = ((StackPanel)((ScrollViewer)popup.Content).Content).Children.OfType<StackPanel>().SelectMany(p => p.Children.OfType<Control>()).ToArray();
        var combo = controls.OfType<ComboBox>().Single(c => c.Items.Contains("PSMT4"));
        var first = popup.Items[0];
        combo.SelectedIndex = first.Format == Tex1Tool.GS.T4 ? 0 : 1;
        var change = controls.OfType<Button>().Single(b => b.Content.ToString() == "Set format");
        change.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Test(popup.Items[0].Format != first.Format && popup.Items[0].Base == first.Base && popup.Items[0].Variations.Count == first.Variations.Count && popup.Items[0].Clips.Count == first.Clips.Count, "Change texture format without reloading PNG or losing banks");
        var panel = (WrapPanel)window.FindName("Flags");
        var fog = (CheckBox)panel.Children[0]; fog.IsChecked = true; fog.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        var apply = (Button)window.FindName("Apply");
        Test(apply.IsEnabled && !section.IsEnabled, "UI stages GIF edit");
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Test(section.IsEnabled && ((CheckBox)panel.Children[0]).IsChecked == true && m.Meshes[1024].Tag?.FGE == false, "UI applies and rereads FGE without modifying original");
        section.SelectedIndex = 1;
        ((ListBox)window.FindName("Rows")).SelectedIndex = 2;
        Test(((CheckBox)panel.Children[0]).IsChecked == false, "Other packet unchanged");
        ((ListBox)window.FindName("Rows")).SelectedIndex = 0;
        var alpha = (CheckBox)panel.Children[2]; alpha.IsChecked = true; alpha.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        ((ListBox)window.FindName("Rows")).SelectedIndex = 6;
        Test(((CheckBox)panel.Children[2]).IsChecked == true, "Shape-wide live flag edit");
    }
}
