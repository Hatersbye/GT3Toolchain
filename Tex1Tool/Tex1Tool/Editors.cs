using Microsoft.Win32;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Globalization;

namespace Tex1Tool;

public class Editor : Window
{
    protected readonly StackPanel Body = new() { Margin = new Thickness(24) };
    protected static TextBlock Label(string text) => new()
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Foreground = new SolidColorBrush(Color.FromRgb(70, 90, 114)),
        Margin = new Thickness(0, 8, 0, 10)
    };
    protected static StackPanel Row(params UIElement[] children)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 5, 0, 5) };
        foreach (var child in children)
        {
            if (child is FrameworkElement f) f.Margin = new Thickness(0, 0, 8, 0);
            row.Children.Add(child);
        }
        return row;
    }
    protected Button Button(string text, Action action, bool primary = false)
    {
        var b = new Button { Content = text };
        if (primary) b.Style = (Style)FindResource("Primary");
        b.Click += (_, _) =>
        {
            try { action(); }
            catch (Exception e) { MessageBox.Show(this, e.Message, "Tex1 Tool", MessageBoxButton.OK, MessageBoxImage.Warning); }
        };
        return b;
    }
    protected Editor(string title, double width)
    {
        Style = (Style)FindResource(typeof(Window));
        Title = title; Width = width; SizeToContent = SizeToContent.Height; ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        MaxHeight = SystemParameters.WorkArea.Height - 32;
        Content = new ScrollViewer { Content = Body, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        Body.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 22 });
    }
}
public class BuildOptions : Editor
{
    readonly CheckBox strict = new() { Content = "Reject palette overflow", Margin = new Thickness(0, 12, 0, 12) };
    readonly CheckBox regen = new() { Content = "Regenerate mips below edited base images", Margin = new Thickness(0, 0, 0, 12) };
    public Options Settings => new(strict.IsChecked == true, regen.IsChecked == true);
    public BuildOptions() : base("Rebuild project", 490)
    {
        Body.Children.Add(Label("Edited PNGs take priority. Shared bitmaps use one joint palette calculation across all views. Overflow is quantized by default."));
        Body.Children.Add(strict); Body.Children.Add(regen);
        Body.Children.Add(Row(Button("Choose output…", () => DialogResult = true, true), Button("Cancel", Close)));
    }
}
public class CreateWindow : Editor
{
    public readonly List<Source> Items = [];
    readonly ListBox list = new() { Height = 168, Margin = new Thickness(0, 6, 0, 6), Padding = new Thickness(4) };
    readonly CheckBox strict = new() { Content = "Reject palette overflow instead of quantizing", Margin = new Thickness(0, 14, 0, 14) };
    readonly ComboBox format = new() { ItemsSource = new[] { "PSMT8  ·  256 colors", "PSMT4  ·  16 colors", "PSMCT32  ·  RGBA", "PSMCT16  ·  RGB5A1" }, SelectedIndex = 0, Width = 188 };
    readonly ComboBox mips = new() { ItemsSource = Enumerable.Range(0, 7).Select(n => $"{n} extra mips"), SelectedIndex = 0, Width = 135 };
    readonly ComboBox mode = new() { ItemsSource = new[] { "Loop", "Ping-pong", "Once" }, SelectedIndex = 0, Width = 124 };
    readonly TextBox id = new() { Text = "0", Width = 56 }, time = new() { Text = "0.15", Width = 70 };
    public bool Exact => strict.IsChecked == true;

