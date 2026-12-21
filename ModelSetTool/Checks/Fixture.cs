using System.Numerics;
using ModelSetTool;

static class Fixture
{
    // A rotating display cube with a flat billboard for its second LOD.
    public static Model Create(byte[] texture)
    {
        Bin b = new(new byte[0x1000 + texture.Length]);
        b.Word(0, 0x314d5447);
        b.Word(4, 0x120000);
        int[] counts = [1, 2, 1, 1, 1, 1], tables = [64, 68, 128, 76, 96, 80, 84, 288];
        for (int i = 0; i < counts.Length; i++) b.Half(16 + 2 * i, counts[i]);
        for (int i = 0; i < tables.Length; i++) b.Pointer(32 + 4 * i, tables[i]);
        b.Pointer(64, 384); b.Pointer(68, 640); b.Pointer(72, 736); b.Pointer(76, 4096); b.Pointer(80, 76); b.Pointer(84, 208);
        b.Float(108, 2);
        for (int i = 0; i < 2; i++)
        {
            int p = 128 + 80 * i;
            b.Vector(p, [.2f, .2f, .2f, 1], 4);
            b.Vector(p + 16, [1, i == 0 ? 1 : .55f, i == 0 ? 1 : .4f, 1], 4);
            b.Vector(p + 32, [.1f, .1f, .1f, 1], 4); b.Float(p + 64, 18);
        }
        b.Word(288, 1); b.Pointer(292, 320);
        b.Half(320, 2); b.Half(322, 1); b.Float(324, 35); b.Pointer(336, 386);
        b.Byte(384, 12); b.Byte(385, 21); b.Byte(390, 43);
        int pc = 392;
        for (int id = 0; id <= 10; id++, pc += 6)
        {
            b.Byte(pc, 6); b.Half(pc + 1, id); b.Byte(pc + 3, 1); b.Half(pc + 4, 2);
        }
        b.Byte(pc, 7); b.Float(pc + 13, 2); b.Byte(pc + 17, 2);
        b.Half(pc + 18, 4); b.Half(pc + 20, 6);
        pc += 22;
        for (int i = 0; i < 2; i++, pc += 4)
        {
            b.Byte(pc, 4); b.Byte(pc + 1, i); b.Byte(pc + 2, 13);
            int p = i == 0 ? 640 : 736, count = i == 0 ? 6 : 1;
            b.Word(p, 0xAB00); b.Byte(p + 8, 5); b.Half(p + 10, count); b.Half(p + 12, count * 4); b.Half(p + 14, count * 2);
            for (int j = 0; j < count; j++)
            {
                int entry = p + 16 + 8 * j, start = 1024 + j * 128;
                b.Word(entry, (uint)(start - p + 0xAB00)); b.Half(entry + 4, 8); b.Half(entry + 6, 513);
            }
        }
        Vector3[] face = [new(-1, 1, 1), new(-1, -1, 1), new(1, 1, 1), new(1, -1, 1)];
        for (int j = 0; j < 6; j++)
        {
            int p = 1024 + 128 * j;
            b.Word(p, 0x6C01C0C0); b.Word(p + 4, 0x8004); b.Word(p + 8, 0x300E4000); b.Word(p + 12, 0x412);
            b.Word(p + 20, 0x6202C040); b.Word(p + 24, 0x601); b.Word(p + 28, 0x6804C000);
            var mat = j < 4 ? Matrix4x4.CreateRotationY(j * MathF.PI / 2) : Matrix4x4.CreateRotationX((j == 4 ? 1 : -1) * MathF.PI / 2);
            for (int i = 0; i < 4; i++)
            {
                var v = Vector3.Transform(face[i], mat);
                b.Vector(p + 32 + i * 12, [v.X, v.Y, v.Z], 3);
            }
            b.Word(p + 80, 0x7404C040); b.Vector(p + 84, [0, 0, 0, 1, 1, 0, 1, 1], 8);
        }
        texture.CopyTo(b.Data, 4096);
        return new Model(b.Data);
    }
}
