using System.Globalization;
using static ModelSetTool.Bin;
namespace ModelSetTool;

// A small rendering language. Never evaluate the configuration as executable code.
public static class RenderScript
{
    static readonly CultureInfo Inv = CultureInfo.InvariantCulture;
    static readonly string[] Functions = (
        "end|nop|pgluCallModel8|pgluCallModel|pgluCallShape8|pgluCallShape|switch|lod|jump8|jump|visible|pglClipOn|glPushMatrix|glPopMatrix|glMatrixMode|glLoadMatrixf|" +
        "glMultMatrixf|glTranslatef|glScalef|glRotatef|glRotateX|glRotateY|glRotateZ|depthOn|depthOff|glDepthFunc|alphaOn|alphaOff|glAlphaFunc|pglEnableDestinationAlphaTest|pglDisableDestinationAlphaTest|pglSetDestinationAlphaFunc|" +
        "pglBlendFunc|pglFogColor|pglSaveFogColor|pglCopyFogColor|pglWriteMask|zOff|zOn|pglDepthOffset|pglDepthBias|pglTextureBase|pglMaterialBase|pgluSetTexTable|pgluSetTexTable16|cullOn|cullOff|pglAlphaFail|" +
        "nop30|pglEnvironmentPoint|pglGT3_ColorSet1ui|pglGT3_ColorSet4f|pgluSetMorph|pgluDrawMorph|pglLight1f|pglLight4f").Split('|');
    static readonly string[] Callbacks = ["IsTailLampActive", "Wheel0", "Wheel1", "Wheel2", "Wheel3", "Steering", "ActiveWing", "PodTail", "PodColor", "PodState", "PodFace"];
    static readonly string[] Tests = ["GL_NEVER", "GL_ALWAYS", "GL_LESS", "GL_LEQUAL", "GL_EQUAL", "GL_GEQUAL", "GL_GREATER", "GL_NOTEQUAL"];
    static readonly Dictionary<byte, string> States = new()
    {
        [23] = "glEnable(GL_DEPTH_TEST);",
        [24] = "glDisable(GL_DEPTH_TEST);",
        [26] = "glEnable(GL_ALPHA_TEST);",
        [27] = "glDisable(GL_ALPHA_TEST);",
        [37] = "glDepthMask(GL_FALSE);",
        [38] = "glDepthMask(GL_TRUE);",
        [45] = "glEnable(GL_CULL_FACE);",
        [46] = "glDisable(GL_CULL_FACE);"
    };
    static string Floats(float[] values) => string.Join(", ", values.Select(x => x.ToString("R", Inv)));
    static string Print(Command c)
    {
        if (States.TryGetValue(c.Op, out var line)) return line;
        var args = c.Args;
        int a = (int)args.FirstOrDefault();
        return c.Op switch
        {
            4 or 5 => $"pgluCallShape(\"shape{a}\");",
            53 => $"pgluDrawMorph(\"shape{a}\", {args[1]});",
            28 when (uint)a < 8 => $"glAlphaFunc({Tests[a]}, {args[1]} / 255.0f);",
            32 => $"pglBlendFunc({a & 3}, {(a >> 2) & 3}, {(a >> 4) & 3}, {a >> 6}, {args[1]});",
            36 when Enumerable.Range(0, 4).All(i => ((a >> (8 * i)) & 255) is 0 or 255) =>
                "glColorMask(" + string.Join(", ", Enumerable.Range(0, 4).Select(i => ((a >> (8 * i)) & 255) == 0 ? "GL_TRUE" : "GL_FALSE")) + ");",
            _ when c.Op >= Functions.Length => $"nopByte({c.Op});",
            _ => $"{Functions[c.Op]}({(args.Length == 0 ? Floats(c.Floats) : string.Join(", ", args))});"
        };
    }
    public static List<string> Dump(Model model, int entry, int level, List<int>? addresses = null)
    {
        List<string> lines = [];
        if (entry == 0) return lines;
        var targets = model.Tracks.SelectMany((t, i) => t.Targets.Select(p => (p, i))).ToArray();
        int[] Successors(int pc)
        {
            var c = model.Commands[pc];
            return c.Op switch
            {
                0 => [],
                8 or 9 => c.Targets,
                7 when c.Targets.Length > 0 => [c.Targets[Math.Min(level, c.Targets.Length - 1)]],
                6 or 10 => [.. c.Targets, c.Next],
                _ => [c.Next]
            };
        }
        // Build the postdominator tree in reverse topological order to emit a
        // shared suffix only once, including after nested culls and callbacks.
        var joins = new Dictionary<int, int> { { 0, 0 } };
        var heights = new Dictionary<int, int> { { 0, 0 } };
        var active = new HashSet<int>();
        var todo = new Stack<(int pc, bool done)>();
        todo.Push((entry, false));
        int Common(int a, int b)
        {
            while (a != b)
            {
                if (heights[a] >= heights[b]) a = joins[a];
                else b = joins[b];
            }
            return a;
        }
        while (todo.TryPop(out var item))
        {
            int pc = item.pc;
            if (joins.ContainsKey(pc)) continue;
            var next = Successors(pc);
            if (!item.done)
            {
                Require(active.Add(pc), "Cyclic render program cannot be written as structured branches.");
                todo.Push((pc, true)); foreach (int n in next) todo.Push((n, false));
            }
            else
            {
                active.Remove(pc);
                int join = next.Length == 0 ? 0 : next.Aggregate(Common);
                joins[pc] = join; heights[pc] = 1 + heights[join];
            }
        }
        void Block(int pc, int end, int depth)
        {
            Require(depth < 128, "Excessive branch nesting.");
            void Put(string text) { addresses?.Add(pc); lines.Add(new string(' ', depth * 4) + text); }
            while (pc != end && pc != 0)
            {
                Require(lines.Count < 1000000, "Render script is too large.");
                var c = model.Commands[pc];
                foreach (var (address, index) in targets)
                    if (address > pc && address < c.Next) Put($"bindTrack(track{index}, {address - pc - 1});");
                if (c.Op == 6)
                {
                    int id = (int)c.Args[0];
                    string callback = $"modelCallback({Callbacks.ElementAtOrDefault(id) ?? id.ToString(Inv)})";
                    int Skip(int a)
                    {
                        while (a != joins[pc] && model.Commands[a].Op is 8 or 9) a = joins[a];
                        return a;
                    }
                    if (c.Targets.Length == 1 && Skip(c.Next) == joins[pc] && Skip(c.Targets[0]) == joins[pc])
                    {
                        Put(callback + ";"); pc = joins[pc]; continue;
                    }
                    if (id == 0 && c.Targets.Length == 2 && Skip(c.Next) == joins[pc])
                    {
                        Put($"if ({callback})"); Put("{");
                        Block(c.Targets[1], joins[pc], depth + 1); Put("}");
                        Put("else"); Put("{"); Block(c.Targets[0], joins[pc], depth + 1); Put("}");
                        pc = joins[pc]; continue;
                    }
                    Put($"switch ({callback})");
                    Put("{");
                    for (int i = 0; i <= c.Targets.Length; i++)
                    {
                        bool fallback = i == c.Targets.Length;
                        Put(fallback ? "    default:" : $"    case {i}:");
                        Block(fallback ? c.Next : c.Targets[i], joins[pc], depth + 2);
                        Put("        break;");
                    }
                    Put("}");
                }
                else if (c.Op == 10)
                {
                    Put("if (pgluVisible())"); Put("{");
                    Block(c.Next, joins[pc], depth + 1); Put("}");
                    if (c.Targets[0] != joins[pc]) { Put("else"); Put("{"); Block(c.Targets[0], joins[pc], depth + 1); Put("}"); }
                }
                else if (c.Op is not (0 or 7 or 8 or 9)) Put(Print(c));
                pc = joins[pc];
            }
        }
        Block(entry, 0, 0);
        return lines;
    }

