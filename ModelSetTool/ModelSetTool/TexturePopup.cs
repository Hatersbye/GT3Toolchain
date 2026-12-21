using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using Tex1Tool;
namespace ModelSetTool;

public partial class MainWindow
{
    static string ModeLabel(Shape s)
    {
        string lighting = (s.Mode & 31) switch
        {
            0 => "Unlit",
            1 => "Directional lights",
            2 => "Environment matrix",
            3 => "Environment mapping",
            4 => "Local lighting",
            5 => "Constant vectors",
            _ => "Unknown lighting"
        };
        return $"Mode {s.Mode & 31} · {lighting}    /    Vertex format {s.Mode >> 5}\nVertex colors    ·    RGB 0–255    ·    Alpha 0–128";
    }
    void NewFbxClick(object sender, RoutedEventArgs e)
    {
        var d = new OpenFileDialog { Filter = "Blender FBX|*.fbx" };
        if (d.ShowDialog(this) == true) ImportFbx(d.FileName);
    }
    async void ImportFbx(string path)
    {
        if (!CanLeave()) return;
        await Work("Importing FBX through Blender…", async () =>
        {
            ShowModel(await Task.Run(() => Fbx.New(path)), Path.ChangeExtension(path, ".gtm1"));
            dirty = true; Title = "Model Set Tool   •   Imported FBX";
        });
    }
    async void TextureClick(object sender, RoutedEventArgs e)
    {
        Stop();
        try
        {
            int bank = Math.Min(settings.Level(true), model.TextureBanks.Length - 1);
            var dialog = new TexturePopup(model, bank) { Owner = this };
            if (dialog.ShowDialog() != true) return;
            await Work("Building swizzled texture set…", async () =>
            {
                var next = await Task.Run(() => TexturePopup.Replace(model, bank, dialog.Slot, Builder.Build(dialog.Items, dialog.Strict, explicitBanks: true).Data));
                int part = settings.Part;
                ShowModel(next, filename); PartBox.SelectedIndex = part; TexBox.SelectedIndex = bank + 1;
                dirty = true; Title = "Model Set Tool   •   Unsaved textures";
                Status.Text = $"Applied slot {dialog.Slot}. Save as to write the model.";
            });
        }
        catch (Exception ex) { Error(ex); }
    }
}
public sealed class TexturePopup : Tex1Tool.Editor
{
    readonly ListBox list = new() { Height = 180, SelectionMode = SelectionMode.Extended };
    readonly ComboBox slot = new() { Width = 170 };
    readonly ComboBox format = new() { ItemsSource = new[] { "PSMT8", "PSMT4", "PSMCT32", "PSMCT16" }, SelectedIndex = 0, Width = 125 };
    readonly ComboBox mips = new() { ItemsSource = Enumerable.Range(0, 7).Select(i => $"{i} extra mips"), SelectedIndex = 0, Width = 130 };
    readonly TextBox id = new() { Text = "0", Width = 50 }, seconds = new() { Text = "0.15", Width = 70 };
    readonly ComboBox mode = new() { ItemsSource = new[] { "Loop", "Ping-pong", "Once" }, SelectedIndex = 0, Width = 115 };
    readonly CheckBox exact = new() { Content = "Reject palette overflow", Margin = new Thickness(4, 12, 8, 8) };
    readonly Model model;
    readonly int bank;
    readonly Dictionary<int, List<Source>> drafts = [];
    public List<Source> Items { get; private set; } = [];
    public int Slot { get; private set; }
    public bool Strict { get; private set; }
    public TexturePopup(Model m, int table) : base("Texture configuration", 800)
    {
        model = m; bank = table;
        slot.ItemsSource = Enumerable.Range(0, Math.Max(1, m.TextureBanks[bank].Length)).Select(i => $"Texture set {i}");
        Body.Children.Add(Row(slot, Button("Clear set", () => { Items.Clear(); Sync(); }), Label(table == 0 ? "Base table" : $"Texture LOD {table - 1}")));
        Body.Children.Add(Label("Ctrl-click textures to share one bitmap BP. Shift-click selects a range. Use matching indexed formats, dimensions and mip counts."));
        var shared = Label("");
        Body.Children.Add(shared);
        Body.Children.Add(list);
        Body.Children.Add(Row(format, mips, Button("Set format", ChangeFormat), Button("Add PNGs…", () => LoadPng(0)), Button("Replace…", () => LoadPng(1)), Button("Remove", () =>
        {
            var old = Selected;
            Regroup([list.SelectedIndex], false);
            int index = Items.IndexOf(old);
            Items.RemoveAt(index);
            foreach (var item in Items) if (item.ShareWith > index) item.ShareWith--;
            Sync();
        })));
        Body.Children.Add(Row(Button("Share BP with selected", () => SetSharing(true)), Button("Unshare BP", () => SetSharing(false)),
            Button("Add variants…", () => LoadPng(2)), Button("Clear variants", () => { Selected.Variations.Clear(); Sync(); }), Button("Clear clips", () => { Selected.Clips.Clear(); Sync(); })));
        Body.Children.Add(Row(Label("ID"), id, Label("Seconds / key"), seconds, mode, Button("Add clip PNGs…", () => LoadPng(3))));
        Body.Children.Add(Label("Replace uses the chosen format and mip count. Applying requantizes this set, regenerates mips and uses the first key duration for each imported clip. Use a dump to retain custom layouts and timing."));
        Body.Children.Add(Row(exact, Button("Apply set", () =>
        {
            if (Items.Count == 0) throw new InvalidDataException("Add PNGs first.");
            Strict = exact.IsChecked == true; DialogResult = true;
        }, true), Button("Cancel", Close)));
        list.SelectionChanged += (_, _) =>
        {
            if (list.SelectedIndex < 0 || list.SelectedIndex >= Items.Count) return;
            format.SelectedIndex = Items[list.SelectedIndex].Format switch { GS.T4 => 1, GS.Ct32 or GS.Ct24 => 2, GS.Ct16 => 3, _ => 0 };
            mips.SelectedIndex = Items[list.SelectedIndex].Mips;
        };
        slot.SelectionChanged += (_, _) =>
        {
            try
            {
                Slot = slot.SelectedIndex;
                int p = m.TextureBanks[bank].ElementAtOrDefault(Slot);
                int count = p == 0 ? 0 : m.TextureBanks.Sum(row => row.Count(addr => addr == p));
                shared.Visibility = count > 1 ? Visibility.Visible : Visibility.Collapsed;
                shared.Text = $"This Tex1 is referenced {count} times. Applying updates every reference to this set.";
                if (!drafts.TryGetValue(Slot, out var draft)) draft = drafts[Slot] = FromSet(m, table, Slot);
                Items = draft; Sync();
            }
            catch (Exception ex) { Items = []; Sync(); MessageBox.Show(ex.Message); }
        };
        slot.SelectedIndex = 0;
    }
    Source Selected => list.SelectedItems.Count == 1 ? Items[list.SelectedIndex] : throw new InvalidDataException("Select one texture for this operation.");
    void SetSharing(bool share)
    {
        var indices = list.SelectedItems.Cast<object>().Select(item => list.Items.IndexOf(item)).Order().ToArray();
        Regroup(indices, share);
        Sync(indices);
    }
    void Regroup(int[] selected, bool share)
    {
        if (selected.Length < (share ? 2 : 1)) throw new InvalidDataException(share ? "Ctrl-click at least two textures." : "Select one or more textures.");
        if (share && selected.Any(i => !Items[selected[0]].CanShare(Items[i])))
            throw new InvalidDataException("Select PSMT4 or PSMT8 textures of the same format, dimensions and mip count.");

        // Re-elect the first remaining member when a group loses its owner.
        var leaders = new Dictionary<int, int>();
        var moving = selected.ToHashSet();
        for (int i = 0; i < Items.Count; i++)
        {
            int original = Items[i].ShareWith ?? i;
            if (moving.Contains(i)) Items[i].ShareWith = share && i != selected[0] ? selected[0] : null;
            else Items[i].ShareWith = leaders.TryAdd(original, i) ? null : leaders[original];
        }
    }
    void Sync(int[]? selection = null)
    {
        int i = list.SelectedIndex;
        var owners = Items.Where(s => s.ShareWith.HasValue).Select(s => s.ShareWith!.Value).ToHashSet();
        list.ItemsSource = Items.Select((s, j) =>
        {
            int owner = s.ShareWith ?? j;
            string group = owners.Contains(owner) ? $"[BP group {Slot}.{owner}]  " : "";
            return $"{Slot}.{j}   {group}{s}";
        }).ToArray();
        if (selection == null) list.SelectedIndex = Math.Min(Items.Count - 1, Math.Max(0, i));
        else foreach (int index in selection) list.SelectedItems.Add(list.Items[index]);
    }
    void ChangeFormat()
    {
        int i = list.SelectedIndex;
        var old = Selected;
        int fmt = new[] { GS.T8, GS.T4, GS.Ct32, GS.Ct16 }[format.SelectedIndex];
        var replacement = new Source { Base = old.Base, Format = fmt, Mips = mips.SelectedIndex, Name = old.Name };
        if (fmt is GS.T8 or GS.T4)
        {
            replacement.Variations.AddRange(old.Variations);
            replacement.Clips.AddRange(old.Clips);
        }
        else if (old.Clips.Count > 0 || old.Variations.Any(v => !v.Pixels.SequenceEqual(old.Base.Pixels)))
        {
            throw new InvalidDataException("Direct color cannot store palette clips or different variations. Clear them first or select an indexed format.");
        }
        if (old.Format == fmt && old.Mips == replacement.Mips) return;
        Regroup([i], false);
        Items[i] = replacement;
        Sync();
    }
    void LoadPng(int kind)
    {
        var d = new OpenFileDialog { Multiselect = kind != 1, Filter = "PNG images|*.png" };
        if (d.ShowDialog(this) != true) return;
        var images = d.FileNames.Order(StringComparer.OrdinalIgnoreCase).Select(Raster.Load).ToArray();
        if (kind < 2)
        {
            foreach (var img in images)
            {
                var src = new Source { Base = img, Format = new[] { GS.T8, GS.T4, GS.Ct32, GS.Ct16 }[format.SelectedIndex], Mips = mips.SelectedIndex };
                if (kind == 1)
                {
                    var old = Selected;
                    if (old.CanShare(src)) src.ShareWith = old.ShareWith;
                    else Regroup([list.SelectedIndex], false);
                    Items[list.SelectedIndex] = src;
                }
                else Items.Add(src);
            }
        }
        else
        {
            var src = Selected;
            if (src.Format is not (GS.T8 or GS.T4) || images.Any(x => x.Width != src.Base.Width || x.Height != src.Base.Height)) throw new InvalidDataException("Use matching PNG sizes on indexed textures.");
            if (kind == 2) src.Variations.AddRange(images);
            else
            {
                ushort channel = ushort.Parse(id.Text);
                float duration = float.Parse(seconds.Text.Replace(',', '.'), System.Globalization.CultureInfo.InvariantCulture);
                if (images.Length < 2 || !float.IsFinite(duration) || duration <= 0 || src.Clips.Any(x => x.Id == channel)) throw new InvalidDataException("Use two or more frames, a new ID and positive seconds.");
                src.Clips.Add(new(channel, (ushort)mode.SelectedIndex, images, duration));
            }
        }
        Sync();
    }
    public static List<Source> FromSet(Model m, int bank, int index)
    {
        List<Source> result = [];
        int p = m.TextureBanks[bank].ElementAtOrDefault(index);
        if (p == 0) return result;
        var set = new TextureSet(m.Texture(p));
        foreach (var t in set.Textures)
        {
            var src = new Source
            {
                Base = set.Render(t, t.Layers[0], 0),
                Format = t.Format,
                Mips = t.Levels.Count - 1,
                ShareWith = RenderProject.BitmapOwner(set, t)
            };
            foreach (var variation in set.Variations)
            {
                if (t.Capacity == 0) break;
                src.Variations.Add(variation.TryGetValue(t.Index, out var palette) ? set.Render(t, t.Layers.First(l => l.Palette == palette && l.Animation == null), 0) : src.Base);
            }
            foreach (var c in set.Channels)
            {
                var layers = t.Layers.Where(l => l.Animation == c && l.Palette == t.Layers[0].Palette).ToArray();
                if (layers.Length > 0) src.Clips.Add(new((ushort)c.Id, (ushort)c.Mode, layers.Select(l => set.Render(t, l, 0)).ToArray(), c.Keys[0].Duration));
            }
            result.Add(src);
        }
        return result;
    }
    public static Model Replace(Model model, int bank, int slot, byte[] data)
        => TextureBlocks.Replace(model, bank, slot, data);
}
