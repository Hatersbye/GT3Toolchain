using System.Text.Json.Serialization;
namespace ModelSetTool;

// Absolute file addresses in the editor, signed displacements on disc.
public record Command(int Offset, byte Op, string Name, long[] Args, float[] Floats, int[] Targets)
{
    static readonly string[] Names = (
        "End|NOP|Call part|Call part 16|Shape|Shape 16|Switch|LOD|Jump|Jump 16|Cull points|Clip on|Push|Pop|Matrix mode|Load matrix|" +
        "Multiply matrix|Translate|Scale|Rotate|Rotate X|Rotate Y|Rotate Z|Depth on|Depth off|Depth function|Alpha on|Alpha off|Alpha function|Dest alpha on|Dest alpha off|Dest alpha mode|" +
        "Blend|Fog color|Save fog|Restore fog|Write mask|Z write off|Z write on|Depth offset|Depth bias|Texture base|Material base|Texture slot|Texture slot 16|Cull on|Cull off|Alpha fail|" +
        "NOP 30|Env point|Light B10|Light B10 vec|Morph|Draw morph|Light B00|Light B00 vec").Split('|');
    [JsonIgnore] public bool FallsThrough => Op is not (0 or 8 or 9) && (Op != 7 || Targets.Length == 0);
    [JsonIgnore] public int Next => Offset + 1 + Floats.Length * 4 + OpSize(Op, Targets.Length);
    static int OpSize(byte op, int n) => op switch
    {
        2 or 4 or 8 or 14 or 25 or 31 or 41 or 42 or 43 or 47 => 1,
        3 or 5 or 9 or 28 or 32 or 44 => 2,
        6 => 3 + n * 2,
        7 => 1 + n * 2,
        10 => 3,
        33 or 36 or 53 => 4,
        _ => 0
    };
    public static Command Read(Bin b, int pc)
    {
        byte op = b.B(pc);
        int p = pc + 1;
        long[] args = op switch
        {
            2 or 4 or 14 or 25 or 31 or 41 or 42 or 43 or 47 => [b.B(p)],
            3 or 5 or 44 => [b.H(p)],
            6 => [(short)b.H(p)],
            28 or 32 => [b.B(p), b.B(p + 1)],
            33 or 36 => [b.U(p)],
            53 => [b.H(p), b.H(p + 2)],
            _ => []
        };
        int f = op switch
        {
            7 or 19 or 40 or 51 or 55 => 4,
            10 => 3 * b.B(p),
            15 or 16 => 16,
            17 or 18 or 49 => 3,
            20 or 21 or 22 or 39 or 50 or 52 or 54 => 1,
            _ => 0
        };
        var values = b.Floats(p + (op == 10 ? 1 : 0), f);
        int n = op switch { 6 => b.B(p + 2), 7 => b.B(p + 16), 8 or 9 or 10 => 1, _ => 0 };
        int start = pc + 1 + OpSize(op, n) + 4 * f - n * (op == 8 ? 1 : 2);
        var targets = new int[n];
        for (int i = 0; i < n; i++, start += 2) targets[i] = start + (op == 8 ? (sbyte)b.B(start) : (short)b.H(start));
        return new(pc, op, Names.ElementAtOrDefault(op) ?? $"NOP {op:X2}", args, values, targets);
    }
    // Only replace instructions with identical operand layouts. Branch and track addresses stay valid.
    public Command[] Alternatives()
    {
        byte[] ops = Op switch
        {
            0x0F or 0x10 => [0x0F, 0x10],
            0x11 or 0x12 => [0x11, 0x12],
            0x14 or 0x15 or 0x16 => [0x14, 0x15, 0x16],
            0x17 or 0x18 => [0x17, 0x18],
            0x1A or 0x1B => [0x1A, 0x1B],
            0x1D or 0x1E => [0x1D, 0x1E],
            0x25 or 0x26 => [0x25, 0x26],
            0x2D or 0x2E => [0x2D, 0x2E],
            _ => []
        };
        return ops.Select(x => this with { Op = x, Name = Names[x] }).ToArray();
    }
    public void Write(Bin b, Command old)
    {
        bool supported = (Op == old.Op && Name == old.Name) || old.Alternatives().Any(c => c.Op == Op && c.Name == Name);
        Bin.Require(Offset == old.Offset && supported && Args.Length == old.Args.Length && Floats.Length == old.Floats.Length && Targets.Length == old.Targets.Length, "Keep the command layout and use a compatible opcode.");
        b.Byte(Offset, Op);
        int p = Offset + 1;
        checked
        {
            switch (Op)
            {
                case 6: BinaryPrimitives.WriteInt16LittleEndian(b.Slice(p, 2), (short)Args[0]); break;
                case 3:
                case 5:
                case 44:
                case 53:
                    for (int i = 0; i < Args.Length; i++) b.Half(p + 2 * i, (int)Args[i]); break;
                case 33: case 36: b.Word(p, (uint)Args[0]); break;
                default: for (int i = 0; i < Args.Length; i++) b.Byte(p + i, (int)Args[i]); break;
            }
            b.Vector(p + (Op == 10 ? 1 : 0), Floats, Floats.Length);
            int step = Op == 8 ? 1 : 2;
            for (int i = 0; i < Targets.Length; i++)
            {
                int q = Next - step * (Targets.Length - i);
                if (step == 1) { var d = (sbyte)(Targets[i] - q); b.Byte(q, unchecked((byte)d)); }
                else BinaryPrimitives.WriteInt16LittleEndian(b.Slice(q, 2), (short)(Targets[i] - q));
            }
        }
    }
}
public class Controls
{
    public static readonly string[] Names = ["Brake lamps", "Wheel 0", "Wheel 1", "Wheel 2", "Wheel 3", "Steering", "Active wing", "Pod tail", "Pod color", "Pod state", "Pod face"];
    public int Part, Shape = -1, Lod = 0, TextureBank = 0, MaterialBank, Variation = -1, Brake, Emotion, Previous, Hold, Lean;
    public int Face = -1;
    public bool Car = true, SkipCull, Interpolate = true, LoopKeys = true;
    public float[] Morphs = [0, .5f, .5f, .5f, .5f, .5f, 0];
    public double Seconds;
    public float ProjectedSize = 300;
    public Dictionary<int, int> Overrides = [];
    static readonly int[] Categories = [0, 4, 4, 4, 1, 1, 1, 2, 2, 2, 3];
    public (int Arm, float? Morph) Switch(int id)
    {
        int frame = (int)(Seconds * 60) % 48;
        int wave = frame <= 12 ? frame : frame <= 36 ? 24 - frame : frame - 48;
        (int arm, float? value) = !Car ? (0, (float?)null) : id switch
        {
            0 => (Brake, null),
            >= 1 and <= 6 => (0, Morphs[id]),
            7 => Lean == 0 ? (1, .5f + wave / 24f) : (0, .5f - Lean / 60f),
            8 => Hold > 24 ? (Categories[Previous], (Hold - 24) / 12f) : (Categories[Emotion], (24 - Hold) / 24f),
            9 => (Emotion, null),
            10 => (Face, null),
            _ => (0, null)
        };
        return (Overrides.GetValueOrDefault(id, arm), value);
    }
    public int Level(bool texture)
    {
        if (!texture && Lod >= 0) return Lod;
        if (texture && TextureBank >= 0) return TextureBank;
        float size = ProjectedSize;
        if (!texture && Car) return size > 220 ? 0 : size > 220 * .33f ? 1 : 2;
        int limit = texture ? 400 : 200;
        return (texture ? 1 : 0) + (size > limit ? 0 : size > limit / 2 ? 1 : size > limit / 4 ? 2 : 3);
    }
}

