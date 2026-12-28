using System.Numerics;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <summary>Что нарисовано на картинке неба.</summary>
public enum SkyLayout
{
    /// <summary>Панорама 360×180, горизонт посередине.</summary>
    Sphere,
    /// <summary>Полоса на весь круг, горизонт у нижнего края.</summary>
    Strip,
    /// <summary>Обычный снимок: половина круга, вторая половина - его отражение.</summary>
    Photo,
    /// <summary>Уже в раскладке игры, две полосы друг под другом.</summary>
    Game,
    /// <summary>Шесть сторон куба на одной картинке, крестом 4 к 3.</summary>
    Cross,
}

/// <summary>
/// Перекладывает панораму на купол игры. Для каждой точки текстуры по модели купола находится направление взгляда,
/// и цвет берётся из панорамы в этом направлении. Отражение и разрез на две полосы получаются сами. Направления проверены в игре.
/// </summary>
public static class SkyPainter
{
    public static SkyLayout Guess(Picture p)
    {
        if (SkyCube.IsCross(p)) return SkyLayout.Cross;
        double ratio = (double)p.Width / p.Height;
        return ratio is > 1.95 and < 2.05 ? SkyLayout.Sphere : ratio >= 2.05 ? SkyLayout.Strip
            : ratio == 1 && p.Width >= 512 && BitOperations.IsPow2(p.Width) ? SkyLayout.Game : SkyLayout.Photo;
    }

    /// <summary>У игры дневные картинки 1024, ночные бывают 2048. Больше берём, только если в исходной есть детали.</summary>
    public static int SizeFor(Picture p, SkyLayout layout) => p.Width >= (layout is SkyLayout.Photo or SkyLayout.Game ? 1536 : 3072) ? 2048 : 1024;

    /// <param name="lift">На сколько градусов поднять горизонт картинки: самый низ неба закрыт холмами.</param>
    public static Picture Paint(IReadOnlyList<XacPart> dome, Picture source, SkyLayout layout, double lift, int size)
    {
        if (layout == SkyLayout.Game) return source.Resize(size, size);
        if (layout == SkyLayout.Cross) (source, layout) = (SkyCube.ToPanorama(SkyCube.Slice(source)), SkyLayout.Sphere);
        bool alpha = source.HasAlpha, photo = layout == SkyLayout.Photo;
        if (alpha) source = Premultiply(source);
        // Половина круга занимает всю ширину текстуры, лишние точки усредняем заранее
        int across = photo ? size : size * 2;
        if (source.Width > across) source = source.Resize(across, Math.Max(1, (int)((long)source.Height * across / source.Width)), wrap: false);
        double tall = layout == SkyLayout.Sphere ? 180 : Math.Min(90, (photo ? 180.0 : 360.0) * source.Height / source.Width);

        var pixels = new byte[size * size * 4];
        var done = new bool[size * size];
        foreach (var part in dome)
            for (int i = 0; i + 2 < part.Indices.Length; i += 3)
            {
                int ia = part.Indices[i], ib = part.Indices[i + 1], ic = part.Indices[i + 2];
                var (a, b, c) = (part.Uv[ia] * size, part.Uv[ib] * size, part.Uv[ic] * size);
                float area = Cross(b - a, c - a);
                if (MathF.Abs(area) < 1e-6f) continue;
                int left = Math.Max(0, (int)MathF.Floor(Min(a.X, b.X, c.X)) - 1), right = Math.Min(size - 1, (int)MathF.Ceiling(Max(a.X, b.X, c.X)) + 1);
                int top = Math.Max(0, (int)MathF.Floor(Min(a.Y, b.Y, c.Y)) - 1), bottom = Math.Min(size - 1, (int)MathF.Ceiling(Max(a.Y, b.Y, c.Y)) + 1);
                Parallel.For(top, bottom + 1, y =>
                {
                    for (int x = left; x <= right; x++)
                    {
                        if (done[y * size + x]) continue;
                        var p = new Vector2(x + 0.5f, y + 0.5f);
                        float u = Cross(b - p, c - p) / area, v = Cross(c - p, a - p) / area, w = 1 - u - v;
                        if (u < -0.001f || v < -0.001f || w < -0.001f) continue;
                        done[y * size + x] = true;
                        Sample(part.Positions[ia] * u + part.Positions[ib] * v + part.Positions[ic] * w, pixels, (y * size + x) * 4);
                    }
                });
            }
        Bleed(pixels, done, size);
        var result = new Picture(size, size, pixels);
        return alpha ? Unpremultiply(result) : result;

        void Sample(Vector3 to, byte[] into, int at)
        {
            double turn = Math.Atan2(to.X, to.Z) * 180 / Math.PI + 180; // 0..360, слева направо, как видит игрок
            double up = Math.Atan2(to.Y, Math.Sqrt(to.X * to.X + to.Z * to.Z)) * 180 / Math.PI - lift;
            double across = photo ? (turn < 180 ? turn : 360 - turn) / 180 : turn / 360;
            double down = layout == SkyLayout.Sphere ? (90 - up) / 180 : 1 - up / tall;
            double x = across * source.Width - 0.5, y = Math.Clamp(down * source.Height - 0.5, 0, source.Height - 1);
            int x0 = (int)Math.Floor(x), y0 = (int)y, y1 = Math.Min(y0 + 1, source.Height - 1);
            double fx = x - x0, fy = y - y0;
            int l = Column(x0), r = Column(x0 + 1);
            for (int c = 0; c < 4; c++)
            {
                double upper = Px(l, y0) * (1 - fx) + Px(r, y0) * fx, lower = Px(l, y1) * (1 - fx) + Px(r, y1) * fx;
                into[at + c] = (byte)(upper * (1 - fy) + lower * fy + 0.5);
                byte Px(int px, int py) => source.Pixels[(py * source.Width + px) * 4 + c];
            }
            int Column(int n) => photo ? Math.Clamp(n, 0, source.Width - 1) : (n % source.Width + source.Width) % source.Width;
        }
    }

