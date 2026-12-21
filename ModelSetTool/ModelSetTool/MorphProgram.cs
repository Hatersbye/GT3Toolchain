namespace ModelSetTool;

// A static draw has no operand for the morph weight. Expand it to SetMorph + DrawMorph
// in a relocated program, translating branch destinations, part entries and track writes.
static class MorphProgram
{
    public static Model Expand(Model m, HashSet<int> added)
    {
        bool ExpandDraw(Command c) => c.Op is 4 or 5 && added.Contains((int)c.Args[0]);
        var ordered = m.Commands.Values.OrderBy(c => c.Offset).ToArray();
        int n = ordered.Count(ExpandDraw);
        if (n == 0) return m;
        var map = new Dictionary<int, int>();
        int pc = (m.File.Data.Length + 15) & ~15;
        foreach (var c in ordered)
        {
            Bin.Require(c.Offset >= 64, "Invalid program.");
            map.Add(c.Offset, pc);
            pc += ExpandDraw(c) ? 10 : c.Op == 8 ? 3 : c.Next - c.Offset;
        }
        int anim = (pc + 15) & ~15, track = (anim + 8 + 4 * m.Tracks.Length + 15) & ~15;
        var b = new Bin(new byte[(track + 16 + 4 * n + 63) & ~63]);
        m.File.Data.CopyTo(b.Data, 0);
        List<int> targets = [];
        foreach (var c in ordered)
        {
            int dest = map[c.Offset];
            if (ExpandDraw(c))
            {
                b.Byte(dest, 52); targets.Add(dest + 1);
                b.Byte(dest + 5, 53); b.Half(dest + 6, (int)c.Args[0]); b.Half(dest + 8, 1);
            }
            else
            {
                int len = c.Next - c.Offset;
                m.File.Slice(c.Offset, len).CopyTo(b.Slice(dest, len));
                if (c.Op == 8) { b.Byte(dest, 9); len = 3; }
                for (int i = 0; i < c.Targets.Length; i++)
                {
                    int field = dest + len - 2 * (c.Targets.Length - i);
                    int delta = map[c.Targets[i]] - field;
                    Bin.Require(delta is >= short.MinValue and <= short.MaxValue, "Morph expansion exceeds branch range.");
                    b.Half(field, (ushort)delta);
                }
            }
        }
        for (int i = 0; i < m.Parts.Length; i++)
            if (m.Parts[i].Entry != 0) b.Pointer(b.Ptr(32) + 4 * i, map[m.Parts[i].Entry]);
        b.Pointer(60, anim); b.Word(anim, (uint)m.Tracks.Length + 1);
        for (int i = 0; i < m.Tracks.Length; i++)
        {
            var t = m.Tracks[i];
            b.Pointer(anim + 4 + 4 * i, t.Offset);
            for (int j = 0; j < t.Targets.Length; j++)
            {
                int address = t.Targets[j];
                var owner = ordered.LastOrDefault(c => c.Offset <= address);
                if (owner == null || address >= owner.Next) continue;
                Bin.Require(!ExpandDraw(owner) && owner.Op != 8, "Cannot relocate a track targeting an expanded command.");
                b.Pointer(t.Offset + t.Head + 4 * j, map[owner.Offset] + address - owner.Offset);
            }
        }
        b.Pointer(anim + 4 + 4 * m.Tracks.Length, track); b.Half(track + 2, n);
        new Track(track, 7, .5f, 0, 0, 0, 0, targets.ToArray()).Write(b);
        return new Model(b.Data);
    }
}
