namespace Tex1Tool;

public record Frame(int Texture, int Layer, int Mip)
{
    public string Name(TextureSet set) => $"texture_{Texture:D3}/{set.Textures[Texture].Layers[Layer].File}_mip_{Mip}.png";
}
public record Options(bool Exact = false, bool GenerateMips = false);
public record Result(byte[] Data, List<string> Notes);

public sealed class Rebuild(TextureSet set, Dictionary<Frame, Raster> changes, Options options)
{
    readonly byte[] output = (byte[])set.Data.Clone();
    readonly byte[] written = new byte[set.Data.Length];
    readonly List<string> notes = [];
    readonly HashSet<int> edited = [];
    void Write(int pos, int units, uint value)
    {
        if (pos <= 0) throw new InvalidDataException("The edited area has no backing transfer. Create a new texture set for this layout.");
        for (int i = 0; i < units; i++, pos++, value >>= 4)
        {
            int b = pos >> 1, shift = (pos & 1) * 4, mask = 15 << shift, part = ((int)value & 15) << shift;
            if ((written[b] & mask) != 0 && (output[b] & mask) != part)
                throw new InvalidDataException($"Conflicting edits to shared storage at 0x{b:X}. Keep aliased colors consistent.");
            written[b] |= (byte)mask;
            output[b] = (byte)((output[b] & ~mask) | part);
        }
    }
    void Pixel(int address, int format, uint value)
    {
        int n = GS.Units(format);
        if (set.Map.Read(set.Data, address, n) == value && set.Map.Source(address) == 0) return;
        for (int j = 0; j < n; j++) Write(set.Map.Source(address + j), 1, value >> (j * 4));
    }
    void Color(int pos, int format, uint color)
    {
        if (pos < 0 && color == 0) return;
        uint raw = set.RawColor(pos, format);
        Write(pos * 2, GS.Units(format), GS.Decode(raw, format) == color ? raw : GS.Encode(color, format));
    }
    record View(Texture T, Layer L, int Index);
    record Grid(Texture T, List<View> Views);
    static string GridKey(Texture t) => t.Format + ":" + string.Join(';', t.Levels.Select(l => $"{l.Block},{l.Stride},{l.Width},{l.Height}"));
    string PaletteKey(View view)
    {
        var b = view.L.Palette!;
        return $"{b.Block}/{b.Bank}/{b.Format}/{view.L.Animation?.Index}/{view.L.KeyIndex}";
    }
    public Result Run()
    {
        foreach (var (f, img) in changes.ToArray())
        {
            var t = set.Textures[f.Texture];
            var l = t.Levels[f.Mip];
            if (img.Width != l.Width || img.Height != l.Height)
                throw new InvalidDataException($"{f.Name(set)} must be {l.Width} × {l.Height}.");
            if (options.GenerateMips && f.Mip == 0)
            {
                var prev = img;
                for (int m = 1; m < t.Levels.Count; m++)
                {
                    var key = f with { Mip = m };
                    if (!changes.ContainsKey(key)) changes[key] = prev.Down();
                    prev = changes[key];
                }
            }
        }
        foreach (var t in set.Textures.Where(t => t.Capacity == 0))
            foreach (var (f, img) in changes.Where(kv => kv.Key.Texture == t.Index))
            {
                edited.Add(t.Index);
                var level = t.Levels[f.Mip];
                for (int j = 0; j < img.Pixels.Length; j++)
                {
                    int addr = level.Address(t.Format, j);
                    uint old = set.Map.Read(set.Data, addr, GS.Units(t.Format));
                    if (GS.Decode(old, t.Format) != img.Pixels[j]) Pixel(addr, t.Format, GS.Encode(img.Pixels[j], t.Format));
                }
            }

        // Identical bitmap storage unifies different palettes. Independent bitmaps
        // sharing an identical palette family are concatenated before quantizing.
        var grids = set.Textures.Where(t => t.Capacity > 0).GroupBy(GridKey)
            .Select(g => new Grid(g.First(), g.SelectMany(t => t.Layers.Select((l, i) => new View(t, l, i)))
                .OrderBy(PaletteKey, StringComparer.Ordinal).ToList()));
        foreach (var group in grids.GroupBy(g => g.T.Capacity + ":" + string.Join(";", g.Views.Select(PaletteKey))))
        {
            if (group.Any(g => g.Views.Any(v => changes.Keys.Any(f => f.Texture == v.T.Index))))
                Indexed(group.ToList());
        }
        // Detect indirect changes to other textures before allowing a save.
        if (!set.Data.AsSpan().SequenceEqual(output))
        {
            var check = new TextureSet(output);
            foreach (var t in set.Textures.Where(t => !edited.Contains(t.Index)))
                for (int m = 0; m < t.Levels.Count; m++)
                    foreach (var layer in t.Layers)
                    {
                        if (!set.Render(t, layer, m).Pixels.AsSpan().SequenceEqual(check.Render(t, layer, m).Pixels))
                            throw new InvalidDataException($"Edit changes shared bytes of texture {t.Index}. Rebuild these textures together in a new set.");
                    }
        }
        return new(output, notes);
    }

