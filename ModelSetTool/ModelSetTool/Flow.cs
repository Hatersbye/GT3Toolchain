namespace ModelSetTool;
public record Binding(int Shape, int Slot, int Material, int Texture);
public static class Flow
{
    // Walk both outcomes, carrying the Tex1 table and selectors through calls and jumps.
    public static List<Binding> Walk(Model m, int part, HashSet<int>? addresses = null, int? lod = null)
    {
        var found = new List<Binding>();
        var seen = new HashSet<(int, int, int, int, string)>();
        var work = new Stack<(int pc, int slot, int mat, int tex, int[] ret)>();
        work.Push((m.Parts.ElementAtOrDefault(part)?.Entry ?? 0, 0, 0, 0, []));
        while (work.TryPop(out var state))
        {
            var (pc, slot, mat, tex, ret) = state;
            if (!seen.Add((pc, slot, mat, tex, string.Join(',', ret)))) continue;
            Bin.Require(seen.Count < 100000 && ret.Length <= 64, "Command graph too complex.");
            if (pc == 0 || !m.Commands.TryGetValue(pc, out var c)) continue;
            if (ret.Length == 0) addresses?.Add(pc);
            int a = (int)c.Args.FirstOrDefault();
            if (c.Op == 0 && ret.Length > 0) work.Push((ret[^1], slot, mat, tex, ret[..^1]));
            if (c.Op is 2 or 3 && m.Parts.ElementAtOrDefault(a)?.Entry is > 0 and var entry)
            {
                work.Push((entry, slot, mat, tex, [.. ret, c.Next])); continue;
            }
            if (c.Op is 43 or 44) slot = a;
            if (c.Op is 4 or 5 or 53)
            {
                for (int i = 0; i < (c.Op == 53 ? c.Args[1] : 1); i++)
                {
                    if (!m.Shapes.TryGetValue(m.ShapeOffsets.ElementAtOrDefault(a + i), out var shape)) continue;
                    found.Add(new(a + i, slot, mat, tex));
                    foreach (var p in shape.Packets) { if (p.Material != 0) mat = p.Material; if (p.Texture != 0) tex = p.Texture; }
                }
            }
            if (c.Op == 7 && lod.HasValue && c.Targets.Length > 0)
            {
                work.Push((c.Targets[Math.Min(lod.Value, c.Targets.Length - 1)], slot, mat, tex, ret)); continue;
            }
            foreach (var target in c.Targets.Reverse()) work.Push((target, slot, mat, tex, ret));
            if (c.FallsThrough) work.Push((c.Next, slot, mat, tex, ret));
        }
        return found.DistinctBy(b => b.Shape).ToList();
    }
}
