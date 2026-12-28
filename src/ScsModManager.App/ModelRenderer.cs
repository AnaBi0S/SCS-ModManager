using System.Numerics;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <summary>Картинка с уменьшенными копиями, чтобы вдали не рябило.</summary>
public sealed class Texture
{
    readonly List<Picture> _levels = [];

    public Texture(Picture picture)
    {
        for (_levels.Add(picture); picture.Width > 1 || picture.Height > 1; _levels.Add(picture)) picture = Half(picture);
    }

    public int Width => _levels[0].Width;
    public int Height => _levels[0].Height;

    static Picture Half(Picture p)
    {
        int w = Math.Max(1, p.Width / 2), h = Math.Max(1, p.Height / 2);
        var to = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Min(x * 2, p.Width - 1), x1 = Math.Min(x0 + 1, p.Width - 1), y0 = Math.Min(y * 2, p.Height - 1), y1 = Math.Min(y0 + 1, p.Height - 1);
                for (int c = 0; c < 4; c++)
                    to[(y * w + x) * 4 + c] = (byte)((p.Pixels[(y0 * p.Width + x0) * 4 + c] + p.Pixels[(y0 * p.Width + x1) * 4 + c]
                        + p.Pixels[(y1 * p.Width + x0) * 4 + c] + p.Pixels[(y1 * p.Width + x1) * 4 + c] + 2) / 4);
            }
        return new(w, h, to);
    }

    /// <param name="density">Сколько точек картинки приходится на одну точку экрана по площади.</param>
    /// <returns>Красный, зелёный, синий, прозрачность, от 0 до 1.</returns>
    public Vector4 Sample(Vector2 uv, float density)
    {
        int level = density <= 1 ? 0 : Math.Min((int)(0.5f * MathF.Log2(density) + 0.3f), _levels.Count - 1);
        var p = _levels[level];
        float x = (uv.X - MathF.Floor(uv.X)) * p.Width - 0.5f, y = (uv.Y - MathF.Floor(uv.Y)) * p.Height - 0.5f;
        int x0 = (int)MathF.Floor(x), y0 = (int)MathF.Floor(y);
        float fx = x - x0, fy = y - y0;
        int x1 = x0 + 1 >= p.Width ? 0 : x0 + 1, y1 = y0 + 1 >= p.Height ? 0 : y0 + 1;
        if (x0 < 0) x0 = p.Width - 1;
        if (y0 < 0) y0 = p.Height - 1;
        return Vector4.Lerp(Vector4.Lerp(At(x0, y0), At(x1, y0), fx), Vector4.Lerp(At(x0, y1), At(x1, y1), fx), fy) / 255f;

        Vector4 At(int a, int b)
        {
            int i = (b * p.Width + a) * 4;
            return new(p.Pixels[i + 2], p.Pixels[i + 1], p.Pixels[i], p.Pixels[i + 3]);
        }
    }
}

/// <param name="Frames">Сколько кадров по стороне у картинки с анимацией, показывается первый.</param>
public sealed record ModelPart(XacPart Mesh, IReadOnlyDictionary<TextureKind, Texture> Maps, bool AlphaTest, bool AlphaBlend, bool TwoSided, int Frames)
{
    /// <summary>В какую сторону обход треугольника смотрит наружу. Берётся из нормалей самой модели.</summary>
    public float Winding { get; } = Outside(Mesh);

    static float Outside(XacPart m)
    {
        float sum = 0;
        for (int i = 0; i + 2 < m.Indices.Length; i += 3)
        {
            int a = m.Indices[i], b = m.Indices[i + 1], c = m.Indices[i + 2];
            sum += Vector3.Dot(Vector3.Cross(m.Positions[b] - m.Positions[a], m.Positions[c] - m.Positions[a]), m.Normals[a] + m.Normals[b] + m.Normals[c]);
        }
        return sum < 0 ? -1 : 1;
    }
}