    public CreateWindow() : base("New texture set", 760)
    {
        Body.Children.Add(Label("Choose a format and mip count, then add one PNG per texture. New sets use swizzled uploads and pack up to four PSMT4 palettes per CBP. You can mix formats across batches."));
        Body.Children.Add(Row(format, mips, Button("Add textures…", () => Add(0), true), Button("Remove", Remove)));
        Body.Children.Add(list);
        Body.Children.Add(Label("Select an indexed texture to attach same-size variations or keyframes in filename order. Sharing a bitmap keeps two texture slots with independent palettes and one index map."));
        Body.Children.Add(Row(Button("Clear clips", () => { Selected.Clips.Clear(); Sync(); }), Button("Toggle sharing with previous", ToggleSharing)));
        Body.Children.Add(Row(Label("ID"), id, Label("Seconds / key"), time, mode, Button("Add clip frames…", () => Add(2))));
        Body.Children.Add(strict);
        Body.Children.Add(Row(Button("Build and save…", () =>
        {
            if (Items.Count == 0) throw new InvalidDataException("Add a base PNG first.");
            DialogResult = true;
        }, true), Button("Cancel", Close)));
    }
    Source Selected => list.SelectedIndex >= 0 ? Items[list.SelectedIndex] : throw new InvalidDataException("Select a texture.");
    void Sync(int? index = null)
    {
        int i = index ?? list.SelectedIndex;
        list.ItemsSource = Items.Select(s => s.ToString()).ToArray();
        list.SelectedIndex = Math.Min(i, Items.Count - 1);
        if (list.SelectedIndex >= 0) list.ScrollIntoView(list.SelectedItem);
    }
    void Remove()
    {
        int i = list.SelectedIndex;
        Items.Remove(Selected);
        if (i < Items.Count) Items[i].SharePrevious = false;
        Sync(i);
    }
    void ToggleSharing()
    {
        var s = Selected;
        int i = list.SelectedIndex;
        if (!s.SharePrevious && (i == 0 || s.Format is not (GS.T4 or GS.T8) ||
            Items[i - 1].Format != s.Format || Items[i - 1].Mips != s.Mips ||
            Items[i - 1].Base.Width != s.Base.Width || Items[i - 1].Base.Height != s.Base.Height))
            throw new InvalidDataException("Choose a texture that follows one with the same indexed format, dimensions and mip count.");
        s.SharePrevious = !s.SharePrevious;
        Sync(i);
    }
    void Add(int kind)
    {
        if (kind != 0 && Selected.Format is not (GS.T4 or GS.T8))
            throw new InvalidDataException("Select a PSMT4 or PSMT8 texture.");
        var dialog = new OpenFileDialog { Filter = "PNG images|*.png", Multiselect = true };
        if (dialog.ShowDialog(this) != true) return;
        var paths = dialog.FileNames.OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).ToArray();
        var images = paths.Select(Raster.Load).ToArray();
        if (kind == 0)
        {
            int fmt = new[] { GS.T8, GS.T4, GS.Ct32, GS.Ct16 }[format.SelectedIndex];
            if (images.Any(im => mips.SelectedIndex > BitOperations.Log2((uint)Math.Max(im.Width, im.Height))))
                throw new InvalidDataException("Too many mip levels for the smallest image.");
            for (int i = 0; i < images.Length; i++)
                Items.Add(new Source { Base = images[i], Format = fmt, Mips = mips.SelectedIndex, Name = Path.GetFileName(paths[i]) });
            Sync(Items.Count - 1); return;
        }
        var source = Selected;
        if (images.Any(im => im.Width != source.Base.Width || im.Height != source.Base.Height))
            throw new InvalidDataException("All PNGs must match the selected base dimensions.");
        if (kind == 1) source.Variations.AddRange(images);
        else
        {
            if (images.Length < 2 || !ushort.TryParse(id.Text, out var ident) ||
               !float.TryParse(time.Text.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out float seconds)
               || !float.IsFinite(seconds) || seconds <= 0)
                throw new InvalidDataException("Choose at least two frames, a 0–65535 ID and a positive duration.");
            if (source.Clips.Any(c => c.Id == ident)) throw new InvalidDataException("That ID already animates this entire palette.");
            source.Clips.Add(new(ident, (ushort)mode.SelectedIndex, images, seconds));
        }
        Sync();
    }
}