    public static void Compile(CodeWriter w, List<string> source, int depth = 0, float[]? corners = null)
    {
        string[] lines = source.Select(s => s.Split("//")[0].Trim()).Where(s => s.Length > 0).ToArray();
        int i = 0;
        string Current() => i < lines.Length ? lines[i] : "";
        void Eat(string line) { Require(Current() == line, $"Expected '{line}' near '{Current()}'."); i++; }
        void Block(int level)
        {
            Require(level < 128, "Excessive branch nesting.");
            while (i < lines.Length && Current() is not ("}" or "break;"))
            {
                string line = lines[i++];
                if (line.StartsWith("modelCallback(") && line.EndsWith(");"))
                {
                    string cb = line["modelCallback(".Length..^2];
                    int id = Array.IndexOf(Callbacks, cb); if (id < 0) id = int.Parse(cb, Inv);
                    w.Byte(6); w.Short(id); w.Byte(1); w.Short(2);
                    continue;
                }
                if (line == "if (modelCallback(IsTailLampActive))")
                {
                    w.Byte(6); w.Short(0); w.Byte(2);
                    int arms = w.Reserve(4);
                    int fallback = w.JumpPlaceholder();
                    w.Patch(arms + 2); Eat("{"); Block(level + 1); Eat("}");
                    int done = w.JumpPlaceholder();
                    w.Patch(arms);
                    if (Current() == "else" || Current() == "{")
                    {
                        if (Current() == "else") Eat("else");
                        Eat("{"); Block(level + 1); Eat("}");
                    }
                    w.Patch(done); w.Patch(fallback); continue;
                }
                if (line.StartsWith("switch (modelCallback(") && line.EndsWith("))"))
                {
                    string cb = line["switch (modelCallback(".Length..^2];
                    int id = Array.IndexOf(Callbacks, cb); if (id < 0) id = int.Parse(cb, Inv);
                    Eat("{");
                    int nest = 0, count = 0;
                    for (int j = i; j < lines.Length; j++)
                    {
                        if (lines[j] == "{") nest++;
                        if (lines[j] == "}" && --nest < 0) break;
                        if (nest == 0 && lines[j].StartsWith("case ")) count++;
                    }
                    w.Byte(6); w.Short(id); w.Byte(count);
                    int table = w.Reserve(count * 2);
                    List<int> jumps = [];
                    for (int arm = 0; arm <= count; arm++)
                    {
                        Eat(arm == count ? "default:" : $"case {arm}:");
                        // The fallback must physically follow the table, so
                        // branch over the numbered arms with an explicit jump.
                        if (arm == 0) w.JumpPlaceholder();
                        if (arm < count) w.Patch(table + 2 * arm);
                        else w.Patch(table + count * 2 + 1);
                        Block(level + 1); Eat("break;");
                        if (arm < count) jumps.Add(w.JumpPlaceholder());
                    }
                    Eat("}"); foreach (int jump in jumps) w.Patch(jump);
                    continue;
                }
                if (line.StartsWith("if (pgluVisible(") && line.EndsWith("))"))
                {
                    var f = Args(line["if (pgluVisible(".Length..^2]);
                    if (f.Length == 0 && corners != null) f = corners.Select(v => v.ToString("R", Inv)).ToArray();
                    Require(f.Length % 3 == 0, "Expected cull XYZ triples.");
                    w.Byte(10); w.Byte(f.Length / 3); foreach (string x in f) w.Float(x);
                    int skip = w.Reserve(2);
                    Eat("{"); Block(level + 1); Eat("}");
                    if (Current() == "else")
                    {
                        int jump = w.JumpPlaceholder(); w.Patch(skip);
                        Eat("else"); Eat("{"); Block(level + 1); Eat("}"); w.Patch(jump);
                    }
                    else w.Patch(skip);
                    continue;
                }
                if (States.ContainsValue(line)) { w.Byte(States.First(k => k.Value == line).Key); continue; }
                int open = line.IndexOf('(');
                Require(open > 0 && line.EndsWith(");"), "Invalid render command " + line);
                string name = line[..open];
                string[] parts = Args(line[(open + 1)..^2]);
                int Arg(int j) => int.Parse(parts[j].Replace("\"", "").Replace("shape", ""), Inv);
                if (name == "bindTrack")
                {
                    w.Bind(parts[0], Arg(1)); continue;
                }
                if (name == "nopByte") { Require(Arg(0) > 55, "Expected an unknown opcode."); w.Byte(Arg(0)); continue; }
                int op = Array.IndexOf(Functions, name);
                if (name == "glColorMask")
                {
                    Require(parts.Length == 4 && parts.All(x => x is "GL_TRUE" or "GL_FALSE"), "Invalid color mask.");
                    w.Byte(36); foreach (var p in parts) w.Byte(p == "GL_TRUE" ? 0 : 255); continue;
                }
                Require(op > 0 && op is not (6 or 7 or 8 or 9 or 10), "Unknown render command " + line);
                w.Byte(op);
                void Count(int n) => Require(parts.Length == n, "Invalid argument count in " + line);
                switch (op)
                {
                    case 2: case 4: case 14: case 25: case 31: case 41: case 42: case 43: case 47: Count(1); w.Byte(Arg(0)); break;
                    case 3: case 5: case 44: Count(1); w.Half(Arg(0)); break;
                    case 53: Count(2); w.Half(Arg(0)); w.Half(Arg(1)); break;
                    case 28: Count(2); int test = Array.IndexOf(Tests, parts[0]); w.Byte(test < 0 ? Arg(0) : test); w.Byte(int.Parse(parts[1].Split('/')[0], Inv)); break;
                    case 32: Count(5); w.Byte(Arg(0) | Arg(1) << 2 | Arg(2) << 4 | Arg(3) << 6); w.Byte(Arg(4)); break;
                    case 33: case 36: Count(1); w.Word(uint.Parse(parts[0], Inv)); break;
                    default:
                        Count(op switch { 15 or 16 => 16, 17 or 18 or 49 => 3, 19 or 40 or 51 or 55 => 4, 20 or 21 or 22 or 39 or 50 or 52 or 54 => 1, _ => 0 });
                        foreach (var value in parts) w.Float(value);
                        break;
                }
            }
        }
        Block(depth);
        Require(i == lines.Length, "Unexpected block terminator " + Current());
        static string[] Args(string text) => string.IsNullOrWhiteSpace(text) ? [] : text.Split(',', StringSplitOptions.TrimEntries);
    }
}
public sealed class CodeWriter
{
    public List<byte> Bytes = [];
    public Dictionary<string, List<int>> Targets = [];
    public int Position => Bytes.Count;
    public int Reserve(int n) { int p = Position; Bytes.AddRange(new byte[n]); return p; }
    public void Byte(int value) => Bytes.Add(checked((byte)value));
    public void Word(uint value) => Bytes.AddRange(BitConverter.GetBytes(value));
    public void Short(int value) => Bytes.AddRange(BitConverter.GetBytes(checked((short)value)));
    public void Half(int value) => Bytes.AddRange(BitConverter.GetBytes(checked((ushort)value)));
    public void Float(string value) => Bytes.AddRange(BitConverter.GetBytes(float.Parse(value.TrimEnd('f'), CultureInfo.InvariantCulture)));
    public void Bind(string id, int offset)
    {
        Require(offset >= 0, "Negative animation operand.");
        if (!Targets.TryGetValue(id, out var list)) Targets[id] = list = [];
        list.Add(Position + 1 + offset);
    }
    public int JumpPlaceholder() { Byte(9); return Reserve(2); }
    public void Patch(int field)
    {
        var d = BitConverter.GetBytes(checked((short)(Position - field)));
        Bytes[field] = d[0]; Bytes[field + 1] = d[1];
    }
}
