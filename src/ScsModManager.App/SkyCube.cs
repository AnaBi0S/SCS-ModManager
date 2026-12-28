using System.Text.RegularExpressions;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <summary>
/// Небо из шести сторон куба. Порядок сторон везде один: круг слева направо NX, PZ, PX, NZ, потом верх PY и низ NY.
/// Верх стоит над PZ и касается его нижним краем, как на обычной развёртке крестом.
/// </summary>
public static partial class SkyCube
{
    public const int Top = 4, Bottom = 5, MaxSide = 1024;
    public static readonly string[] Codes = ["NX", "PZ", "PX", "NZ", "PY", "NY"];

    /// <summary>Место на развёртке 4×3.</summary>
    public static readonly (int Column, int Row)[] Places = [(0, 1), (1, 1), (2, 1), (3, 1), (1, 0), (1, 2)];

    // Слова у разных программ значат разное, поэтому порядок потом проверяется по краям картинок
    static readonly string[][] Words =
    [
        ["nx", "negx", "xneg", "left", "lf", "lt"], ["pz", "posz", "zpos", "front", "ft", "fr"], ["px", "posx", "xpos", "right", "rt"], ["nz", "negz", "zneg", "back", "bk"],
        ["py", "posy", "ypos", "up", "top"], ["ny", "negy", "yneg", "down", "dn", "bottom"],
    ];

    [GeneratedRegex("[A-Z]+(?![a-z])|[A-Z]?[a-z]+")]
    private static partial Regex Word();

    /// <summary>Сторона по имени файла: sky_nx, SkyPosX, sunset-front. Null, если непонятно.</summary>
    public static int? SideOf(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        var words = Word().Matches(name).Select(m => m.Value.ToLowerInvariant()).ToList();
        for (int i = words.Count - 1; i >= 0; i--)
            foreach (var word in i > 0 ? [words[i], words[i - 1] + words[i]] : new[] { words[i] })
                if (Array.FindIndex(Words, w => w.Contains(word)) is >= 0 and var side) return side;
        return null;
    }

    public static Picture Load(string file)
    {
        var p = Picture.Load(file);
        if (p.Width != p.Height) throw new ModException(L.F($"«{Path.GetFileName(file)}» не квадратная, а у куба все стороны квадратные"));
        return p.Width > MaxSide ? p.Resize(MaxSide, MaxSide) : p;
    }

    /// <summary>Похожа ли картинка на развёртку крестом: 4 к 3, а углы пустые. У обычного фото углы не однотонные.</summary>
    public static bool IsCross(Picture p)
    {
        if (Math.Abs(p.Width * 3 - p.Height * 4) > 12 || p.Width < 256) return false;
        return Empty(0, 0) && Empty(3, 0) && Empty(0, 2) && Empty(3, 2);

        bool Empty(int column, int row)
        {
            int side = p.Width / 4, first = At(1, 1);
            for (int y = 1; y < 8; y++)
                for (int x = 1; x < 8; x++)
                    for (int c = 0; c < 4; c++) if (Math.Abs(p.Pixels[At(x, y) + c] - p.Pixels[first + c]) > 6) return false;
            return true;
            int At(int x, int y) => ((row * p.Height / 3 + y * side / 8) * p.Width + column * side + x * side / 8) * 4;
        }
    }

    public static Picture[] Slice(Picture cross)
    {
        int side = Math.Max(1, cross.Width / 4);
        if (cross.Height != side * 3 || cross.Width != side * 4) cross = cross.Resize(side * 4, side * 3);
        return [.. Places.Select(place =>
        {
            var part = new byte[side * side * 4];
            for (int y = 0; y < side; y++) Array.Copy(cross.Pixels, ((place.Row * side + y) * cross.Width + place.Column * side) * 4, part, y * side * 4, side * 4);
            var p = new Picture(side, side, part);
            return side > MaxSide ? p.Resize(MaxSide, MaxSide) : p;
        })];
    }

    /// <summary>Панорама 360×180. Стороны идут подряд от левого края.</summary>
    /// <param name="sides">Низ может быть пустым, в игре его закрывает земля.</param>
    public static Picture ToPanorama(IReadOnlyList<Picture?> sides)
    {
        bool alpha = sides.Any(s => s is { HasAlpha: true });
        var faces = sides.Select(s => s != null && alpha ? SkyPainter.Premultiply(s) : s).ToArray();
        int width = faces.Max(f => f?.Width ?? 0) * 4, height = width / 2;
        var pixels = new byte[width * height * 4];
        Parallel.For(0, height, y =>
        {
            double up = Math.PI / 2 - (y + 0.5) / height * Math.PI, rise = Math.Tan(up);
            for (int x = 0; x < width; x++)
            {
                double ring = (x + 0.5) / width * 4;
                int side = Math.Min(3, (int)ring);
                double turn = (ring - side - 0.5) * Math.PI / 2, high = rise / Math.Cos(turn);
                double across, down;
                if (Math.Abs(high) <= 1) (across, down) = (Math.Tan(turn), -high);
                else
                {
                    double around = (ring - 1.5) * Math.PI / 2, far = 1 / Math.Abs(rise); // от середины PZ вправо
                    (side, across, down) = (up > 0 ? Top : Bottom, far * Math.Sin(around), (up > 0 ? 1 : -1) * far * Math.Cos(around));
                }
                int at = (y * width + x) * 4;
                if (faces[side] is { } face) Sample(face, (across + 1) / 2, (down + 1) / 2, pixels, at);
                else pixels[at + 3] = 255;
            }
        });
        var result = new Picture(width, height, pixels);
        return alpha ? SkyPainter.Unpremultiply(result) : result;
    }

