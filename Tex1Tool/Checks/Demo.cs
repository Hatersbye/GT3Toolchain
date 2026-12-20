using Tex1Tool;

// A small original signal display. Different silhouettes are all palette states
// of one bitmap. Two side indicators follow eight of the same eleven IDs.
internal static class Demo
{
    const uint Sky = 0xffefdf44, Amber = 0xff58bdff, Mint = 0xffa3ed42, Coral = 0xff7780ff;
    static Raster Panel(int id, int key)
    {
        const int w = 96, h = 48;
        uint[] pixels = new uint[w * h];
        uint color = (id % 4) switch { 0 => Sky, 1 => Amber, 2 => Mint, _ => Coral };
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int dx = Math.Abs(2 * x - 95) / 2, dy = Math.Abs(2 * y - 47) / 2;
                int cx = Math.Max(0, dx - 34), cy = Math.Max(0, dy - 10);
                int radius = cx * cx + cy * cy;
                if (radius > 169) continue;
                uint background = radius > 120 || dx >= 45 || dy >= 21 ? 0xff48311e : 0xff281708;
                int pupil = dx - 17 - (key == 1 ? 2 : 0);
                int ey = y - 18;
                bool eye = (id % 5) switch
                {
                    0 => pupil * pupil * 2 + ey * ey <= 40,
                    1 => Math.Abs(ey + 4 - Math.Abs(pupil)) <= 1 && Math.Abs(pupil) <= 6,
                    2 => Math.Abs(pupil) <= 7 && Math.Abs(ey + pupil / 2) <= 2,
                    3 => Math.Abs(pupil * pupil + ey * ey - 25) <= 12,
                    _ => Math.Abs(ey) <= 1 && Math.Abs(pupil) <= 6
                };
                if (key == 2) eye = Math.Abs(ey) <= 1 && Math.Abs(pupil) <= 5;
                bool mouth = (id % 3) switch
                {
                    0 => dx < 11 && Math.Abs(y - 34 + dx * dx / 22) <= 1,
                    1 => dx < 8 && Math.Abs(y - 30 - dx * dx / 20) <= 1,
                    _ => dx * dx + (y - 32) * (y - 32) <= 16
                };
                bool strip = dx > 34 && dx < 41 && y >= 21 && y <= 29 && (y - 21) % 3 != 2 && key != 2;
                pixels[y * w + x] = eye || mouth ? color : strip ? Amber : background;
            }
        return new(w, h, pixels);
    }
    static Raster Light(int n, bool mirror)
    {
        uint[] a = new uint[32 * 16];
        for (int i = 0; i < a.Length; i++)
        {
            int x = mirror ? 31 - i % 32 : i % 32, y = i / 32;
            a[i] = x / 6 <= n && x % 6 < 4 && y >= 2 && y < 14 ? (n > 3 ? Amber : Mint) : 0xff281708;
        }
        return new(32, 16, a);
    }
    public static TextureSet Create()
    {
        var panel = new Source { Base = Panel(0, 0), Format = GS.T8, Mips = 1 };
        panel.Variations.Add(Panel(5, 1));
        var left = new Source { Base = Light(2, false), Format = GS.T4 };
        var right = new Source { Base = Light(2, true), Format = GS.T4, SharePrevious = true };
        // Two slots, each with a base and a variation, share one 8x8 CLUT upload.
        left.Variations.Add(Light(4, false));
        right.Variations.Add(Light(4, true));
        for (ushort id = 0; id < 11; id++)
        {
            panel.Clips.Add(new(id, 1, [Panel(id, 0), Panel(id, 1), Panel(id, 2)], 0.35f));
            if (id >= 8) continue;
            left.Clips.Add(new(id, 1, [Light(id % 3, false), Light(id % 3 + 2, false)], 0.3f));
            right.Clips.Add(new(id, 1, [Light(id % 3, true), Light(id % 3 + 2, true)], 0.3f));
        }
        var result = Builder.Build([panel, left, right], false);
        return new TextureSet(result.Data);
    }
}
