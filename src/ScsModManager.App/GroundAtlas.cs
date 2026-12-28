using System.Xml.Linq;
using ScsModManager.Core;

namespace ScsModManager.App;

public enum GroundMaterialKind { Grass, Dirt, Sand, Rock }

public sealed record GroundMaterial(Picture Color, Picture? Normal);

/// <param name="Repeat">Размер рисунка: 2, 4, 8 или 16. Больше - крупнее и реже повтор.</param>
/// <param name="OwnColor">0 - цвет игры, 1 - цвет своей картинки.</param>
/// <param name="HalfDetail">
/// При пределе 2048 игра оставляет от плитки 16 точек из 32. Мелочь усредняется заранее, чтобы не превращалась в рябь.
/// </param>
public sealed record GroundRecipe(IReadOnlyDictionary<GroundMaterialKind, GroundMaterial> Materials, int Repeat, double OwnColor, bool HalfDetail);

/// <summary>
/// Раскладывает обычные бесшовные картинки по атласу земли: 64x64 плитки по 32 точки, соседство описано в TileMatching.xml.
/// Перенесено из reference\GroundBuilder.cs, правила смешивания те же.
/// </summary>
public sealed class GroundAtlas
{
    const int N = 2048, T = 32, C = 64, Materials = 4;
    public static readonly string[] Maps = ["Alpine", "Desert", "Lush", "Savannah", "Temperate", "TemperateRiver", "Tundra"];
    const string Folder = @"Data\Graphics\Textures\Environment";

    readonly string _root;
    readonly int[] _a = new int[C * C], _b = new int[C * C];
    readonly bool[] _used = new bool[C * C], _left = new bool[C * C], _right = new bool[C * C], _top = new bool[C * C], _bottom = new bool[C * C];

    sealed record Tile(float[] Color, float[] ColorEdge, float[] Normal, float[] NormalEdge, float[] Mean);
    public sealed record Prepared(int Size, float OwnColor, bool Half, IReadOnlyList<object?> Tiles);

    public static string ColorPath(string map) => $@"{Folder}\SC5T_{map}.png";
    public static string BumpPath(string map) => $@"{Folder}\SC5T_{map}_bump.png";
    public static bool IsGround(string path) => Path.GetFileName(path).StartsWith("SC5T_", StringComparison.OrdinalIgnoreCase);

    public GroundAtlas(string gameRoot)
    {
        _root = gameRoot;
        Array.Fill(_a, -1);
        Array.Fill(_b, -1);
        var file = Path.Combine(gameRoot, "Data", "TileMatching.xml");
        try
        {
            foreach (var terrain in XDocument.Parse(File.ReadAllText(file).Trim()).Root!.Elements("Terrain"))
            {
                int type = Int(terrain, "terraintype");
                Group(terrain, type, type);
                foreach (var t in terrain.Elements("TransitionTo")) Group(t, type, Int(t, "terraintype"));
            }
        }
        catch (Exception e) when (e is System.Xml.XmlException or FormatException or ArgumentNullException)
        {
            throw new ModException(L.T("Не удалось прочитать раскладку земли TileMatching.xml"), e);
        }
    }

    static int Int(XElement e, string name) => int.Parse((string)e.Attribute(name)!);

    static int MaterialOf(int terrain) => terrain switch
    {
        1 or 3 => (int)GroundMaterialKind.Grass,
        0 => (int)GroundMaterialKind.Dirt,
        9 or 14 => (int)GroundMaterialKind.Sand,
        11 or 18 => (int)GroundMaterialKind.Rock,
        _ => -1,
    };

    void Group(XElement parent, int a, int b)
    {
        foreach (var e in parent.Elements())
        {
            var set = new HashSet<int>();
            void Add(XElement t) => set.Add(Int(t, "row") * C + Int(t, "column"));
            switch (e.Name.LocalName)
            {
                case "Tile": Add(e); break;
                case "MatchedSet": foreach (var t in e.Elements("Tile")) Add(t); break;
                case "MacroTile":
                    int row = Int(e, "row"), column = Int(e, "column");
                    for (int i = 0; i < Int(e, "height"); i++)
                        for (int j = 0; j < Int(e, "width"); j++)
                            if (row + i < C && column + j < C) set.Add((row + i) * C + column + j);
                    break;
            }
            foreach (int s in set.Where(s => s is >= 0 and < C * C))
            {
                _used[s] = true;
                if (_a[s] < 0 && _b[s] < 0) (_a[s], _b[s]) = (MaterialOf(a), MaterialOf(b));
                // Край, за которым окажется неизвестная плитка, должен сходиться с любой
                _left[s] |= s % C == 0 || !set.Contains(s - 1);
                _right[s] |= s % C == C - 1 || !set.Contains(s + 1);
                _top[s] |= !set.Contains(s - C);
                _bottom[s] |= !set.Contains(s + C);
            }
        }
    }

