using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Tex1Tool;

public partial class MainWindow : Window
{
    TextureSet? set;
    Texture? Current => Textures.SelectedItem as Texture;
    Layer? View => Views.SelectedItem as Layer;
    readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(33) };
    readonly Stopwatch watch = new();
    bool changing, working;
    string? input;
    Raster? display;
    public MainWindow()
    {
        InitializeComponent();
        Zoom.ItemsSource = new[] { "Fit", "100%", "200%", "400%", "800%", "1600%" };
        Zoom.SelectedIndex = 0;
        timer.Tick += (_, _) => { try { Draw(); } catch (Exception e) { Stop(); Error(e); } };
        Closed += (_, _) => timer.Stop();
        Loaded += (_, _) => { var args = Environment.GetCommandLineArgs(); if (args.Length > 1 && File.Exists(args[1])) LoadSet(args[1]); };
    }
    void Error(Exception e)
    {
        Status.Text = "Operation stopped.";
        MessageBox.Show(this, e.Message, "Tex1 Tool", MessageBoxButton.OK, MessageBoxImage.Warning);
    }
    async Task Work(string caption, Func<Task<string>> action)
    {
        if (working) return;
        Stop(); working = true; IsEnabled = false;
        Status.Text = caption; Progress.Visibility = Visibility.Visible;
        try { Status.Text = await action(); }
        catch (Exception e) { Error(e); }
        finally { working = false; IsEnabled = true; Progress.Visibility = Visibility.Collapsed; }
    }
    void Open(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Open an extracted Tex1", Filter = "All files|*.*|Texture sets|*.img;*.tex1;*.bin" };
        if (dialog.ShowDialog(this) == true) LoadSet(dialog.FileName);
    }
    void Shortcut(object sender, KeyEventArgs e)
    {
        if (!working && e.Key == System.Windows.Input.Key.O && Keyboard.Modifiers == ModifierKeys.Control) Open(sender, e);
    }
    void OnDrop(object sender, DragEventArgs e)
    {
        if (!working && e.Data.GetData(DataFormats.FileDrop) is string[] { Length: > 0 } files)
        {
            if (files[0].EndsWith(".json", StringComparison.OrdinalIgnoreCase)) RebuildProject(files[0]);
            else LoadSet(files[0]);
        }
    }
    async void LoadSet(string path) => await Work("Reading texture set…", async () =>
    {
        var doc = await Task.Run(() => new TextureSet(File.ReadAllBytes(path)));
        ShowSet(doc, path);
        return $"{path}    •    {doc.Data.Length:N0} bytes";
    });
    public void ShowSet(TextureSet doc, string path, int selected = 0)
    {
        Stop(); set = doc; input = path;
        Title = Path.GetFileName(path) + "   —   Tex1 Tool";
        Filename.Text = Path.GetFileName(path); Filename.ToolTip = path;
        Stats.Text = $"{doc.Textures.Count} textures   /   {doc.Transfers.Count} transfers\n{doc.Variations.Count} variations   /   {doc.Channels.Count} channels\n{doc.VramBlocks / 4.0:N2} KiB VRAM";
        //DumpBtn.IsEnabled = true;
        Welcome.Visibility = doc.Textures.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Workspace.Visibility = doc.Textures.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        Textures.ItemsSource = doc.Textures;
        if (doc.Textures.Count > 0) Textures.SelectedIndex = selected;
    }
    void SelectTexture(object sender, SelectionChangedEventArgs e)
    {
        if (Current is not { } t) return;
        Stop(); changing = true;
        Views.ItemsSource = t.Layers; Views.SelectedIndex = 0;
        Levels.ItemsSource = t.Levels.Select((l, i) => $"{i}    /    {l}").ToArray(); Levels.SelectedIndex = 0;
        var clips = t.Layers.Select(x => x.Animation).OfType<Channel>().Distinct().ToArray();
        Clips.ItemsSource = clips; Clips.SelectedIndex = 0;
        AnimationPanel.Visibility = clips.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        PalettePanel.Visibility = t.Capacity > 0 ? Visibility.Visible : Visibility.Collapsed;
        changing = false;
        try { Draw(); } catch (Exception ex) { Error(ex); }
    }
    void Refresh(object sender, SelectionChangedEventArgs e)
    {
        if (changing || Current == null || View == null) return;
        if (sender != Zoom) Stop();
        if (sender == Views && View.Animation != null) Clips.SelectedItem = View.Animation;
        try { Draw(); } catch (Exception ex) { Error(ex); }
    }
    void Draw()
    {
        if (set == null || Current is not { } t || View is not { } layer || Levels.SelectedIndex < 0) return;
        int mip = Levels.SelectedIndex;
        var clip = Clips.SelectedItem as Channel;
        int id = timer.IsEnabled && clip != null ? clip.Id : -1;
        double time = watch.Elapsed.TotalSeconds;
        if (id >= 0) layer = t.Layers.First(l => l.Palette == layer.Palette && l.Animation == null);
        display = set.Render(t, layer, mip, id, time);
        Preview.Source = display.Bitmap();
        Scale();
        Generate.IsEnabled = mip == 0 && t.Levels.Count > 1;
        ImageSize.Text = $"{t.Title}    /    {display.Width} × {display.Height}";
        RegInfo.Text = $"{GS.Name(t.Format)}   TBW {t.Levels[mip].Stride}";
        if (layer.Palette is { } b)
        {
            RegInfo.Text += $"\nCBP {b.Block:X4}   CSA {b.Bank}   {GS.Name(b.Format)}";
            PaletteTitle.Text = $"PALETTE    /    {t.Capacity} COLORS";
            int columns = t.Capacity == 16 ? 16 : 32;
            Swatches.Height = t.Capacity == 16 ? 20 : 72;
            Swatches.Source = new Raster(columns, t.Capacity / columns, set.Colors(t, layer, id, time)).Bitmap();
        }
        if (clip != null)
        {
            string mode = clip.Mode switch { 0 => "Loop", 1 => "Ping-pong", 2 => "Once", _ => "Hold" };
            int key = id >= 0 ? clip.Sample(time).Current : Math.Max(0, layer.KeyIndex);
            Times.Text = $"{mode}   ·   {clip.Colors} colors   ·   Key {key}   ·   {clip.Keys[key].Duration:0.###} s";
        }
    }
    void ScaleImage(object sender, SizeChangedEventArgs e) => Scale();
    void Scale()
    {
        if (display == null) return;
        double factor = Zoom.SelectedIndex <= 0 ? Math.Min(Math.Max(1, CanvasArea.ActualWidth - 28) / display.Width,
            Math.Max(1, CanvasArea.ActualHeight - 28) / display.Height) : 1 << (Zoom.SelectedIndex - 1);
        Preview.Width = Math.Max(1, display.Width * factor);
        Preview.Height = Math.Max(1, display.Height * factor);
    }
    void Play(object sender, RoutedEventArgs e)
    {
        if (timer.IsEnabled) { Stop(); Draw(); return; }
        if (Current is not { } t || Clips.SelectedItem is not Channel c) return;
        var layer = t.Layers.First(l => l.Animation == c);
        changing = true;
        Views.SelectedItem = t.Layers.First(l => l.Palette == layer.Palette && l.Animation == null);
        changing = false;
        watch.Restart(); timer.Start(); PlayBtn.Content = "Stop";
    }
    void Stop() { timer.Stop(); watch.Reset(); PlayBtn.Content = "Play"; }
    void Backdrop(object sender, RoutedEventArgs e) => CanvasArea.Background = ((Button)sender).Content.ToString() switch
    {
        "Dark" => new SolidColorBrush(Color.FromRgb(25, 31, 40)),
        "Light" => Brushes.White,
        _ => (Brush)FindResource("Checker")
    };
    async void Export(object sender, RoutedEventArgs e)
    {
        if (display == null || View == null || Current == null) return;
        var dialog = new SaveFileDialog { Filter = "PNG image|*.png", FileName = $"texture_{Current.Index:D3}_{View.File}_mip_{Levels.SelectedIndex}.png" };
        var image = display;
        if (dialog.ShowDialog(this) == true) await Work("Exporting…", async () =>
        {
            await Task.Run(() => image.Save(dialog.FileName)); return "Exported " + dialog.FileName;
        });
    }
    IProgress<string> Report() => new Progress<string>(s => { if (working) Status.Text = s; });
    async void Dump(object sender, RoutedEventArgs e)
    {
        if (set == null) return;
        var dialog = new OpenFolderDialog { Title = "Select an empty folder for PNGs, original.bin and tex1.json" };
        if (dialog.ShowDialog(this) != true) return;
        var progress = Report();
        await Work("Dumping set…", async () =>
        {
            await Task.Run(() => Project.Dump(set, dialog.FolderName, progress));
            return "Dump complete    •    " + dialog.FolderName;
        });
    }
    void BuildProject(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "Select the dump manifest", Filter = "Tex1 project|tex1.json|JSON|*.json" };
        if (dialog.ShowDialog(this) == true) RebuildProject(dialog.FileName);
    }
    void RebuildProject(string path)
    {
        var options = new BuildOptions { Owner = this };
        if (options.ShowDialog() != true) return;
        var progress = Report();
        var settings = options.Settings;
        SaveBuild("rebuilt.img", () => Project.Build(path, settings, progress));
    }
    void Replace(object sender, RoutedEventArgs e)
    {
        if (set == null || Current == null || View == null) return;
        Stop();
        var dialog = new OpenFileDialog { Filter = "PNG image|*.png", Title = "Replace selected view at the current mip level" };
        if (dialog.ShowDialog(this) != true) return;
        var frame = new Frame(Current.Index, Views.SelectedIndex, Levels.SelectedIndex);
        var settings = new Options(Strict.IsChecked == true, Generate.IsEnabled && Generate.IsChecked == true);
        SaveBuild(Path.GetFileNameWithoutExtension(input) + "_edited.img",
            () => new Rebuild(set, new() { { frame, Raster.Load(dialog.FileName) } }, settings).Run(), frame);
    }
    void NewSet(object sender, RoutedEventArgs e)
    {
        Stop();
        var editor = new CreateWindow { Owner = this };
        if (editor.ShowDialog() != true) return;
        var items = editor.Items;
        bool exact = editor.Exact;
        SaveBuild("textures.img", () => Builder.Build(items, exact));
    }
    async void SaveBuild(string suggestion, Func<Result> build, Frame? frame = null)
    {
        var dialog = new SaveFileDialog { Title = "Save Tex1", Filter = "Texture set|*.img|Binary|*.bin|All files|*.*", FileName = suggestion };
        if (dialog.ShowDialog(this) != true) return;
        string path = dialog.FileName;
        if (string.Equals(path, input, StringComparison.OrdinalIgnoreCase) ||
           Path.GetFileName(path).Equals("original.bin", StringComparison.OrdinalIgnoreCase))
        { Error(new IOException("Choose a different output file to preserve the source.")); return; }
        await Work("Building texture set…", async () =>
        {
            var (result, doc) = await Task.Run(() =>
            {
                var result = build();
                var doc = new TextureSet(result.Data);
                Project.Save(path, result.Data);
                return (result, doc);
            });
            ShowSet(doc, path, frame?.Texture ?? 0);
            if (frame != null) { Views.SelectedIndex = frame.Layer; Levels.SelectedIndex = frame.Mip; }
            string summary = string.Join("   ", result.Notes);
            if (result.Notes.Any(n => n.Contains("reduced"))) MessageBox.Show(this, string.Join("\n", result.Notes.Take(12)), "Palette quantization");
            return $"Saved {path}    {summary}";
        });
    }
}