/// <param name="Key">Пока он тот же, поворот камеры сохраняется.</param>
public sealed record ModelScene(string Key, IReadOnlyList<ModelPart> Parts, Vector3 Center, float Radius)
{
    /// <param name="find">Картинка по имени из модели, null - такой нет.</param>
    public static ModelScene Build(string key, XacModel model, Func<string, Picture?> find)
    {
        var used = model.Parts.Where(p => p.Material >= 0 && p.Material < model.Materials.Count).ToList();
        // Части без картинки цвета служебные, если у других частей она есть
        if (used.Any(HasColor)) used = [.. used.Where(HasColor)];
        if (used.Count == 0) throw new ModException(L.T("В этой модели нечего показывать"));
        var textures = used.SelectMany(p => model.Materials[p.Material].Textures.Values).Distinct(StringComparer.OrdinalIgnoreCase)
            .AsParallel().Select(n => (n, find(n))).Where(p => p.Item2 != null).ToDictionary(p => p.n, p => new Texture(p.Item2!), StringComparer.OrdinalIgnoreCase);
        var parts = used.Select(p =>
        {
            var m = model.Materials[p.Material];
            return new ModelPart(p, m.Textures.Where(t => textures.ContainsKey(t.Value)).ToDictionary(t => t.Key, t => textures[t.Value]),
                m.AlphaTest, m.AlphaBlend, m.Effect.StartsWith("Foliage", StringComparison.OrdinalIgnoreCase), FramesOf(m.Effect));
        }).ToList();
        Vector3 low = new(float.MaxValue), high = new(float.MinValue);
        foreach (var v in used.SelectMany(p => p.Positions)) (low, high) = (Vector3.Min(low, v), Vector3.Max(high, v));
        return new(key, parts, (low + high) / 2, Math.Max((high - low).Length() / 2, 0.01f));

        bool HasColor(XacPart p) => model.Materials[p.Material].Textures.ContainsKey(TextureKind.Color);
    }

    /// <summary>Film_8x8_12fps.fx: картинка разбита на 8x8 кадров.</summary>
    static int FramesOf(string effect) =>
        effect.Split('_') is ["Film", var size, ..] && int.TryParse(size.Split('x')[0], out int n) && n is > 0 and <= 64 ? n : 1;
}

/// <param name="Yaw">Поворот вокруг здания, радианы.</param>
/// <param name="Pan">Сдвиг в долях меньшей стороны окна.</param>
public readonly record struct ModelCamera(float Yaw, float Pitch, float Zoom, Vector2 Pan)
{
    public static readonly ModelCamera Start = new(0.65f, 0.42f, 1f, Vector2.Zero);
}

/// <summary>
/// Рисует модель на процессоре по тем же формулам, что шейдеры игры Blinn.fx и Ambient.fx: цвет, карта нормалей, блеск, затенение
/// по второй развёртке и ночной свет. Сила солнца, луны и окон подобрана на глаз, теней нет.
/// </summary>
public static class ModelRenderer
{
    sealed record Light(Vector3 Direction, Vector3 Sun, Vector3 Sky, float Windows, Vector3 Top, Vector3 Bottom);

    static readonly Light Day = new(Vector3.Normalize(new(0.55f, 0.75f, 0.4f)), new(0.95f, 0.91f, 0.82f), new(0.50f, 0.54f, 0.60f), 0,
        new(0.55f, 0.68f, 0.82f), new(0.80f, 0.85f, 0.88f));
    static readonly Light Night = new(Vector3.Normalize(new(-0.4f, 0.8f, 0.45f)), new(0.20f, 0.24f, 0.36f), new(0.20f, 0.24f, 0.36f), 1,
        new(0.03f, 0.04f, 0.09f), new(0.09f, 0.11f, 0.19f));

    readonly record struct Point(float X, float Y, float Iz);

    /// <param name="fine">Вдвое больше точек с усреднением: края гладкие, но вчетверо дольше.</param>
    public static Picture Render(ModelScene scene, ModelCamera camera, int width, int height, bool night, bool fine)
    {
        if (!fine) return Draw(scene, camera, width, height, night);
        return Shrink(Draw(scene, camera, width * 2, height * 2, night));
    }

    static Picture Shrink(Picture p)
    {
        int w = p.Width / 2, h = p.Height / 2;
        var to = new byte[w * h * 4];
        Parallel.For(0, h, y =>
        {
            for (int x = 0; x < w; x++)
                for (int c = 0; c < 4; c++)
                {
                    int i = (y * 2 * p.Width + x * 2) * 4 + c;
                    to[(y * w + x) * 4 + c] = (byte)((p.Pixels[i] + p.Pixels[i + 4] + p.Pixels[i + p.Width * 4] + p.Pixels[i + p.Width * 4 + 4] + 2) / 4);
                }
        });
        return new(w, h, to);
    }