    public static bool HasOnlyGround(ModInfo mod) => mod.Files.Count > 0 && mod.Files.All(IsGround);

    public static Prepared Prepare(GroundRecipe recipe)
    {
        if (recipe.Materials.Count == 0) throw new ModException(L.T("Выберите хотя бы одну картинку"));
        int p = recipe.Repeat * 64;
        var tiles = new Tile?[Materials];
        Parallel.ForEach(recipe.Materials, m =>
        {
            var source = Seamless.Channels(m.Value.Color, p);
            var color = (float[])source.Clone();
            var blurred = Seamless.Blur(color, p, Math.Max(12, p / 16));
            var mean = Mean(color);
            // Крупные светлые и тёмные пятна выдали бы повтор рисунка
            for (int i = 0; i < color.Length; i++)
            {
                float average = Math.Max(mean[i % 3], 1);
                color[i] = Math.Clamp(color[i] * MathF.Pow(average / Math.Max(blurred[i], 1), 0.75f) / average, 0, 4);
            }
            var (x, y) = CalmSpot(color, p);
            var normal = m.Value.Normal is { } n ? Seamless.Relief(n, p) : Seamless.NormalFromColor(source, p);
            tiles[(int)m.Key] = new(color, Edge(color, p, x, y), normal, Edge(normal, p, x, y), mean);
        });
        return new(p, (float)Math.Clamp(recipe.OwnColor, 0, 1), recipe.HalfDetail, tiles);
    }

    public (Picture Color, Picture Bump) Original(string map) =>
        (Load(ColorPath(map)), Load(BumpPath(map)));

    /// <summary>Земля включённого мода, подогнанная под размер игры.</summary>
    public static Picture LoadLive(string file) => Picture.Load(file).Resize(N, N);

    Picture Load(string path)
    {
        var file = Path.Combine(_root, path);
        if (!File.Exists(file)) throw new ModException(L.F($"В игре нет картинки {path}"));
        var p = Picture.Load(file);
        return p is { Width: N, Height: N } ? p : throw new ModException(L.F($"{path}: ожидался размер {N}×{N}"));
    }

    /// <summary>Файлы одной карты: цвет и рельеф.</summary>
    public IEnumerable<(string Path, byte[] Png)> Files(string map, Prepared prepared)
    {
        var (color, bump) = Build(map, prepared);
        yield return (ColorPath(map), color.ToPng(Picture.PngHasAlpha(Path.Combine(_root, ColorPath(map)))));
        yield return (BumpPath(map), bump.ToPng(Picture.PngHasAlpha(Path.Combine(_root, BumpPath(map)))));
    }