    void Indexed(List<Grid> grids)
    {
        var first = grids[0];
        int cap = first.T.Capacity, views = first.Views.Count;
        int n = grids.Sum(g => g.T.Levels.Sum(l => l.Width * l.Height));
        if ((long)n * views > 96_000_000) throw new InvalidDataException("The joint image group exceeds the edit memory limit.");
        var values = Enumerable.Range(0, views).Select(_ => new uint[n]).ToArray();
        var indices = new byte[n];
        int start = 0;
        foreach (var grid in grids)
            for (int m = 0; m < grid.T.Levels.Count; m++)
            {
                var level = grid.T.Levels[m];
                int length = level.Width * level.Height;
                for (int i = 0; i < length; i++)
                    indices[start + i] = (byte)set.Map.Read(set.Data, level.Address(grid.T.Format, i), GS.Units(grid.T.Format));
                for (int v = 0; v < views; v++)
                {
                    var view = grid.Views[v];
                    edited.Add(view.T.Index);
                    var f = new Frame(view.T.Index, view.Index, m);
                    if (changes.TryGetValue(f, out var img)) img.Pixels.CopyTo(values[v], start);
                    else
                    {
                        var palette = set.Colors(view.T, view.L);
                        for (int j = 0; j < length; j++) values[v][start + j] = palette[indices[start + j]];
                    }
                }
                start += length;
            }
        int[][] offsets = first.Views.Select(v => Enumerable.Range(0, cap).Select(k => set.ColorOffset(v.L, k)).ToArray()).ToArray();
        // Where a partial key has no entries, its pixels inherit the edited base.
        for (int v = 0; v < views; v++)
        {
            var layer = first.Views[v].L;
            if (layer.Animation == null) continue;
            int b = first.Views.FindIndex(x => x.L.Palette == layer.Palette && x.L.Animation == null);
            var original = set.Colors(first.T, first.Views[b].L);
            for (int j = 0; j < n; j++)
            {
                int k = indices[j];
                if (offsets[v][k] == offsets[b][k] && values[v][j] == original[k]) values[v][j] = values[b][j];
            }
        }

        // Keep existing indices when edits can be expressed entirely as palette changes.
        var assignments = new Dictionary<int, (int Format, uint Color)>();
        bool fixedMap = true;
        for (int v = 0; v < views && fixedMap; v++)
        {
            int format = first.Views[v].L.Palette!.Format;
            for (int i = 0; i < n; i++)
            {
                int pos = offsets[v][indices[i]];
                var entry = (format, values[v][i]);
                if (assignments.TryGetValue(pos, out var prior) && prior != entry) { fixedMap = false; break; }
                assignments[pos] = entry;
            }
        }
        if (fixedMap)
        {
            foreach (var (pos, x) in assignments) Color(pos, x.Format, x.Color);
            return;
        }

        // Partition slots by the pattern of palette aliases. This keeps partial
        // animation ranges independent of the untouched portion of the palette.
        string Pattern(int k)
        {
            var seen = new Dictionary<int, int>();
            return string.Join(',', offsets.Select(row =>
            {
                int p = row[k];
                if (p < 0) return -1;
                if (!seen.ContainsKey(p)) seen[p] = seen.Count;
                return seen[p];
            }));
        }
        byte[] result = new byte[n];
        foreach (var slots in Enumerable.Range(0, cap).GroupBy(Pattern))
        {
            var available = slots.ToArray();
            var allowed = Enumerable.Range(0, cap).Select(slots.Contains).ToArray();
            var positions = Enumerable.Range(0, n).Where(i => allowed[indices[i]]).ToArray();
            if (positions.Length == 0) continue;
            uint[][] joint = values.Select(row => positions.Select(j => row[j]).ToArray()).ToArray();
            var fit = Quantizer.Fit(joint, available.Length, options.Exact);
            if (fit.Unique > available.Length) notes.Add($"Texture {first.T.Index}   •   {fit.Unique:N0} combinations reduced to {available.Length}.");
            for (int j = 0; j < positions.Length; j++) result[positions[j]] = (byte)available[fit.Indices[j]];
            for (int v = 0; v < views; v++)
                for (int j = 0; j < Math.Min(available.Length, fit.Unique); j++)
                    Color(offsets[v][available[j]], first.Views[v].L.Palette!.Format, fit.Banks[v][j]);
        }
        start = 0;
        foreach (var grid in grids)
            foreach (var level in grid.T.Levels)
            {
                for (int i = 0; i < level.Width * level.Height; i++)
                    Pixel(level.Address(grid.T.Format, i), grid.T.Format, result[start++]);
            }
    }
}