    static Picture Draw(ModelScene scene, ModelCamera camera, int width, int height, bool night)
    {
        const float away = 3.2f; // камера всегда снаружи модели, приближение меняет только увеличение
        var light = night ? Night : Day;
        var back = new Vector3(MathF.Sin(camera.Yaw) * MathF.Cos(camera.Pitch), MathF.Sin(camera.Pitch), MathF.Cos(camera.Yaw) * MathF.Cos(camera.Pitch));
        var forward = -back;
        var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, forward));
        var up = Vector3.Cross(forward, right);
        var eye = scene.Center + back * scene.Radius * away;
        float side = Math.Min(width, height), focus = side / 2 * MathF.Sqrt(away * away - 1) * camera.Zoom;
        float cx = width / 2f + camera.Pan.X * side, cy = height / 2f + camera.Pan.Y * side;

        var points = scene.Parts.Select(p =>
        {
            var to = new Point[p.Mesh.Positions.Length];
            for (int i = 0; i < to.Length; i++)
            {
                var v = p.Mesh.Positions[i] - eye;
                float iz = 1 / Vector3.Dot(v, forward);
                to[i] = new(cx + Vector3.Dot(v, right) * focus * iz, cy - Vector3.Dot(v, up) * focus * iz, iz);
            }
            return to;
        }).ToArray();

        var pixels = new byte[width * height * 4];
        var depth = new float[width * height];
        int bands = Math.Min(height, Environment.ProcessorCount * 4);
        Parallel.For(0, bands, band =>
        {
            int from = height * band / bands, to = height * (band + 1) / bands;
            for (int y = from; y < to; y++)
            {
                var sky = Vector3.Lerp(light.Top, light.Bottom, (y + 0.5f) / height);
                for (int x = 0; x < width; x++) Put(pixels, (y * width + x) * 4, sky);
            }
            foreach (bool blend in new[] { false, true })
                for (int i = 0; i < points.Length; i++)
                    if (scene.Parts[i].AlphaBlend == blend) Part(scene.Parts[i], points[i], from, to);
        });
        return new(width, height, pixels);

        void Part(ModelPart part, Point[] at, int from, int to)
        {
            var m = part.Mesh;
            Texture? Map(TextureKind kind) => part.Maps.GetValueOrDefault(kind);
            Texture? color = Map(TextureKind.Color), ambient = m.Uv2 == null ? null : Map(TextureKind.Ambient), bump = Map(TextureKind.Bump),
                shine = Map(TextureKind.Specular), lamps = light.Windows > 0 ? Map(TextureKind.Emissive) : null;
            for (int t = 0; t + 2 < m.Indices.Length; t += 3)
            {
                int ia = m.Indices[t], ib = m.Indices[t + 1], ic = m.Indices[t + 2];
                Point a = at[ia], b = at[ib], c = at[ic];
                int y0 = Math.Max(from, (int)MathF.Ceiling(Math.Min(a.Y, Math.Min(b.Y, c.Y)) - 0.5f)), y1 = Math.Min(to - 1, (int)MathF.Floor(Math.Max(a.Y, Math.Max(b.Y, c.Y)) - 0.5f));
                if (y0 > y1) continue;
                int x0 = Math.Max(0, (int)MathF.Ceiling(Math.Min(a.X, Math.Min(b.X, c.X)) - 0.5f)), x1 = Math.Min(width - 1, (int)MathF.Floor(Math.Max(a.X, Math.Max(b.X, c.X)) - 0.5f));
                if (x0 > x1) continue;
                float area = (b.X - a.X) * (c.Y - a.Y) - (c.X - a.X) * (b.Y - a.Y);
                if (Math.Abs(area) < 1e-6f) continue;
                Vector3 pa = m.Positions[ia], e1 = m.Positions[ib] - pa, e2 = m.Positions[ic] - pa;
                bool behind = Vector3.Dot(Vector3.Cross(e1, e2) * part.Winding, eye - pa) < 0;
                if (behind && !part.TwoSided) continue;

                Vector2 ua = m.Uv[ia], ub = m.Uv[ib], uc = m.Uv[ic], d1 = ub - ua, d2 = uc - ua;
                float det = d1.X * d2.Y - d2.X * d1.Y, uvArea = Math.Abs(det / area) / (part.Frames * part.Frames), uv2Area = 0;
                Vector3 tangent = Vector3.Zero, binormal = Vector3.Zero;
                if (Math.Abs(det) > 1e-12f) (tangent, binormal) = ((e1 * d2.Y - e2 * d1.Y) / det, (e2 * d1.X - e1 * d2.X) / det);
                if (ambient != null)
                {
                    Vector2 q1 = m.Uv2![ib] - m.Uv2[ia], q2 = m.Uv2[ic] - m.Uv2[ia];
                    uv2Area = Math.Abs((q1.X * q2.Y - q2.X * q1.Y) / area);
                }
                float Density(Texture? x, float s) => x == null ? 0 : s * x.Width * x.Height;
                float dc = Density(color, uvArea), da = Density(ambient, uv2Area), db = Density(bump, uvArea), ds = Density(shine, uvArea), dl = Density(lamps, uvArea);

                for (int y = y0; y <= y1; y++)
                    for (int x = x0; x <= x1; x++)
                    {
                        float px = x + 0.5f, py = y + 0.5f;
                        float wb = ((px - a.X) * (c.Y - a.Y) - (c.X - a.X) * (py - a.Y)) / area, wc = ((b.X - a.X) * (py - a.Y) - (px - a.X) * (b.Y - a.Y)) / area, wa = 1 - wb - wc;
                        if (wa < 0 || wb < 0 || wc < 0) continue;
                        float iz = wa * a.Iz + wb * b.Iz + wc * c.Iz;
                        int k = y * width + x;
                        if (iz <= depth[k]) continue;
                        (wa, wb, wc) = (wa * a.Iz / iz, wb * b.Iz / iz, wc * c.Iz / iz);
                        var uv = (ua * wa + ub * wb + uc * wc) / part.Frames;
                        var paint = color?.Sample(uv, dc) ?? new Vector4(0.7f, 0.7f, 0.7f, 1);
                        if (part.AlphaTest && paint.W < 0.5f) continue;

                        var normal = Unit(m.Normals[ia] * wa + m.Normals[ib] * wb + m.Normals[ic] * wc);
                        if (behind) normal = -normal;
                        if (bump != null && det != 0)
                        {
                            var n = bump.Sample(uv, db) * 2 - Vector4.One;
                            normal = Unit(Unit(tangent - normal * Vector3.Dot(tangent, normal)) * n.X + Unit(binormal - normal * Vector3.Dot(binormal, normal)) * n.Y + normal * Math.Max(n.Z, 0.05f));
                        }
                        var own = new Vector3(paint.X, paint.Y, paint.Z);
                        var shade = light.Sky;
                        if (ambient != null) shade *= Rgb(ambient.Sample(m.Uv2![ia] * wa + m.Uv2[ib] * wb + m.Uv2[ic] * wc, da));
                        var result = own * (shade + light.Sun * Math.Max(0, Vector3.Dot(normal, light.Direction)));
                        if (shine != null)
                        {
                            var half = Unit(light.Direction + Unit(eye - (pa + e1 * wb + e2 * wc)));
                            result += Rgb(shine.Sample(uv, ds)) * light.Sun * MathF.Pow(Math.Clamp(4 * Vector3.Dot(normal, half) - 3, 0, 1), 20);
                        }
                        if (lamps != null) result += Rgb(lamps.Sample(uv, dl)) * light.Windows;
                        if (part.AlphaBlend)
                            result = Vector3.Lerp(new Vector3(pixels[k * 4 + 2], pixels[k * 4 + 1], pixels[k * 4]) / 255f, result, paint.W);
                        else depth[k] = iz;
                        Put(pixels, k * 4, result);
                    }
            }
        }
    }

    static Vector3 Rgb(Vector4 v) => new(v.X, v.Y, v.Z);
    static Vector3 Unit(Vector3 v) => v.LengthSquared() > 1e-12f ? Vector3.Normalize(v) : v;

    static void Put(byte[] pixels, int at, Vector3 c)
    {
        c = Vector3.Clamp(c, Vector3.Zero, Vector3.One) * 255;
        (pixels[at], pixels[at + 1], pixels[at + 2], pixels[at + 3]) = ((byte)(c.Z + 0.5f), (byte)(c.Y + 0.5f), (byte)(c.X + 0.5f), 255);
    }
}