    public (Picture Color, Picture Bump) Build(string map, Prepared prepared)
    {
        var (original, originalBump) = Original(map);
        byte[] ca = (byte[])original.Pixels.Clone(), ba = (byte[])originalBump.Pixels.Clone();
        int p = prepared.Size;
        var tex = prepared.Tiles.Cast<Tile?>().ToArray();
        var col = new float[N * N * 3];
        for (int i = 0; i < N * N; i++) (col[i * 3], col[i * 3 + 1], col[i * 3 + 2]) = (ca[i * 4 + 2], ca[i * 4 + 1], ca[i * 4]);
        float[] low = TileBlur(col, 9), near = TileBlur(col, 2);

        // У саванны и тундры остаётся свой цвет
        float blend = map is "Savannah" or "Tundra" ? 0 : prepared.OwnColor;
        int[] ma = [.. _a.Select(m => Real(map, m))], mb = [.. _b.Select(m => Real(map, m))];

        var sums = new double[Materials, 4];
        for (int t = 0; t < C * C; t++)
            if (_used[t] && ma[t] >= 0 && ma[t] == mb[t])
                for (int y = 0; y < T; y += 2)
                    for (int x = 0; x < T; x += 2)
                    {
                        int i = ((t / C * T + y) * N + t % C * T + x) * 3;
                        for (int c = 0; c < 3; c++) sums[ma[t], c] += col[i + c];
                        sums[ma[t], 3]++;
                    }
        var game = new float[Materials][];
        for (int m = 0; m < Materials; m++)
            if (sums[m, 3] > 0) game[m] = [(float)(sums[m, 0] / sums[m, 3]), (float)(sums[m, 1] / sums[m, 3]), (float)(sums[m, 2] / sums[m, 3])];

        Parallel.For(0, C * C, t =>
        {
            if (!_used[t]) return;
            Span<float> w = stackalloc float[Materials], rgb = stackalloc float[3], nrm = stackalloc float[3];
            for (int y = 0; y < T; y++)
                for (int x = 0; x < T; x++)
                {
                    int px = t % C * T + x, py = t / C * T + y, i = (py * N + px) * 3, k = (py * N + px) * 4;
                    float sum = 0;
                    for (int m = 0; m < Materials; m++)
                    {
                        w[m] = 0;
                        if (game[m] == null || !(ma[t] == m || mb[t] == m || ma[t] < 0 || mb[t] < 0)) continue;
                        float dr = near[i] - game[m][0], dg = near[i + 1] - game[m][1], db = near[i + 2] - game[m][2], q = dr * dr + dg * dg + db * db + 30;
                        sum += w[m] = 1 / (q * q);
                    }
                    if (sum <= 0) continue;
                    float edge = 99;
                    if (_left[t]) edge = Math.Min(edge, x);
                    if (_right[t]) edge = Math.Min(edge, T - 1 - x);
                    if (_top[t]) edge = Math.Min(edge, y);
                    if (_bottom[t]) edge = Math.Min(edge, T - 1 - y);
                    float e = Math.Clamp((edge - 0.5f) / 4f, 0, 1);
                    e = e * e * (3 - 2 * e);
                    int si = (py % p * p + px % p) * 3, ci = (y * T + x) * 3;
                    rgb.Clear();
                    nrm.Clear();
                    for (int m = 0; m < Materials; m++)
                    {
                        if (w[m] <= 0) continue;
                        float v = w[m] / sum;
                        if (tex[m] is not { } own)
                        {
                            for (int c = 0; c < 3; c++) { rgb[c] += v * col[i + c]; nrm[c] += v * ba[k + 2 - c]; }
                            continue;
                        }
                        float light = Lum(game[m]) / Math.Max(1, Lum(own.Mean)); // яркость всегда остаётся игровой
                        for (int c = 0; c < 3; c++)
                        {
                            float target = game[m][c] * (1 - blend) + own.Mean[c] * light * blend;
                            float vary = MathF.Pow(Math.Clamp(low[i + c] / Math.Max(game[m][c], 1), 0.5f, 2f), 0.7f);
                            rgb[c] += v * target * vary * (own.ColorEdge[ci + c] * (1 - e) + own.Color[si + c] * e);
                            nrm[c] += v * (own.NormalEdge[ci + c] * (1 - e) + own.Normal[si + c] * e);
                        }
                    }
                    for (int c = 0; c < 3; c++)
                    {
                        ca[k + 2 - c] = (byte)Math.Clamp(rgb[c] + 0.5f, 0, 255);
                        ba[k + 2 - c] = (byte)Math.Clamp(nrm[c] + 0.5f, 0, 255);
                    }
                }
        });
        if (prepared.Half) { Halve(ca); Halve(ba); }
        return (new(N, N, ca), new(N, N, ba));
    }

    /// <summary>Цельный кусок травы 8x8 плиток с той чёткостью, какую покажет игра.</summary>
    public static Picture GrassSample(Picture atlas, bool half)
    {
        const int top = 24 * T, size = 8 * T;
        var part = new byte[size * size * 4];
        for (int y = 0; y < size; y++) Array.Copy(atlas.Pixels, (top + y) * N * 4, part, y * size * 4, size * 4);
        var sample = new Picture(size, size, part);
        return half ? sample.Resize(size / 2, size / 2) : sample;
    }

    /// <summary>
    /// Куски чужой готовой земли по материалам: цвет и рельеф. Null, если материал на этой карте не изменён или его нет.
    /// Исходных картинок в готовой земле нет, поэтому берутся плитки, где этот материал один.
    /// </summary>
    public IReadOnlyList<(Picture Color, Picture Bump)?> Samples(string map, Picture color, Picture bump)
    {
        var game = Original(map).Color;
        return [.. Enumerable.Range(0, Materials).Select(m =>
        {
            var (at, k) = Spot(map, m);
            if (k == 0) return ((Picture, Picture)?)null;
            var now = Crop(color, at, k);
            return Differ(now, Crop(game, at, k)) < 3 ? null : (now, Crop(bump, at, k));
        })];
    }