public record struct AlphaState(bool Test, int Function, int Reference, int Blend, int Fix);
public record Draw(int Shape, int Packet, Matrix4x4 Matrix, Matrix4x4 TextureMatrix, int Tex1, int Texture, int Material, float Weight, int NextShape, AlphaState Alpha);
public class Scene
{
    public List<Draw> Draws { get; } = [];
    public Dictionary<int, string> Trace { get; } = [];
    public Dictionary<int, Command> Executed { get; } = [];
    public List<string> Notes { get; } = [];
    public Scene(Model m, Controls s)
    {
        Bin b = m.File;
        if (s.Face < 0 && m.Tracks.Length != 0)
        {
            b = new((byte[])b.Data.Clone());
            foreach (var t in m.Tracks) t.Sample(b, s.Seconds);
        }
        // PGL modes 0/1/2 have independent modelview, projection and texture stacks.
        // The editor camera supplies its own projection.
        Matrix4x4[] matrices = [Matrix4x4.Identity, Matrix4x4.Identity, Matrix4x4.Identity];
        Stack<Matrix4x4>[] stacks = [new(), new(), new()];
        int mode = 0;
        float morph = s.Morphs[0];
        var alpha = new AlphaState(false, 6, 32, 0x44, 128);
        int slot = 0, texture = -1, material = -1, texBase = 0, matBase = 0, budget = 100000;
        var texBank = m.TextureBanks[Math.Min(m.TextureBanks.Length - 1, s.Level(true))];
        var matBank = m.MaterialBanks.ElementAtOrDefault(s.MaterialBank) ?? [];
        void DrawShape(int id, float weight = 0, int nextShape = -1)
        {
            if (!m.Shapes.TryGetValue(m.ShapeOffsets.ElementAtOrDefault(id), out var shape)) { Notes.Add($"Missing shape {id}"); return; }
            for (int i = 0; i < shape.Packets.Length; i++)
            {
                var packet = shape.Packets[i];
                if (packet.Texture != 0) texture = packet.Texture == 511 ? -2 - texBase : packet.Texture - 1;
                if (packet.Material != 0) material = packet.Material == 127 ? -2 - matBase : packet.Material - 1;
                Draws.Add(new(id, i, matrices[0], matrices[2], texBank.ElementAtOrDefault(slot), texture, matBank.ElementAtOrDefault(material), weight, nextShape, alpha));
                Bin.Require(Draws.Count < 100000, "Excessive draw count.");
            }
        }
        void Run(int part, int depth)
        {
            Bin.Require(depth < 64, "Recursive model program.");
            int pc = m.Parts.ElementAtOrDefault(part)?.Entry ?? 0;
            while (pc != 0)
            {
                Bin.Require(--budget > 0, "Model command loop exceeded preview budget.");
                var c = b == m.File ? m.Commands[pc] : Command.Read(b, pc);
                ref var matrix = ref matrices[mode];
                var stack = stacks[mode];
                var f = c.Floats;
                int a = unchecked((int)c.Args.FirstOrDefault());
                Trace[pc] = "●";
                Executed[pc] = c;
                int next = c.Next;
                switch (c.Op)
                {
                    case 0: return;
                    case 2: case 3: Run(a, depth + 1); break;
                    case 4: case 5: DrawShape(a, KeyWeight()); break;
                    case 6:
                        var (k, v) = s.Switch(a);
                        if (v != null) morph = Math.Clamp(v.Value, 0, 1);
                        if ((uint)k < c.Targets.Length) next = c.Targets[k];
                        Trace[pc] = ($"arm {k}" + (v == null ? "" : $" · {morph:0.###}"));
                        break;
                    case 7:
                        if (c.Targets.Length != 0) { int level = Math.Min(c.Targets.Length - 1, s.Level(false)); next = c.Targets[level]; Trace[pc] = $"LOD {level}"; }
                        break;
                    case 8: case 9: next = c.Targets[0]; break;
                    case 10: if (s.SkipCull) next = c.Targets[0]; break;
                    case 12: stack.Push(matrix); break;
                    case 13: if (stack.Count != 0) matrix = stack.Pop(); break;
                    case 14: if (a is >= 0 and <= 2) mode = a; break;
                    case 15:
                    case 16:
                        var local = new Matrix4x4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
                        matrix = c.Op == 15 ? local : local * matrix; break;
                    case 17: matrix = Matrix4x4.CreateTranslation(f[0], f[1], f[2]) * matrix; break;
                    case 18: matrix = Matrix4x4.CreateScale(f[0], f[1], f[2]) * matrix; break;
                    case 19:
                    case 20:
                    case 21:
                    case 22:
                        Vector3 axis = c.Op switch { 20 => Vector3.UnitX, 21 => Vector3.UnitY, 22 => Vector3.UnitZ, _ => new(f[1], f[2], f[3]) };
                        if (axis.LengthSquared() > 0) matrix = Matrix4x4.CreateFromAxisAngle(Vector3.Normalize(axis), f[0] * MathF.PI / 180) * matrix;
                        Trace[pc] = $"{f[0]:0.##}°"; break;
                    case 26: alpha = alpha with { Test = true }; break;
                    case 27: alpha = alpha with { Test = false }; break;
                    case 28: alpha = alpha with { Function = a, Reference = (int)c.Args[1] }; break;
                    case 32: alpha = alpha with { Blend = a, Fix = (int)c.Args[1] }; break;
                    case 41: texBase = a; break;
                    case 42: matBase = a; break;
                    case 43: case 44: slot = a; break;
                    case 52: morph = Math.Clamp(f[0], 0, 1); Trace[pc] = $"{morph:0.###}"; break;
                    case 53:
                        int n = (int)c.Args[1];
                        if (n == 0) break;
                        int index = Math.Min(n - 1, (int)(morph * n));
                        DrawShape(a + index, morph * n - index, index + 1 < n ? a + index + 1 : -1); Trace[pc] = $"#{a + index} · {morph * n - index:0.###}"; break;
                }
                pc = next;
            }
        }
        float KeyWeight() => s.LoopKeys && s.Seconds > 0 ? (float)(1 - Math.Abs(1 - s.Seconds % 2)) : morph;
        Run(s.Part, 0);
        if (s.Shape >= 0)
        {
            var active = Draws.Where(d => d.Shape == s.Shape).ToArray();
            Draws.Clear();
            if (active.Length > 0) Draws.AddRange(active.Take(m.Shapes[m.ShapeOffsets[s.Shape]].Packets.Length));
            else
            {
                var bind = Enumerable.Range(0, m.Parts.Length).OrderByDescending(i => i == s.Part)
                    .SelectMany(i => Flow.Walk(m, i)).FirstOrDefault(x => x.Shape == s.Shape);
                slot = bind?.Slot ?? 0; texture = (bind?.Texture ?? 0) - 1; material = (bind?.Material ?? 0) - 1;
                matrices[0] = matrices[2] = Matrix4x4.Identity;
                DrawShape(s.Shape, KeyWeight());
            }
        }
    }
}