    static float Cross(Vector2 a, Vector2 b) => a.X * b.Y - a.Y * b.X;
    static float Min(float a, float b, float c) => MathF.Min(a, MathF.Min(b, c));
    static float Max(float a, float b, float c) => MathF.Max(a, MathF.Max(b, c));

    /// <summary>Точки, которых нет на куполе, берут цвет соседей: иначе у краёв появилась бы кайма.</summary>
    static void Bleed(byte[] pixels, bool[] done, int size)
    {
        for (int round = 0; round < 8; round++)
        {
            var before = (bool[])done.Clone();
            Parallel.For(0, size, y =>
            {
                for (int x = 0; x < size; x++)
                {
                    int at = y * size + x;
                    if (before[at]) continue;
                    int from = y > 0 && before[at - size] ? at - size : y < size - 1 && before[at + size] ? at + size : x > 0 && before[at - 1] ? at - 1 : x < size - 1 && before[at + 1] ? at + 1 : -1;
                    if (from < 0) continue;
                    Buffer.BlockCopy(pixels, from * 4, pixels, at * 4, 4);
                    done[at] = true;
                }
            });
        }
        // Остальное в игре не видно. Прозрачность 255, чтобы непрозрачная панорама осталась непрозрачной
        for (int i = 0; i < done.Length; i++) if (!done[i]) pixels[i * 4 + 3] = 255;
    }

    internal static Picture Premultiply(Picture p)
    {
        var to = (byte[])p.Pixels.Clone();
        for (int i = 0; i < to.Length; i += 4) for (int c = 0; c < 3; c++) to[i + c] = (byte)((to[i + c] * to[i + 3] + 127) / 255);
        return p with { Pixels = to };
    }

    internal static Picture Unpremultiply(Picture p)
    {
        var to = p.Pixels;
        for (int i = 0; i < to.Length; i += 4)
            if (to[i + 3] is > 0 and < 255 and var a) for (int c = 0; c < 3; c++) to[i + c] = (byte)Math.Min(255, (to[i + c] * 255 + a / 2) / a);
        return p;
    }
}