    /// <summary>Самый большой цельный квадрат плиток из одного материала. Размер 0, если такого нет.</summary>
    (int At, int Size) Spot(string map, int material)
    {
        bool Pure(int s) => _used[s] && Real(map, _a[s]) == material && Real(map, _b[s]) == material;
        foreach (int k in new[] { 8, 4, 2, 1 })
            for (int row = 0; row + k <= C; row++)
                for (int column = 0; column + k <= C; column++)
                {
                    bool whole = true;
                    for (int i = 0; i < k * k && whole; i++)
                    {
                        int s = (row + i / k) * C + column + i % k;
                        whole = Pure(s) && (i % k == 0 || !_left[s]) && (i < k || !_top[s]);
                    }
                    if (whole) return (row * C + column, k);
                }
        return (0, 0);
    }

    static Picture Crop(Picture atlas, int at, int k)
    {
        int size = k * T, left = at % C * T, top = at / C * T;
        var part = new byte[size * size * 4];
        for (int y = 0; y < size; y++) Array.Copy(atlas.Pixels, ((top + y) * N + left) * 4, part, y * size * 4, size * 4);
        return new(size, size, part);
    }

    /// <summary>Средняя разница цвета. Половинный размер, потому что при обычной чёткости и нетронутые плитки сглажены.</summary>
    static double Differ(Picture a, Picture b)
    {
        var (p, q) = (a.Resize(a.Width / 2, a.Height / 2).Pixels, b.Resize(b.Width / 2, b.Height / 2).Pixels);
        long sum = 0;
        for (int i = 0; i < p.Length; i++) if (i % 4 != 3) sum += Math.Abs(p[i] - q[i]);
        return sum / (p.Length * 0.75);
    }

    /// <summary>«Трава» пустыни на самом деле песок.</summary>
    static int Real(string map, int m) => map == "Desert" && m == (int)GroundMaterialKind.Grass ? (int)GroundMaterialKind.Sand : m;

    static void Halve(byte[] a) => Parallel.For(0, N / 2, y =>
    {
        for (int x = 0; x < N / 2; x++)
            for (int c = 0; c < 3; c++)
            {
                int i = (y * 2 * N + x * 2) * 4 + c;
                a[i] = a[i + 4] = a[i + N * 4] = a[i + N * 4 + 4] = (byte)((a[i] + a[i + 4] + a[i + N * 4] + a[i + N * 4 + 4] + 2) / 4);
            }
    });

    static float Lum(float[] c) => 0.30f * c[0] + 0.59f * c[1] + 0.11f * c[2];

    static float[] Mean(float[] s)
    {
        double r = 0, g = 0, b = 0;
        int n = s.Length / 3;
        for (int i = 0; i < n; i++) { r += s[i * 3]; g += s[i * 3 + 1]; b += s[i * 3 + 2]; }
        return [(float)(r / n), (float)(g / n), (float)(b / n)];
    }

    /// <summary>Размытие внутри каждой плитки: соседи по атласу в игре рядом не стоят.</summary>
    static float[] TileBlur(float[] s, int r)
    {
        float[] a = new float[s.Length], b = new float[s.Length];
        Pass(s, a, 1, N);
        Pass(a, b, N, 1);
        return b;

        void Pass(float[] from, float[] to, int step, int line) => Parallel.For(0, N, j =>
        {
            for (int i = 0; i < N; i++)
            {
                int start = i / T * T, lo = Math.Max(start, i - r), hi = Math.Min(start + T - 1, i + r);
                for (int c = 0; c < 3; c++)
                {
                    float v = 0;
                    for (int q = lo; q <= hi; q++) v += from[(j * line + q * step) * 3 + c];
                    to[(j * line + i * step) * 3 + c] = v / (hi - lo + 1);
                }
            }
        });
    }

