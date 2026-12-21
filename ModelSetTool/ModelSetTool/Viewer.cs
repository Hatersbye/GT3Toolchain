using System.Windows.Media;
using System.Windows.Media.Imaging;
using Tex1Tool;
namespace ModelSetTool;

// Software preview. Camera and all texture/matrix state are independent of the binary editor.
public sealed class Viewer(Model m)
{
    public Vector3 Center;
    public float Radius = 1, Yaw = .62f, Pitch = .46f, Zoom = 1, PanX, PanY;
    public bool Wire, Flat, NoTextures;
    public int Triangles;
    public string? Warning;
    readonly Dictionary<int, TextureSet> sets = [];
    readonly Dictionary<(int, int, int, int), Raster> images = [];
    readonly Dictionary<(int, int, int, int, double), Raster?> frame = [];
    public Raster? Texture(int p, int index, Controls s)
    {
        if (p == 0 || index < 0) return null;
        var key = (p, index, s.Variation, s.Face);
        if (images.TryGetValue(key, out var hit)) return hit;
        var frameKey = (p, index, s.Variation, s.Face, s.Seconds);
        if (frame.TryGetValue(frameKey, out var raster)) return raster;
        try
        {
            if (!sets.TryGetValue(p, out var set))
            {
                if (sets.Count >= 3) sets.Remove(sets.Keys.First());
                set = sets[p] = new(m.Texture(p));
            }
            if (index >= set.Textures.Count) return null;
            var t = set.Textures[index];
            Layer layer = t.Layers[0];
            var variation = set.Variations.ElementAtOrDefault(s.Variation);
            if (variation != null && variation.TryGetValue(index, out var palette))
                layer = t.Layers.First(l => l.Animation == null && l.Palette == palette);
            bool animated = t.Layers.Any(l => l.Animation != null && l.Palette == layer.Palette && (s.Face < 0 || l.Animation.Id == s.Face));
            if (!animated || s.Face >= 0) raster = set.Render(t, layer, 0, s.Face, s.Seconds);
            else
            {
                // The car's -1 selection advances all channels. A Tex1 editor normally solos one ID.
                var channels = set.Channels.Where(c => c.Keys.Count != 0).ToArray();
                var colors = set.Colors(t, layer);
                foreach (var group in channels.GroupBy(c => c.Id))
                {
                    var cur = set.Colors(t, layer, group.Key, s.Seconds);
                    for (int i = 0; i < colors.Length; i++)
                        if (group.Any(c => c.Contains(set.ColorOffset(layer, i)))) colors[i] = cur[i];
                }
                var level = t.Levels[0]; int units = GS.Units(t.Format);
                raster = new(level.Width, level.Height, new uint[level.Width * level.Height]);
                for (int i = 0; i < raster.Pixels.Length; i++) raster.Pixels[i] = colors[set.Map.Read(set.Data, level.Address(t.Format, i), units)];
            }
            if (!animated)
            {
                if (images.Count > 128) images.Clear();
                images[key] = raster;
            }
        }
        catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) { Warning = ex.Message; }
        return frame[frameKey] = raster;
    }
    Geometry Mesh(Draw d) => m.Meshes[m.Shapes[m.ShapeOffsets[d.Shape]].Packets[d.Packet].Data];
    public GifTag? PreviewTag;
    public Dictionary<int, GifTag> ShapePreview = [];
    Vector3[] Positions(Draw d, Geometry g, bool interpolate)
    {
        if (!interpolate || g.End.Length == 0 || d.Weight <= 0) return g.Vertices;
        return g.Vertices.Select((v, i) => Vector3.Lerp(v, g.End[i], d.Weight)).ToArray();
    }
    public void Fit(Scene scene)
    {
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        foreach (var d in scene.Draws)
            foreach (var pos in Mesh(d).Vertices)
            {
                var v = Vector3.Transform(pos, d.Matrix);
                if (!float.IsFinite(v.LengthSquared())) continue;
                min = Vector3.Min(min, v); max = Vector3.Max(max, v);
            }
        Center = Vector3.Zero; Radius = 1;
        if (min.X <= max.X) { Center = (min + max) * .5f; Radius = Math.Max(.00001f, (max - min).Length() * .5f); }
        Zoom = 1; PanX = PanY = 0;
    }
    int w, h;
    float[] depth = [];
    uint[] pixels = [];
    WriteableBitmap? screen;
    record struct Vertex(Vector3 Pos, Vector2 UV, Vector4 Color, Vector3 Normal);
    static Vector4 Color4(float[] f) => new(f[0], f[1], f[2], f[3]);
    static Vector3 Color3(float[] f) => new(f[0], f[1], f[2]);
    static readonly Vector3 Light = Vector3.Normalize(new(.12f, .6f, 1f));
    static readonly Vector3 Half = Vector3.Normalize(Light + Vector3.UnitZ);
    static Vector4 Shade(Vector4 color, Vector3 normal, Material? mat)
    {
        normal = Vector3.Normalize(normal);
        if (normal.Z < 0) normal = -normal;
        var diffuse = mat == null ? new Vector4(.65f, .81f, .96f, 1) : Color4(mat.Diffuse);
        float lambert = Math.Max(0, Vector3.Dot(normal, Light));
        Vector3 rgb = new(diffuse.X, diffuse.Y, diffuse.Z);
        rgb *= .47f + .72f * lambert;
        if (mat != null)
            rgb += Color3(mat.Ambient) * .16f + Color3(mat.Emission) + Color3(mat.Specular) * MathF.Pow(Math.Max(0, Vector3.Dot(normal, Half)), Math.Max(1, mat.Shininess));
        return color * new Vector4(rgb, diffuse.W);
    }
    public BitmapSource Render(Scene scene, Controls s, int width, int height)
    {
        Triangles = 0; Warning = null; frame.Clear();
        if (screen == null || width != w || height != h)
        {
            w = width; h = height;
            pixels = new uint[w * h]; depth = new float[w * h];
            screen = new(w, h, 96, 96, PixelFormats.Bgr32, null);
        }
        Array.Clear(depth);
        for (int y = 0; y < h; y++)
        {
            int k = 13 * y / h;
            Array.Fill(pixels, 0x101C30u + 0x010101u * (uint)k, y * w, w);
            if (y % 24 == 0) for (int x = 0; x < w; x += 24) pixels[y * w + x] += 0x0D1115;
        }
        var view = Matrix4x4.CreateTranslation(-Center) * Matrix4x4.CreateScale(1 / Radius) * Matrix4x4.CreateRotationY(Yaw) * Matrix4x4.CreateRotationX(Pitch);
        List<(Vertex a, Vertex b, Vertex c, Raster? tex, GifTag tag, AlphaState alpha)> transparent = [];
        float focus = Math.Min(w, h) * 1.42f * Zoom;
        foreach (var d in scene.Draws)
        {
            var g = Mesh(d);
            if (g.Vertices.Length == 0) continue;
            var tag = PreviewTag != null && PreviewTag.Offset == g.Tag?.Offset ? PreviewTag : ShapePreview.GetValueOrDefault(g.Data) ?? g.Tag;
            var mat = m.Materials.GetValueOrDefault(d.Material);
            var tex = !NoTextures && tag?.TME == true && g.Coords.Length != 0 ? Texture(d.Tex1, d.Texture, s) : null;
            var vertices = Positions(d, g, s.Interpolate);
            var vs = new Vertex[vertices.Length];
            var modelView = d.Matrix * view;
            for (int i = 0; i < vs.Length; i++)
            {
                var v = Vector3.Transform(vertices[i], modelView);
                float z = 3.4f - v.Z;
                Vector4 c = Vector4.One;
                if (g.Color is { } stream)
                {
                    int q = stream.Offset + i * 4; var b = m.File;
                    c = new(b.B(q) / 255f, b.B(q + 1) / 255f, b.B(q + 2) / 255f, Math.Min(1, b.B(q + 3) / 128f));
                }
                var normal = g.Normal == null ? Vector3.Zero : Vector3.TransformNormal(g.Normals[i], modelView);
                var uv = Vector2.Transform(g.Coords.ElementAtOrDefault(i), d.TextureMatrix);
                vs[i] = new(new(w * (.5f + PanX) + focus * v.X / z, h * (.5f + PanY) - focus * v.Y / z, 1 / z), uv, c, normal);
            }
            for (int j = 0; j < g.Indices.Length; j += 3)
            {
                int i0 = g.Indices[j], i1 = g.Indices[j + 1], i2 = g.Indices[j + 2];
                var a = vs[i0]; var b = vs[i1]; var c = vs[i2];
                if (Math.Min(a.Pos.Z, Math.Min(b.Pos.Z, c.Pos.Z)) <= 0) continue;
                var n = Vector3.Cross(Vector3.TransformNormal(vertices[i1] - vertices[i0], modelView), Vector3.TransformNormal(vertices[i2] - vertices[i0], modelView));
                if (n.LengthSquared() < 1e-18f) continue;
                if (Flat || g.Normal == null || tag?.IIP == false) a.Normal = b.Normal = c.Normal = n;
                if ((m.Shapes[m.ShapeOffsets[d.Shape]].Mode & 31) == 5 && mat != null)
                {
                    var color = Color4(mat.Diffuse);
                    a.Color *= color; b.Color *= color; c.Color *= color;
                }
                else
                {
                    a.Color = Shade(a.Color, a.Normal, mat); b.Color = Shade(b.Color, b.Normal, mat); c.Color = Shade(c.Color, c.Normal, mat);
                }
                if (tag?.IIP == false) a.Color = b.Color = c.Color;
                if (tag?.ABE == true) transparent.Add((a, b, c, tex, tag, d.Alpha));
                else Triangle(a, b, c, tex, tag, d.Alpha);
                Triangles++;
            }
        }
        foreach (var t in transparent.OrderBy(t => t.a.Pos.Z + t.b.Pos.Z + t.c.Pos.Z))
            Triangle(t.a, t.b, t.c, t.tex, t.tag, t.alpha);
        screen.WritePixels(new(0, 0, w, h), pixels, w * 4, 0);
        return screen;
    }
    void Triangle(Vertex a, Vertex b, Vertex c, Raster? tex, GifTag? tag, AlphaState state)
    {
        var u = a.Pos; var v = b.Pos; var t = c.Pos;
        int left = Math.Max(0, (int)MathF.Min(u.X, MathF.Min(v.X, t.X))), top = Math.Max(0, (int)MathF.Min(u.Y, MathF.Min(v.Y, t.Y)));
        int right = Math.Min(w - 1, (int)MathF.Max(u.X, MathF.Max(v.X, t.X))), bottom = Math.Min(h - 1, (int)MathF.Max(u.Y, MathF.Max(v.Y, t.Y)));
        float area = (v.Y - t.Y) * (u.X - t.X) + (t.X - v.X) * (u.Y - t.Y);
        if (!float.IsFinite(area) || Math.Abs(area) < .0001f) return;
        float ax = (v.Y - t.Y) / area, ay = (t.X - v.X) / area, bx = (t.Y - u.Y) / area, by = (u.X - t.X) / area;
        float aa = Math.Abs(ax) + Math.Abs(ay), bb = Math.Abs(bx) + Math.Abs(by), cc = Math.Abs(ax + bx) + Math.Abs(ay + by);
        for (int y = top; y <= bottom; y++) for (int x = left; x <= right; x++)
            {
                float p = ax * (x + .5f - t.X) + ay * (y + .5f - t.Y), q = bx * (x + .5f - t.X) + by * (y + .5f - t.Y), r = 1 - p - q;
                if (p < 0 || q < 0 || r < 0) continue;
                bool line = Wire && (p < aa * .7f || q < bb * .7f || r < cc * .7f);
                p *= u.Z; q *= v.Z; r *= t.Z;
                int dst = y * w + x;
                float z = p + q + r;
                if (z <= depth[dst]) continue;
                Vector4 col = (a.Color * p + b.Color * q + c.Color * r) / z;
                if (tex != null)
                {
                    var uv = (a.UV * p + b.UV * q + c.UV * r) / z;
                    int ix = (int)((uv.X - MathF.Floor(uv.X)) * tex.Width), iy = (int)((uv.Y - MathF.Floor(uv.Y)) * tex.Height);
                    if ((uint)ix >= tex.Width || (uint)iy >= tex.Height) continue;
                    uint raw = tex.Pixels[iy * tex.Width + ix];
                    col *= new Vector4(raw & 255, (raw >> 8) & 255, (raw >> 16) & 255, raw >> 24) / 255;
                }
                if (tag?.FGE == true) col = Vector4.Lerp(col, new(.24f, .34f, .46f, col.W), Math.Clamp((1 / z - 2.8f) * .24f, 0, .55f));
                if (line) col = new(.24f, .96f, .9f, 1);
                col = Vector4.Clamp(col, Vector4.Zero, Vector4.One);
                if (state.Test && !line)
                {
                    int av = (int)MathF.Round(col.W * 128), refValue = state.Reference;
                    if (!(state.Function switch { 0 => false, 2 => av < refValue, 3 => av <= refValue, 4 => av == refValue, 5 => av >= refValue, 6 => av > refValue, 7 => av != refValue, _ => true })) continue;
                }
                if (tag?.ABE != true) col.W = 1;
                if (tag?.AA1 == true)
                {
                    float edge = Math.Min(p / (u.Z * aa), Math.Min(q / (v.Z * bb), r / (t.Z * cc)));
                    col.W *= Math.Clamp(.5f + edge, 0, 1);
                }
                if (tag?.ABE == true && state.Blend != 0x44 && !line)
                {
                    uint d = pixels[dst]; Vector3 dest = new Vector3((d >> 16) & 255, (d >> 8) & 255, d & 255) / 255;
                    Vector3 src = new(col.X, col.Y, col.Z);
                    Vector3 Term(int shift) => ((state.Blend >> shift) & 3) switch { 0 => src, 1 => dest, _ => Vector3.Zero };
                    float factor = ((state.Blend >> 4) & 3) switch { 0 => col.W, 1 => 1, 2 => state.Fix / 128f, _ => 0 };
                    col = new(Vector3.Clamp((Term(0) - Term(2)) * factor + Term(6), Vector3.Zero, Vector3.One), col.W);
                }
                else if ((tag?.ABE == true || tag?.AA1 == true) && col.W < 1)
                {
                    if (col.W < .01f) continue;
                    uint d = pixels[dst];
                    col = Vector4.Lerp(new Vector4((d >> 16) & 255, (d >> 8) & 255, d & 255, 255) / 255f, col, col.W);
                }
                if (col.W >= .999f) depth[dst] = z;
                pixels[dst] = ((uint)(col.X * 255) << 16) | ((uint)(col.Y * 255) << 8) | (uint)(col.Z * 255);
            }
    }
}