    static void Sample(Picture p, double u, double v, byte[] into, int at)
    {
        double x = Math.Clamp(u * p.Width - 0.5, 0, p.Width - 1), y = Math.Clamp(v * p.Height - 0.5, 0, p.Height - 1);
        int x0 = (int)x, y0 = (int)y, x1 = Math.Min(x0 + 1, p.Width - 1), y1 = Math.Min(y0 + 1, p.Height - 1);
        double fx = x - x0, fy = y - y0;
        for (int c = 0; c < 4; c++)
        {
            into[at + c] = (byte)((Px(x0, y0) * (1 - fx) + Px(x1, y0) * fx) * (1 - fy) + (Px(x0, y1) * (1 - fx) + Px(x1, y1) * fx) * fy + 0.5);
            byte Px(int px, int py) => p.Pixels[(py * p.Width + px) * 4 + c];
        }
    }

    /// <summary>Сходятся ли края: средняя разница цвета на стыках круга и на стыках верха, 0..255.</summary>
    public static (double Ring, double Top) Seams(IReadOnlyList<Picture?> s)
    {
        double ring = 0;
        for (int i = 0; i < 4; i++) ring += Differ(Edge(s[i]!, 'R'), Edge(s[(i + 1) % 4]!, 'L'));
        var top = s[Top]!;
        return (ring / 4, (Differ(Edge(top, 'L'), Edge(s[0]!, 'T')) + Differ(Edge(top, 'B'), Edge(s[1]!, 'T'))
            + Differ(Flip(Edge(top, 'R')), Edge(s[2]!, 'T')) + Differ(Flip(Edge(top, 'T')), Edge(s[3]!, 'T'))) / 4);
    }

    public static bool Fits(IReadOnlyList<Picture?> s) => Seams(s) is { Ring: < 6, Top: < 10 };

    /// <summary>Подбирает порядок сторон и поворот верха по краям. Без явной выгоды оставляет как есть.</summary>
    public static Picture?[] Arrange(IReadOnlyList<Picture?> given)
    {
        var best = given.ToArray();
        double start = Total(best), least = start;
        foreach (var order in new int[][] { [0, 1, 2, 3], [0, 1, 3, 2], [0, 2, 1, 3], [0, 2, 3, 1], [0, 3, 1, 2], [0, 3, 2, 1] })
        {
            var top = given[Top]!;
            var bottom = given[Bottom];
            for (int turn = 0; turn < 4; turn++)
            {
                Picture?[] next = [given[order[0]], given[order[1]], given[order[2]], given[order[3]], top, bottom];
                if (Total(next) is var total && total < least) (best, least) = (next, total);
                top = Turned(top);
            }
        }
        return least < start * 0.6 ? best : given.ToArray();

        static double Total(Picture?[] s) { var (ring, top) = Seams(s); return ring + top; }
    }

    /// <summary>Поворот на четверть по часовой стрелке.</summary>
    public static Picture Turned(Picture p)
    {
        int n = p.Width;
        var to = new byte[p.Pixels.Length];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) Buffer.BlockCopy(p.Pixels, ((n - 1 - x) * n + y) * 4, to, (y * n + x) * 4, 4);
        return p with { Pixels = to };
    }

    /// <summary>64 точки вдоль края, слева направо или сверху вниз.</summary>
    static int[][] Edge(Picture p, char edge) => [.. Enumerable.Range(0, 64).Select(i =>
    {
        int along = (i * 2 + 1) * p.Width / 128, last = p.Width - 1;
        var (x, y) = edge switch { 'L' => (0, along), 'R' => (last, along), 'T' => (along, 0), _ => (along, last) };
        int at = (y * p.Width + x) * 4;
        return new int[] { p.Pixels[at], p.Pixels[at + 1], p.Pixels[at + 2], p.Pixels[at + 3] };
    })];

    static int[][] Flip(int[][] edge) => [.. edge.Reverse()];
    static double Differ(int[][] a, int[][] b) => a.Zip(b, (p, q) => p.Zip(q, (m, n) => Math.Abs(m - n)).Sum() / 3.0).Average();
}