    /// <summary>Кусок в одну плитку, который повторяется без шва. К нему сходятся открытые края всех плиток.</summary>
    static float[] Edge(float[] s, int p, int ox, int oy)
    {
        const int fade = 8;
        var o = new float[T * T * 3];
        for (int y = 0; y < T; y++)
            for (int x = 0; x < T; x++)
                for (int c = 0; c < 3; c++)
                {
                    float wx = x < fade ? (x + .5f) / fade : 1, wy = y < fade ? (y + .5f) / fade : 1;
                    float At(int a, int b) => s[(b % p * p + a % p) * 3 + c];
                    int x0 = ox + x, y0 = oy + y;
                    o[(y * T + x) * 3 + c] = At(x0, y0) * wx * wy + At(x0 + T, y0) * (1 - wx) * wy + At(x0, y0 + T) * wx * (1 - wy) + At(x0 + T, y0 + T) * (1 - wx) * (1 - wy);
                }
        return o;
    }

    /// <summary>Самое ровное место рисунка.</summary>
    static (int X, int Y) CalmSpot(float[] s, int p)
    {
        var mean = Mean(s);
        var soft = Seamless.Blur(s, p, 2);
        double best = double.MaxValue;
        (int, int) spot = (0, 0);
        for (int y = 0; y < p; y += 8)
            for (int x = 0; x < p; x += 8)
            {
                double e = 0;
                for (int j = 0; j < T + 8; j += 3)
                    for (int i = 0; i < T + 8; i += 3)
                        for (int c = 0; c < 3; c++)
                        {
                            double d = soft[((y + j) % p * p + (x + i) % p) * 3 + c] - mean[c];
                            e += d * d;
                        }
                if (e < best) (best, spot) = (e, (x, y));
            }
        return spot;
    }
}

/// <summary>Действия над квадратными картинками, которые повторяются без шва. Каналы: красный, зелёный, синий, 0-255.</summary>
public static class Seamless
{
    public static float[] Channels(Picture picture, int size)
    {
        var a = picture.Square().Resize(size, size, wrap: true).Pixels;
        var f = new float[size * size * 3];
        for (int i = 0; i < size * size; i++) (f[i * 3], f[i * 3 + 1], f[i * 3 + 2]) = (a[i * 4 + 2], a[i * 4 + 1], a[i * 4]);
        return f;
    }

    public static Picture ToPicture(float[] s, int size)
    {
        var a = new byte[size * size * 4];
        for (int i = 0; i < size * size; i++)
        {
            for (int c = 0; c < 3; c++) a[i * 4 + 2 - c] = (byte)Math.Clamp(s[i * 3 + c] + 0.5f, 0, 255);
            a[i * 4 + 3] = 255;
        }
        return new(size, size, a);
    }

    public static float[] Blur(float[] s, int w, int r)
    {
        float[] a = (float[])s.Clone(), b = new float[s.Length];
        float k = 1f / (2 * r + 1);
        for (int pass = 0; pass < 4; pass++)
        {
            float[] from = a, to = b;
            int step = pass % 2 == 0 ? 1 : w, line = pass % 2 == 0 ? w : 1;
            Parallel.For(0, w, j =>
            {
                for (int c = 0; c < 3; c++)
                {
                    float At(int i) => from[(j * line + (i % w + w) % w * step) * 3 + c];
                    float sum = 0;
                    for (int i = -r; i <= r; i++) sum += At(i);
                    for (int i = 0; i < w; i++)
                    {
                        to[(j * line + i * step) * 3 + c] = sum * k;
                        sum += At(i + r + 1) - At(i - r);
                    }
                }
            });
            (a, b) = (b, a);
        }
        return a;
    }

    /// <summary>Карта нормалей синеватая, карта высот серая. Остальное рельефом быть не может.</summary>
    enum ReliefKind { Normal, Height, Neither }

    static ReliefKind KindOf(float[] s)
    {
        double r = 0, g = 0, b = 0, tint = 0;
        int n = s.Length / 3;
        for (int i = 0; i < s.Length; i += 3)
        {
            (r, g, b) = (r + s[i], g + s[i + 1], b + s[i + 2]);
            tint += Math.Max(s[i], Math.Max(s[i + 1], s[i + 2])) - Math.Min(s[i], Math.Min(s[i + 1], s[i + 2]));
        }
        if (tint / n < 6) return ReliefKind.Height;
        return b / n > 170 && r / n is > 90 and < 165 && g / n is > 90 and < 165 ? ReliefKind.Normal : ReliefKind.Neither;
    }

    /// <summary>Рельеф для игры из карты нормалей или из серой карты высот.</summary>
    public static float[] Relief(Picture picture, int size)
    {
        var s = Channels(picture, size);
        return KindOf(s) == ReliefKind.Height ? NormalFromHeight(s, size) : DirectXNormal(s, size);
    }

