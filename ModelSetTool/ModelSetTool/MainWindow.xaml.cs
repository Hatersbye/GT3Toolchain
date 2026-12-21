using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
namespace ModelSetTool;

public partial class MainWindow : Window
{
    Model model = null!;
    Viewer viewer = null!;
    Controls settings = new();
    Scene? scene;
    Manifest doc = null!;
    string filename = "model.gtm1";
    bool loading = true, dirty, pan;
    Point? drag;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly Stopwatch watch = new();
    record Row(string Name, string Detail, object Value, Action<string>? Edit, int Shape = -1, int PC = -1)
    {
        public override string ToString() => Name;
    }
    readonly List<Row> entries = [];
    Row? current;
    public MainWindow()
    {
        InitializeComponent();
        Section.ItemsSource = new[] { "Model commands", "Shapes  /  GIF tags", "Parts  /  bounds", "Materials", "Animation tracks", "Texture sets  /  LODs", "Diagnostics", "Live command trace" };
        Section.SelectedIndex = 0;
        timer.Tick += (_, _) => { double elapsed = watch.Elapsed.TotalSeconds; watch.Restart(); Time.Value = (Time.Value + elapsed) % Time.Maximum; };
        Closing += (_, e) => e.Cancel = !CanLeave();
        Closed += (_, _) => Stop();
        Loaded += (_, _) => { if (Environment.GetCommandLineArgs().ElementAtOrDefault(1) is string p && File.Exists(p)) Open(p); };
    }
    bool CanLeave() => !dirty && !Apply.IsEnabled || model == null ||
        MessageBox.Show(this, "Discard unsaved edits?", "Model Set Tool", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    void Error(Exception e)
    {
        Stop(); Status.Text = e.Message; MessageBox.Show(this, e.Message, "Model Set Tool", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    async Task Work(string message, Func<Task> action)
    {
        Stop(); IsEnabled = false; Status.Text = message; Cursor = Cursors.Wait;
        try { await action(); }
        catch (Exception e) { Error(e); }
        finally { IsEnabled = true; Cursor = null; }
    }
    void OpenClick(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "GTM1 models|*.gtm1;*.mdl;*.bin;*.model|All files|*.*", FilterIndex = 2 };
        if (d.ShowDialog(this) == true) Open(d.FileName);
    }
    async void Open(string path)
    {
        if (Path.GetExtension(path).Equals(".fbx", StringComparison.OrdinalIgnoreCase)) { ImportFbx(path); return; }
        if (!CanLeave()) return;
        await Work("Reading model set…", async () => ShowModel(await Task.Run(() => new Model(File.ReadAllBytes(path))), path));
    }
    void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } paths) Open(paths[0]);
    }
    void SaveClick(object sender, RoutedEventArgs e)
    {
        var d = new SaveFileDialog { FileName = Path.GetFileNameWithoutExtension(filename) + "_edited.gtm1", Filter = "GTM1 model|*.gtm1|All files|*.*" };
        if (d.ShowDialog(this) != true) return;
        try { Tex1Tool.Project.Save(d.FileName, model.File.Data); dirty = false; Title = "Model Set Tool"; Status.Text = "Saved " + d.FileName; }
        catch (Exception ex) { Error(ex); }
    }
    async void DumpClick(object sender, RoutedEventArgs e)
    {
        var d = new OpenFolderDialog { Title = "Select an empty project folder" };
        if (d.ShowDialog(this) == true) await Work("Exporting model FBXs, YAML and textures…", async () =>
        {
            await Task.Run(() => Projects.Dump(model, d.FolderName)); Status.Text = "Dumped " + Path.Combine(d.FolderName, "model_set.yaml");
        });
    }
    async void BuildClick(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Title = "Select a model project", Filter = "Model project|model_set.yaml|Legacy packet project|gtm1.json" };
        if (d.ShowDialog(this) != true || !CanLeave()) return;
        var save = new SaveFileDialog { FileName = "rebuilt.gtm1", Filter = "GTM1 model|*.gtm1|All files|*.*" };
        if (save.ShowDialog(this) != true) return;
        await Work("Rebuilding model and nested textures…", async () =>
        {
            var result = await Task.Run(() => Projects.Build(d.FileName));
            Tex1Tool.Project.Save(save.FileName, result.File.Data); ShowModel(result, save.FileName); Status.Text = "Rebuilt and opened " + save.FileName;
        });
    }
    public void ShowModel(Model value, string name)
    {
        loading = true; dirty = false; filename = name; Title = "Model Set Tool"; settings = new(); Time.Value = 0; TimeLabel.Text = "0.00 s";
        SetData(value);
        PartBox.ItemsSource = Enumerable.Range(0, model.Parts.Length).Select(i => $"Model {i:D3}");
        PartBox.SelectedIndex = Array.FindIndex(model.Parts, p => p.Entry != 0);
        settings.Part = PartBox.SelectedIndex;
        int levels = Math.Max(3, model.Commands.Values.Where(c => c.Op == 7).Select(c => c.Targets.Length).DefaultIfEmpty().Max());
        LodBox.ItemsSource = new[] { "Auto" }.Concat(Enumerable.Range(0, levels).Select(i => $"LOD {i}"));
        LodBox.SelectedIndex = 1;
        TexBox.ItemsSource = new[] { "Auto", "Base" }.Concat(Enumerable.Range(0, model.TextureBanks.Length - 1).Select(i => $"LOD {i}"));
        TexBox.SelectedIndex = 1;
        MatBox.ItemsSource = new[] { "Base" }.Concat(Enumerable.Range(0, Math.Max(model.MaterialBanks.Length - 1, model.Textures.Select(p => model.File.VariationCount(p)).DefaultIfEmpty().Max())).Select(i => $"Var{i}"));
        MatBox.SelectedIndex = 0;
        Section.SelectedIndex = 0; Workspace.IsEnabled = true;
        loading = false;
        Populate(0); Redraw(true);
    }
    void SetData(Model value)
    {
        model = value; doc = Manifest.From(value); viewer = new(model);
        Subtitle.Text = $"{Path.GetFileName(filename)}    /    Parts {model.Parts.Length}    ·    Shapes {model.ShapeOffsets.Length}    ·    Tex1 {model.Textures.Count()}    ·    Tracks {model.Tracks.Length}";
    }
    void SectionChange(object sender, SelectionChangedEventArgs e) { if (!loading) Populate(0); }
    void Populate(int selected)
    {
        loading = true;
        bool inputs = Section.SelectedIndex == 7;
        LiveTrace.Visibility = Section.SelectedIndex == 7 ? Visibility.Visible : Visibility.Collapsed;
        Simulation.Visibility = inputs ? Visibility.Visible : Visibility.Collapsed;
        Simulation.ScrollToTop();
        Inspector.Visibility = inputs ? Visibility.Collapsed : Visibility.Visible;
        Rows.ItemsSource = null; entries.Clear();
        void Add<T>(string name, string detail, T[] items, int index, int shape = -1, int pc = -1) where T : class
        {
            entries.Add(new(name, detail, items[index], json => items[index] = JsonSerializer.Deserialize<T>(json, Manifest.Json) ?? throw new InvalidDataException("Expected an object."), shape, pc));
        }
        switch (Section.SelectedIndex)
        {
            case 0:
                try
                {
                    List<int> pcs = [];
                    var lines = RenderScript.Dump(model, model.Parts.ElementAtOrDefault(settings.Part)?.Entry ?? 0, settings.Level(false), pcs);
                    var byAddress = doc.Commands.Select((c, i) => (c.Offset, i)).ToDictionary(t => t.Offset, t => t.i);
                    for (int i = 0; i < lines.Count; i++)
                    {
                        int pc = pcs[i];
                        var c = model.Commands[pc];
                        Add(lines[i], c.Name, doc.Commands, byAddress[pc], c.Op is 4 or 5 or 53 ? (int)c.Args[0] : -1, pc);
                    }
                }
                catch (InvalidDataException ex) { entries.Add(new(ex.Message, "Render sequence", new { ex.Message }, null)); }
                break;
            case 1:
                var tags = doc.Tags.Select((t, i) => (t.Offset, i)).ToDictionary(t => t.Offset, t => t.i);
                for (int i = 0; i < doc.Shapes.Length; i++)
                {
                    var shape = doc.Shapes[i]; int id = Array.IndexOf(model.ShapeOffsets, shape.Offset);
                    Add($"Shape {id:D3}    ·    {shape.Vertices} vertices    /    {shape.Primitives} primitives", ModeLabel(shape), doc.Shapes, i, id);
                    for (int j = 0; j < shape.Packets.Length; j++)
                    {
                        var packet = shape.Packets[j]; var g = model.Meshes[packet.Data];
                        string label = $"     {id:D3}.{j:D2}    ·    {packet.Qwc} QW    ·    Tex {packet.Texture}    Mat {packet.Material}";
                        if (g.Tag != null) Add(label, $"Shape {id}   /   Packet {j}    ·    GIF at 0x{g.Tag.Offset:X}", doc.Tags, tags[g.Tag.Offset], id);
                        else entries.Add(new(label, "Raw VIF packet", g.Streams, null, id));
                    }
                }
                break;
            case 2:
                for (int i = 0; i < doc.Parts.Length; i++) Add($"Part {i:D3}    ·    0x{doc.Parts[i].Entry:X}", "Entry address and bounding sphere  ·  X, Y, Z, radius", doc.Parts, i);
                break;
            case 3:
                for (int bank = 0; bank < doc.MaterialBanks.Length; bank++) for (int j = 0; j < doc.MaterialBanks[bank].Length; j++)
                    {
                        int p = doc.MaterialBanks[bank][j];
                        Add($"{(bank == 0 ? "Base" : $"Var{bank - 1}")}   /   Material {j + 1:D3}    ·    0x{p:X}", "RGBA vectors   /   Shininess 0–128", doc.Materials, Array.FindIndex(doc.Materials, x => x.Offset == p));
                    }
                break;
            case 4:
                for (int i = 0; i < doc.Tracks.Length; i++)
                {
                    var t = doc.Tracks[i];
                    Add($"Track {i:D3}    ·    Type {t.Type}    ·    {t.Targets.Length} targets", t.Type switch { 5 => "Frame   /   upper bound excluded", 6 => "Blend   /   float + frame at target + 5", 7 => "Cycle   /   0 to 1", _ => "Angle   /   degrees" }, doc.Tracks, i);
                }
                break;
            case 5:
                for (int i = 0; i < doc.TextureBanks.Length; i++)
                {
                    var table = doc.TextureBanks[i];
                    Add($"{(i == 0 ? "Base" : $"LOD {i - 1}")}    ·    {table.Length} slots", "Tex1 offsets by slot   /   0 leaves the slot empty", doc.TextureBanks, i);
                    for (int j = 0; j < table.Length; j++)
                    {
                        int p = table[j]; if (p == 0) continue;
                        var b = model.File;
                        entries.Add(new($"     Slot {j}   ·   0x{p:X}   ·   {b.H(p + 20)} textures", "PNG editing via Dump project", new { Offset = p, Folder = "Textures", BaseFile = $"{j}.0.png", Size = b.U(p + 12), Textures = b.H(p + 20), Transfers = b.H(p + 22) }, null));
                    }
                }
                break;
            case 6: entries.Add(new($"Diagnostics    ·    {model.Warnings.Count} warnings", "Packet decoder", new { model.Warnings, Streams = model.Meshes.Values.Select(g => new { g.Data, g.Streams }) }, null)); break;
        }
        Rows.ItemsSource = entries; Rows.SelectedIndex = Math.Min(entries.Count - 1, selected);
        if (Rows.SelectedItem != null) Rows.ScrollIntoView(Rows.SelectedItem);
        loading = false; SelectRow();
    }
    void RowChange(object sender, SelectionChangedEventArgs e) { if (!loading) SelectRow(); }
    void SelectRow()
    {
        loading = true;
        current = Rows.SelectedItem as Row;
        Flags.Children.Clear();
        Heading.Text = current?.Detail ?? "No records";
        Editor.IsReadOnly = current?.Edit == null;
        Editor.Text = current == null ? "" : Manifest.Format(current.Value);
        Editor.ScrollToHome();
        if (current?.Value is Command c && c.Alternatives() is { Length: > 0 } choices)
        {
            var options = new ComboBox { ItemsSource = choices, DisplayMemberPath = "Name", SelectedIndex = Array.FindIndex(choices, x => x.Op == c.Op), MinWidth = 180 };
            options.SelectionChanged += (_, _) =>
            {
                try
                {
                    if (options.SelectedItem is not Command selected) return;
                    var node = JsonNode.Parse(Editor.Text)!.AsObject();
                    node["Op"] = selected.Op; node["Name"] = selected.Name;
                    Editor.Text = node.ToJsonString(Manifest.Json);
                }
                catch (Exception e) { Error(e); }
            };
            Flags.Children.Add(options);
        }
        if (current?.Value is Command { Op: 6 } callback) PreviewSwitch(callback);
        if (current?.Value is Shape selected)
        {
            var packets = selected.Packets.Select(packet => model.Meshes[packet.Data]).Where(g => g.Tag != null).DistinctBy(g => g.Data).ToList();
            foreach (string field in new[] { "FGE", "TME", "ABE", "AA1", "IIP", "FST", "CTXT", "FIX" })
            {
                var values = packets.Select(g => (bool)typeof(GifTag).GetProperty(field)!.GetValue(g.Tag)!).Distinct().ToArray();
                if (values.Length == 0) continue;
                var flag = new CheckBox { Content = field, IsChecked = values.Length == 1 ? values[0] : null, ToolTip = "Set " + field + " for every packet of this shape" };
                flag.Click += (_, _) =>
                {
                    foreach (var g in packets)
                    {
                        var tag = viewer.ShapePreview.GetValueOrDefault(g.Data) ?? g.Tag!;
                        var node = JsonSerializer.SerializeToNode(tag)!;
                        node[field] = flag.IsChecked == true;
                        viewer.ShapePreview[g.Data] = node.Deserialize<GifTag>()!;
                    }
                    Pending(true); Redraw();
                };
                Flags.Children.Add(flag);
            }
        }
        if (current?.Value is GifTag tag)
        {
            foreach (var key in new[] { "FGE", "TME", "ABE", "AA1", "IIP", "FST", "CTXT", "FIX", "Pre", "Eop" })
            {
                var box = new CheckBox { Content = key, IsChecked = (bool)typeof(GifTag).GetProperty(key)!.GetValue(tag)! };
                box.Click += (_, _) =>
                {
                    try { var node = JsonNode.Parse(Editor.Text)!; node[key] = box.IsChecked == true; Editor.Text = node.ToJsonString(Manifest.Json); }
                    catch (Exception e) { Error(e); }
                };
                Flags.Children.Add(box);
            }
        }
        loading = false; Pending(false); Mark();
        if (settings.Shape >= 0 && current is { Shape: >= 0 } && current.Shape != settings.Shape) { settings.Shape = current.Shape; Redraw(true); }
    }
    void EditChange(object sender, TextChangedEventArgs e)
    {
        if (loading) return;
        Pending(true);
        if (current?.Value is GifTag)
        {
            try
            {
                var node = JsonNode.Parse(Editor.Text);
                viewer.PreviewTag = node?.Deserialize<GifTag>(Manifest.Json);
                Redraw();
                foreach (CheckBox box in Flags.Children)
                    if (node?[(string)box.Content] is JsonValue value && value.TryGetValue<bool>(out bool flag)) box.IsChecked = flag;
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException) { }
        }
    }
    void Pending(bool changed)
    {
        Config.IsEnabled = Rows.IsEnabled = Section.IsEnabled = Save.IsEnabled = Dump.IsEnabled = !changed;
        Apply.IsEnabled = Discard.IsEnabled = changed;
    }
    void DiscardClick(object sender, RoutedEventArgs e) { viewer.PreviewTag = null; viewer.ShapePreview.Clear(); doc = Manifest.From(model); Populate(Rows.SelectedIndex); Redraw(); }
    void ApplyClick(object sender, RoutedEventArgs e)
    {
        try
        {

            // The selected row updates its captured array. Repopulate after a rejected edit via Revert.
            current!.Edit!(Editor.Text);
            foreach (var tag in viewer.ShapePreview.Values)
                doc.Tags[Array.FindIndex(doc.Tags, t => t.Offset == tag.Offset)] = tag;
            var result = new Model(doc.Apply(model).Data);
            var old = viewer; SetData(result);
            viewer.Yaw = old.Yaw; viewer.Pitch = old.Pitch; viewer.PanX = old.PanX; viewer.PanY = old.PanY;
            viewer.Zoom = old.Zoom; viewer.Radius = old.Radius; viewer.Center = old.Center;
            dirty = true; Title = "Model Set Tool   •   Unsaved edits";
            Populate(Rows.SelectedIndex); Redraw();
        }
        catch (Exception ex) { Error(ex); }
    }
    void Mark()
    {
        if (Section.SelectedIndex == 7 && scene != null)
            LiveTrace.Text = string.Join(Environment.NewLine, scene.Trace.Select(kv =>
            {
                var cmd = scene.Executed[kv.Key];
                var values = cmd.Floats.Length is > 0 and <= 4 && kv.Value == "●" ? string.Join(" ", cmd.Floats.Select(x => x.ToString("G4"))) : string.Join(" ", cmd.Args);
                return $"{kv.Key:X6}   {cmd.Name,-17} {kv.Value}   {values}";
            }));
        if (current is { PC: >= 0 }) Heading.Text = current.Detail + "    ·    " + (scene?.Trace.GetValueOrDefault(current.PC) ?? "inactive");
        Solo.Content = settings.Shape < 0 ? "Solo shape" : "Return to part";
        Solo.IsEnabled = settings.Shape >= 0 || current is { Shape: >= 0 };
    }
    void Redraw(bool fit = false)
    {
        if (loading || model == null) return;
        try
        {
            scene = new(model, settings);
            if (fit) viewer.Fit(scene);
            Mark();
            viewer.Wire = Edges.IsChecked == true; viewer.Flat = Flat.IsChecked == true; viewer.NoTextures = Plain.IsChecked == true;
            int w = Math.Max(2, (int)CanvasArea.ActualWidth), h = Math.Max(2, (int)CanvasArea.ActualHeight);
            Screen.Source = viewer.Render(scene, settings, w, h);
            Empty.Visibility = viewer.Triangles == 0 ? Visibility.Visible : Visibility.Collapsed; Empty.Text = "No visible triangles in this selection";
            SceneTitle.Text = settings.Shape >= 0 ? $"SHAPE   /   {settings.Shape:D3}" : $"MODEL   /   {settings.Part:D3}";
            Stats.Text = $"{viewer.Triangles:N0} triangles    ·    {scene.Draws.Count} packets    ·    {scene.Trace.Count} commands";
            Status.Text = viewer.Warning ?? scene.Notes.FirstOrDefault() ?? model.Warnings.FirstOrDefault() ?? $"{model.File.Data.Length:N0} bytes    /    {model.Commands.Count} commands    ·    {model.Materials.Count} materials    ·    {model.Meshes.Count} VIF packets";
        }
        catch (Exception ex) { Stop(); Status.Text = ex.Message; Screen.Source = null; Empty.Text = "Preview unavailable"; Empty.Visibility = Visibility.Visible; }
    }
    void ViewChange(object sender, SelectionChangedEventArgs e)
    {
        if (loading) return;
        settings.Part = PartBox.SelectedIndex; settings.Lod = LodBox.SelectedIndex - 1;
        settings.TextureBank = TexBox.SelectedIndex - 1; settings.MaterialBank = model.MaterialBanks.ElementAtOrDefault(MatBox.SelectedIndex) is { Length: > 0 } ? MatBox.SelectedIndex : 0;
        settings.Variation = MatBox.SelectedIndex - 1;
        if (Section.SelectedIndex == 0 && (sender == PartBox || sender == LodBox)) Populate(0);
        if (sender == PartBox) settings.Shape = -1;
        Redraw(sender == PartBox || sender == LodBox);
    }
    void SoloClick(object sender, RoutedEventArgs e) { settings.Shape = settings.Shape < 0 ? current!.Shape : -1; Redraw(true); }
    void DisplayChange(object sender, RoutedEventArgs e) => Redraw();
    void Fit(object sender, RoutedEventArgs e) => Redraw(true);
    void Front(object sender, RoutedEventArgs e) { viewer.Yaw = viewer.Pitch = 0; Redraw(true); }
    void Side(object sender, RoutedEventArgs e) { viewer.Yaw = MathF.PI / 2; viewer.Pitch = 0; Redraw(true); }
    void Resize(object sender, SizeChangedEventArgs e) => Redraw();
    void StartDrag(object sender, MouseButtonEventArgs e)
    {
        drag = e.GetPosition(CanvasArea); pan = e.ChangedButton != MouseButton.Left; CanvasArea.CaptureMouse();
    }
    void EndDrag(object sender, MouseButtonEventArgs e) { drag = null; CanvasArea.ReleaseMouseCapture(); }
    void MoveDrag(object sender, MouseEventArgs e)
    {
        if (drag == null || !CanvasArea.IsMouseCaptured) return;
        var currentPos = e.GetPosition(CanvasArea); var delta = currentPos - drag.Value; drag = currentPos;
        if (pan) { viewer.PanX += (float)(delta.X / CanvasArea.ActualWidth); viewer.PanY += (float)(delta.Y / CanvasArea.ActualHeight); }
        else { viewer.Yaw += (float)delta.X * .009f; viewer.Pitch += (float)delta.Y * .009f; }
        Redraw();
    }
    void Wheel(object sender, MouseWheelEventArgs e) { viewer.Zoom = Math.Clamp(viewer.Zoom * MathF.Pow(1.12f, e.Delta / 120f), .02f, 100); Redraw(); }
    void Stop() { timer.Stop(); watch.Stop(); Play.Content = "Play"; }
    void PlayClick(object sender, RoutedEventArgs e)
    {
        if (timer.IsEnabled) Stop(); else { watch.Restart(); timer.Start(); Play.Content = "Pause"; }
    }
    void Seek(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (loading) return;
        settings.Seconds = Time.Value; TimeLabel.Text = $"{Time.Value:0.00} s"; Redraw();
    }
    void Rewind(object sender, RoutedEventArgs e) { Stop(); Time.Value = 0; }
}
