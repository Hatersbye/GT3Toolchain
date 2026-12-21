namespace ModelSetTool;
// Preview controls live on the corresponding command, outside the saved state.
public partial class MainWindow
{
    void PreviewSwitch(Command command)
    {
        int id = (int)command.Args[0];
        void Select(string label, string[] choices, int initial, Action<int> apply)
        {
            var box = new System.Windows.Controls.ComboBox { ItemsSource = choices, SelectedIndex = initial, MinWidth = 104, Margin = new(0, 0, 6, 4), ToolTip = label };
            box.SelectionChanged += (_, _) => { if (box.SelectedIndex < 0) return; apply(box.SelectedIndex); Redraw(); };
            Flags.Children.Add(box);
        }
        Select("Preview branch", ["Automatic", "Fallthrough", .. Enumerable.Range(0, command.Targets.Length).Select(i => $"Arm {i}")],
            settings.Overrides.GetValueOrDefault(id, -2) + 2, i => { if (i == 0) settings.Overrides.Remove(id); else settings.Overrides[id] = i - 2; });
        string[] Range(string name, int n, int offset = 0) => Enumerable.Range(offset, n).Select(i => $"{name} {i}").ToArray();
        switch (id)
        {
            case 0: Select("Brake", ["Brake off", "Brake on"], settings.Brake, i => settings.Brake = i); break;
            case >= 1 and <= 6:
                Select("Morph", Enumerable.Range(0, 21).Select(i => $"Morph {i * 5}%").ToArray(), (int)(settings.Morphs[id] * 20), i => settings.Morphs[id] = i / 20f); break;
            case 7: Select("Tail lean", Range("Lean", 61, -30), settings.Lean + 30, i => settings.Lean = i - 30); break;
            case 8:
            case 9:
            case 10:
                Select("Emotion", Range("Emotion", 11), settings.Emotion, i => settings.Emotion = i);
                if (id == 8)
                {
                    Select("Previous emotion", Range("Previous", 11), settings.Previous, i => settings.Previous = i);
                    Select("Hold frames", Range("Hold", 37), settings.Hold, i => settings.Hold = i);
                }
                if (id == 10) Select("Palette animation", ["All clips", .. Range("Face", 11)], settings.Face + 1, i => settings.Face = i - 1);
                break;
        }
    }
}
static class TextureFields
{
    public static int VariationCount(this Bin b, int p)
    {
        if (p > b.Data.Length - 48 || b.U(p + 32) == 0) return 0;
        uint relative = unchecked(b.U(p + 32) - b.U(p + 4));
        return relative < b.Data.Length - p - 1 ? b.H(p + (int)relative) : 0;
    }
}