    /// <summary>Почему картинка не годится для рельефа, или null.</summary>
    public static string? ReliefProblem(Picture picture, string name) => IsRelief(picture, name) ? null
        : L.F($"«{name}» не рельеф. Нужна карта нормалей (в имени _nor или _normal) или карта высот (_disp или _height). Можно и ничего не выбирать, тогда программа сделает рельеф из самой картинки.");

    /// <summary>Рельеф здания. Серая карта высот становится картой нормалей, карта нормалей не меняется, прочее не принимается.</summary>
    public static Picture BuildingRelief(Picture source, Picture original, string name)
    {
        if (KindOf(Channels(original, 64)) != ReliefKind.Normal) return source; // у игры здесь не карта нормалей, судить не по чему
        if (!IsRelief(source, name)) throw new ModException(L.F($"«{name}» не рельеф. Нужна карта нормалей или серая карта высот."));
        if (KindOf(Channels(source, 64)) != ReliefKind.Height) return source;
        int side = Math.Clamp(Math.Max(source.Width, source.Height), 64, NewTexture.MaxSide);
        return ToPicture(NormalFromHeight(Channels(source.Resize(side, side), side), side), side);
    }

    static bool IsRelief(Picture picture, string name)
    {
        var words = Path.GetFileNameWithoutExtension(name).ToLowerInvariant().Split('_', '-', ' ', '.');
        // По самой картинке затенение от высот не отличить, оба серые
        return !(words.Any(w => w is "ao" or "arm" or "orm" or "rough" or "roughness" or "metal" or "metallic" or "metalness" or "spec" or "specular" or "gloss" or "mask" || w.Contains("occlusion"))
            || KindOf(Channels(picture, 64)) == ReliefKind.Neither);
    }

    /// <summary>У карт высот разный размах, поэтому крутизна приводится к той, что у земли игры.</summary>
    static float[] NormalFromHeight(float[] s, int p)
    {
        const double slope = 0.28; // средняя крутизна у земли EA 0.272, у проверенной травы 0.277
        double sum = 0;
        for (int y = 0; y < p; y++)
            for (int x = 0; x < p; x++)
            {
                double dx = s[(y * p + (x + p - 1) % p) * 3] - s[(y * p + (x + 1) % p) * 3], dy = s[((y + p - 1) % p * p + x) * 3] - s[((y + 1) % p * p + x) * 3];
                sum += (dx * dx + dy * dy) / (255 * 255);
            }
        double now = Math.Sqrt(sum / (p * p));
        return NormalFromColor(s, p, now < 1e-6 ? 0 : (float)Math.Min(slope / now, 40));
    }

    public static float[] NormalFromColor(float[] s, int p, float strength = 2.5f)
    {
        var n = new float[s.Length];
        Parallel.For(0, p, y =>
        {
            float Height(int a, int b)
            {
                int i = ((b + p) % p * p + (a + p) % p) * 3;
                return (0.30f * s[i] + 0.59f * s[i + 1] + 0.11f * s[i + 2]) / 255f;
            }
            for (int x = 0; x < p; x++)
            {
                float dx = (Height(x - 1, y) - Height(x + 1, y)) * strength, dy = (Height(x, y - 1) - Height(x, y + 1)) * strength, l = MathF.Sqrt(dx * dx + dy * dy + 1);
                int k = (y * p + x) * 3;
                (n[k], n[k + 1], n[k + 2]) = ((dx / l * .5f + .5f) * 255, (dy / l * .5f + .5f) * 255, (1 / l * .5f + .5f) * 255);
            }
        });
        return n;
    }

    /// <summary>Игре нужен рельеф в виде DirectX. Вид OpenGL узнаётся сам, у него перевёрнут зелёный.</summary>
    public static float[] DirectXNormal(float[] n, int p)
    {
        double s = 0;
        for (int y = 0; y < p; y++)
            for (int x = 0; x < p; x++)
                s += (n[((y + 1) % p * p + x) * 3] - n[((y + p - 1) % p * p + x) * 3]) * (double)(n[(y * p + (x + 1) % p) * 3 + 1] - n[(y * p + (x + p - 1) % p) * 3 + 1]);
        if (s < 0) for (int i = 1; i < n.Length; i += 3) n[i] = 255 - n[i];
        return n;
    }
}
