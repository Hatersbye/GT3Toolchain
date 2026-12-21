using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using ModelSetTool;
namespace CarFileTool;

public partial class MainWindow : Window
{
    readonly string?[] paths = new string?[4];
    readonly TextBlock[] labels = new TextBlock[4];
    static readonly string[] titles = ["Car Info  ·  JSON", "Car model  ·  GTM1", "Tire texture  ·  Tex1", "Wheel model  ·  GTM1"];
    const string JsonFilter = "Car Info|*.json|All files|*.*";
    const string ModelFilter = "Model Set|*.gtm1;*.mdl;*.bin|All files|*.*";
    static readonly string[] filters = [JsonFilter, ModelFilter, "Texture Set|*.tex1;*.img;*.bin|All files|*.*", ModelFilter];
    CarPack? embedded, car;
    string? source;
    string title = "New car";
    Viewer? viewer;
    bool updating;
    Point? drag;
    public MainWindow()
    {
        InitializeComponent();
        for (int i = 0; i < 4; i++)
        {
            var row = new DockPanel { Margin = new Thickness(0, 15, 0, 0) };
            int index = i;
            var button = new Button { Content = "Browse…", Padding = new Thickness(10, 7, 10, 7), Margin = new Thickness(8, 0, 0, 0) };
            button.Click += (_, _) => Guard(() => Choose(index));
            DockPanel.SetDock(button, Dock.Right); row.Children.Add(button);
            var group = new StackPanel();
            group.Children.Add(new TextBlock { Text = titles[i], FontWeight = FontWeights.SemiBold });
            labels[i] = new() { Style = (Style)FindResource("Caption"), TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 3, 0, 0) };
            group.Children.Add(labels[i]); row.Children.Add(group); Inputs.Children.Add(row);
        }
        Reset();
        Loaded += (_, _) => { if (Environment.GetCommandLineArgs().ElementAtOrDefault(1) is string file) Guard(() => LoadPath(file)); };
    }
    void Guard(Action action)
    {
        try { action(); }
        catch (Exception e) { Status.Text = e.Message; MessageBox.Show(this, e.Message, "Car File Tool", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }
    void Reset()
    {
        Array.Clear(paths); embedded = null; source = null; title = "New car";
        RefreshInputs(); Status.Text = "Open a car, drop a file here or choose the four build inputs.";
    }
    void ResetClick(object sender, RoutedEventArgs e) => Reset();
    void OpenClick(object sender, RoutedEventArgs e) => Guard(() =>
    {
        var d = new OpenFileDialog { Title = "Open car file", Filter = "Car files (including extensionless)|*.*" };
        if (d.ShowDialog(this) == true) LoadPath(d.FileName);
    });
    void Dropped(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files) Guard(() => LoadPath(files[0]));
    }
    void ProjectClick(object sender, RoutedEventArgs e) => Guard(() =>
    {
        var d = new OpenFileDialog { Title = "Open a dumped project", Filter = JsonFilter };
        if (d.ShowDialog(this) == true) LoadPath(d.FileName);
    });
    public void LoadPath(string file)
    {
        file = Path.GetFullPath(file);
        if (Directory.Exists(file)) file = Path.Combine(file, CarPack.Names[0]);
        if (file.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
        {
            var folder = Path.GetDirectoryName(file)!;
            var files = CarPack.Names.Select(name => Path.Combine(folder, name)).ToArray(); files[0] = file;
            var project = CarPack.FromFiles(files[0], files[1], files[2], files[3]);
            source = null; embedded = null; files.CopyTo(paths, 0); title = new DirectoryInfo(folder).Name;
            RefreshInputs(project);
        }
        else
        {
            var opened = CarPack.Read(File.ReadAllBytes(file));
            source = file; embedded = opened; Array.Clear(paths); title = Path.GetFileName(file);
            RefreshInputs(opened);
        }
    }
    void Choose(int index)
    {
        var d = new OpenFileDialog { Title = titles[index], Filter = filters[index] };
        if (d.ShowDialog(this) != true) return;
        paths[index] = d.FileName;
        RefreshInputs();
    }
    bool Ready => embedded != null || paths.All(p => p != null);
    CarInfo ReadInfo() => paths[0] is string json ? CarInfo.Parse(File.ReadAllText(json)) : embedded!.Info;
    CarPack ReadInputs()
    {
        byte[] Input(int i, byte[]? fallback) => paths[i] is string p ? File.ReadAllBytes(p) : fallback ?? throw new InvalidDataException("Choose " + titles[i]);
        return new(ReadInfo(), Input(1, embedded?.Body.File.Data), Input(2, embedded?.Tread.Data), Input(3, embedded?.Wheel.File.Data));
    }
    void RefreshInputs(CarPack? loaded = null)
    {
        for (int i = 0; i < 4; i++)
        {
            labels[i].Text = paths[i] != null ? Path.GetFileName(paths[i]) : embedded == null ? "Choose a file" : $"Embedded   /   {CarPack.Names[i]}";
            labels[i].ToolTip = paths[i] ?? source;
        }
        car = null; viewer = null;
        DumpButton.IsEnabled = BuildButton.IsEnabled = ViewBar.IsEnabled = false;
        InfoButton.IsEnabled = paths[0] != null || embedded != null;
        ReloadButton.IsEnabled = Ready;
        Subtitle.Text = title; SizeLabel.Text = Stats.Text = Label.Text = ""; Screen.Source = null;
        Empty.Text = "Open a car or choose the four inputs\nto preview a build.";
        InfoSummary.Text = "Camera mounts, lamps, brake settings and tire IDs.";
        if (!Ready) { Status.Text = $"{paths.Count(p => p != null)} of 4 files selected"; return; }
        var current = loaded ?? ReadInputs();
        var info = current.Info;
        var output = current.Build();
        car = current;
        SizeLabel.Text = $"Build size    {output.Length:N0} bytes";
        if (output.Length >= 0xA8000) SizeLabel.Text += "\nAt or above the GT3 race car arena size.";
        InfoSummary.Text = $"Cameras   {info.CameraMounts.Length}      Lamps   {info.DirectionalLampsA.Length + info.NonDirectionalLampsB.Length + info.SwitchedLampsC.Length}      Sparks   {info.SparkPoints.Length}\nTread ×{info.Tire.Repeats}    ·    Wheel flags 0x{info.Wheel.Flags:X}";
        DumpButton.IsEnabled = BuildButton.IsEnabled = ViewBar.IsEnabled = true;
        Status.Text = "Ready. Build rereads all selected files from disk.";
        SetupView();
    }
    void ReloadClick(object sender, RoutedEventArgs e) => Guard(() => RefreshInputs());
    void DumpClick(object sender, RoutedEventArgs e) => Guard(() =>
    {
        var d = new OpenFolderDialog { Title = "Dump to an empty folder" };
        if (d.ShowDialog(this) != true) return;
        var inputs = ReadInputs();
        inputs.Dump(d.FolderName, Wrappers.IsChecked == true);
        LoadPath(d.FolderName);
        Status.Text = "Dumped and opened " + d.FolderName;
    });
    void BuildClick(object sender, RoutedEventArgs e) => Guard(() =>
    {
        RefreshInputs();
        var d = new SaveFileDialog { FileName = Path.GetFileNameWithoutExtension(title) + "_rebuilt.bin", Filter = "Car file|*.bin|All files|*.*" };
        if (d.ShowDialog(this) != true) return;
        if (paths.Any(p => StringComparer.OrdinalIgnoreCase.Equals(p, d.FileName))) throw new InvalidDataException("Choose an output separate from the four input files.");
        car!.Save(d.FileName); Status.Text = "Saved " + d.FileName;
    });
    void InfoClick(object sender, RoutedEventArgs e) => Guard(() =>
    {
        var text = new TextBox
        {
            Text = ReadInfo().Json(),
            FontFamily = new FontFamily("Consolas"),
            FontSize = 14,
            AcceptsReturn = true,
            AcceptsTab = true,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Padding = new Thickness(12)
        };
        var dialog = new Window { Title = "Car Info  /  JSON", Owner = this, WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 720, Height = Math.Min(780, SystemParameters.WorkArea.Height - 32) };
        var layout = new DockPanel { Margin = new Thickness(12) };
        var footer = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 10, 0, 0) };
        var save = new Button { Content = "Save JSON and use…", Style = (Style)FindResource("Primary") };
        var cancel = new Button { Content = "Cancel", IsCancel = true, Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(12, 6, 12, 6) };
        footer.Children.Add(save); footer.Children.Add(cancel);
        DockPanel.SetDock(footer, Dock.Bottom); layout.Children.Add(footer); layout.Children.Add(text); dialog.Content = layout;
        save.Click += (_, _) =>
        {
            try
            {
                var edited = CarInfo.Parse(text.Text);
                _ = edited.Encode();
                var file = new SaveFileDialog { FileName = paths[0] ?? CarPack.Names[0], Filter = JsonFilter };
                if (file.ShowDialog(dialog) != true) return;
                if (paths.Skip(1).Append(source).Any(p => StringComparer.OrdinalIgnoreCase.Equals(p, file.FileName)))
                    throw new InvalidDataException("Choose a JSON file separate from the car and its assets.");
                Tex1Tool.Project.Save(file.FileName, System.Text.Encoding.UTF8.GetBytes(edited.Json()));
                paths[0] = file.FileName; dialog.DialogResult = true;
            }
            catch (Exception ex) { MessageBox.Show(dialog, ex.Message, "Car Info"); }
        };
        if (dialog.ShowDialog() == true) RefreshInputs();
    });

    void AssetChange(object sender, SelectionChangedEventArgs e) { if (car != null) SetupView(); }
    void SetupView()
    {
        if (car == null) return;
        updating = true;
        var model = Asset.SelectedIndex == 0 ? car.Body : car.Wheel;
        bool mesh = Asset.SelectedIndex != 2;
        Part.IsEnabled = Lod.IsEnabled = mesh;
        Part.ItemsSource = Enumerable.Range(0, model.Parts.Length).Select(i => $"Model {i}");
        Part.SelectedIndex = Array.FindIndex(model.Parts, p => p.Entry != 0);
        int levels = model.Commands.Values.Where(c => c.Op == 7).Select(c => c.Targets.Length).DefaultIfEmpty(1).Max();
        Lod.ItemsSource = Enumerable.Range(0, Math.Max(1, levels)).Select(i => $"LOD {i}"); Lod.SelectedIndex = 0;
        updating = false;
        viewer = mesh ? new Viewer(model) { Pitch = .22f } : null;
        Draw(true);
    }
    void PartChange(object sender, SelectionChangedEventArgs e) => Draw(true);
    void Resize(object sender, SizeChangedEventArgs e) => Draw(false);
    void FitClick(object sender, RoutedEventArgs e) => Draw(true);
    void Draw(bool fit)
    {
        if (car == null || updating) return;
        try
        {
            Empty.Text = "";
            Label.Text = new[] { "BODY   /   GTM1", "WHEEL   /   GTTW", "TIRE   /   GTTR" }[Asset.SelectedIndex];
            if (viewer == null)
            {
                var t = car.Tread.Textures.First();
                var raster = car.Tread.Render(t, t.Layers[0], 0);
                Screen.Stretch = Stretch.Uniform; Screen.Source = raster.Bitmap();
                Stats.Text = $"{raster.Width} × {raster.Height}   ·   {Tex1Tool.GS.Name(t.Format)}"; return;
            }
            var model = Asset.SelectedIndex == 0 ? car.Body : car.Wheel;
            var control = new Controls { Part = Part.SelectedIndex, Lod = Lod.SelectedIndex, Car = Asset.SelectedIndex == 0 };
            var scene = new Scene(model, control);
            if (fit) viewer.Fit(scene);
            Screen.Stretch = Stretch.Fill;
            Screen.Source = viewer.Render(scene, control, Math.Max(2, (int)CanvasArea.ActualWidth), Math.Max(2, (int)CanvasArea.ActualHeight));
            Stats.Text = $"{viewer.Triangles:N0} triangles   ·   {model.Shapes.Count} shapes";
            if (viewer.Triangles == 0) Empty.Text = "No visible triangles in this view";
        }
        catch (Exception ex) { Screen.Source = null; Stats.Text = ""; Empty.Text = "Preview unavailable\n" + ex.Message; }
    }
    void StartDrag(object sender, MouseButtonEventArgs e) { drag = e.GetPosition(CanvasArea); CanvasArea.CaptureMouse(); }
    void EndDrag(object sender, MouseButtonEventArgs e) { drag = null; CanvasArea.ReleaseMouseCapture(); }
    void DragView(object sender, MouseEventArgs e)
    {
        if (viewer == null || drag == null || !CanvasArea.IsMouseCaptured) return;
        var p = e.GetPosition(CanvasArea); var d = p - drag.Value; drag = p;
        viewer.Yaw += (float)d.X * .01f; viewer.Pitch += (float)d.Y * .01f; Draw(false);
    }
    void Zoom(object sender, MouseWheelEventArgs e)
    {
        if (viewer == null) return;
        viewer.Zoom = Math.Clamp(viewer.Zoom * MathF.Pow(1.12f, e.Delta / 120f), .05f, 40); Draw(false);
    }
}
