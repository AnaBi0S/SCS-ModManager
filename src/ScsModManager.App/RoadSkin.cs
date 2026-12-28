using ScsModManager.Core;

namespace ScsModManager.App;

/// <param name="Repeats">Сколько раз картинка укладывается в ширину дороги: 1, 2 или 4.</param>
/// <param name="Marks">Наносить ли разметку.</param>
public sealed record RoadSkinOptions(int Repeats, bool Marks);

/// <summary>
/// Делает все участки дороги из одной картинки. Своё берётся только покрытие, остальное снимается с картинок игры:
/// разметка с обычного асфальта, где она лежит на ровном тёмном фоне и расположена как у других дорог,
/// земля на переходе в просёлок сравнением асфальта и бетона, под которыми она одинакова.
/// </summary>
public sealed class RoadSkin(TextureCatalog catalog)
{
    const string Dark = "SC5A_Asphalt", Light = "SC5A_Concrete";
    const int Size = 1024;

    /// <summary>Слой поверх покрытия, цвет уже умножен на прозрачность.</summary>
    sealed record Layer(Picture Paint)
    {
        public void Put(float[] road, int size)
        {
            var p = Paint.Resize(size, size).Pixels;
            for (int i = 0; i < size * size; i++)
                for (int c = 0; c < 3; c++) road[i * 3 + c] = road[i * 3 + c] * (255 - p[i * 4 + 3]) / 255f + p[i * 4 + 2 - c];
        }

        /// <summary>Там, где слой непрозрачен, возвращает служебную картинку игры.</summary>
        public void Keep(float[] map, Picture original, int size)
        {
            byte[] p = Paint.Resize(size, size).Pixels, o = original.Resize(size, size).Pixels;
            for (int i = 0; i < size * size; i++)
                for (int c = 0; c < 3; c++) map[i * 3 + c] += (o[i * 4 + 2 - c] - map[i * 3 + c]) * p[i * 4 + 3] / 255f;
        }
    }

    /// <summary>У просёлка нет ни разметки, ни перехода, а трава по краям нарисована на самих картинках.</summary>
    public static bool Fits(GameItem road) => road.Section == GameSection.Roads && road.Road.Any(p => p.Piece == RoadPiece.Transition);

    /// <summary>Картинки, которые режим меняет: все участки во всех климатах, кроме края и стройки.</summary>
    public static IEnumerable<RoadPart> Parts(GameItem road) => road.Road.Where(p => p.Piece is not (RoadPiece.Curb or RoadPiece.Construction));

    public IReadOnlyList<(GameTexture Texture, NewTexture New)> Make(GameItem road, Picture source, RoadSkinOptions options)
    {
        var surface = Surface(source, options.Repeats, Size);
        var work = Parts(road).SelectMany(p => p.Textures.Select(t => (Part: p, Texture: t))).DistinctBy(w => w.Texture.Path, StringComparer.OrdinalIgnoreCase).ToList();
        var marks = work.Select(w => MarkedAs(w.Part.Piece)).Distinct().ToDictionary(p => p, p => options.Marks ? Marks(Original(Dark, p, Roads.AnyClimate)) : null);
        var dirt = work.Where(w => w.Part.Piece == RoadPiece.Transition).Select(w => w.Part.Climate).Distinct().ToDictionary(c => c, Dirt);
        return [.. work.AsParallel().AsOrdered().WithDegreeOfParallelism(4).Select(w =>
        {
            var original = Load(w.Texture);
            var over = w.Part.Piece == RoadPiece.Transition ? dirt[w.Part.Climate] : null;
            int size = w.Texture.Kind == TextureKind.Color ? Size : original.Width;
            float[] made;
            if (w.Texture.Kind == TextureKind.Color)
            {
                made = (float[])surface.Clone();
                marks[MarkedAs(w.Part.Piece)]?.Put(made, size);
                over?.Put(made, size);
            }
            else
            {
                made = w.Texture.Kind == TextureKind.Bump
                    ? Seamless.NormalFromColor(Seamless.Channels(Seamless.ToPicture(surface, Size), size), size) : Even(Load(StraightLike(road, w.Texture)), size);
                over?.Keep(made, original, size);
            }
            var picture = Seamless.ToPicture(made, size);
            return (w.Texture, new NewTexture(picture, picture.ToPng(false), w.Texture.LowPath == null ? null : picture.Resize(size / 8, size / 8).ToPng(false), false));
        })];
    }

    /// <summary>Тротуар из одной картинки: цвет, рельеф и ровный блеск. Пропорции сохраняются, лишнее по ширине обрезается.</summary>
    public IReadOnlyList<(GameTexture Texture, NewTexture New)> MakeCurb(GameItem road, Picture source) =>
        [.. road.Road.Where(p => p.Piece == RoadPiece.Curb).SelectMany(p => p.Textures).DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase).Select(t =>
        {
            var original = Load(t);
            int limit = t.Kind == TextureKind.Color ? Size : Size / 2, k = 1;
            if (t.Kind is TextureKind.Color or TextureKind.Bump) while (Math.Max(original.Width, original.Height) * k * 2 <= limit) k *= 2;
            var picture = Curb(source, original, t.Kind, original.Width * k, original.Height * k);
            return (t, new NewTexture(picture, picture.ToPng(false), t.LowPath == null ? null : picture.Resize(original.Width / 8, original.Height / 8).ToPng(false), false));
        })];

    static Picture Curb(Picture source, Picture original, TextureKind kind, int width, int height)
    {
        int side = Math.Max(width, height), fade = side / 12;
        float[] s;
        if (kind is TextureKind.Color or TextureKind.Bump)
        {
            var from = Seamless.Channels(source, side);
            s = new float[from.Length];
            // Вдоль дороги картинка повторяется, поэтому низ плавно становится зеркалом верха
            for (int y = 0; y < side; y++)
            {
                int dy = Math.Min(y, side - 1 - y);
                float near = Math.Min(1f, dy / (float)fade), edge = 1 - near * near * (3 - 2 * near);
                for (int i = 0; i < side * 3; i++) s[y * side * 3 + i] = from[y * side * 3 + i] * (1 - edge) + from[dy * side * 3 + i] * edge;
            }
            if (kind == TextureKind.Bump) s = Seamless.NormalFromColor(s, side);
        }
        else s = Even(original, side);
        var all = Seamless.ToPicture(s, side).Pixels;
        var part = new byte[width * height * 4];
        int left = (side - width) / 2, top = (side - height) / 2;
        for (int y = 0; y < height; y++) Array.Copy(all, ((top + y) * side + left) * 4, part, y * width * 4, width * 4);
        return new(width, height, part);
    }

    // Разметка под землёй та же, что у прямой
    static RoadPiece MarkedAs(RoadPiece piece) => piece == RoadPiece.Transition ? RoadPiece.Straight : piece;

    static GameTexture StraightLike(GameItem road, GameTexture t) =>
        road.Road.First(p => p.Piece == RoadPiece.Straight).Textures.FirstOrDefault(s => s.Kind == t.Kind) ?? t;

    Picture Load(GameTexture t) => Picture.Load(catalog.FullPath(t.Path));

    Picture Original(string road, RoadPiece piece, string climate)
    {
        var parts = catalog.Items.FirstOrDefault(i => i.Section == GameSection.Roads && i.Id.Equals(road, StringComparison.OrdinalIgnoreCase))?.Road.Where(p => p.Piece == piece).ToList();
        var part = parts?.FirstOrDefault(p => p.Climate == climate) ?? parts?.FirstOrDefault(p => p.Climate == Roads.AnyClimate)
            ?? throw new ModException(L.T("В игре не нашлись асфальт и бетон, с которых снимается разметка"));
        return Load(part.Textures[0]);
    }

    /// <summary>
    /// Покрытие на одну плитку. Игра поворачивает участки как угодно, поэтому все четыре края делаются одинаковыми и зеркальными:
    /// к ним плавно подводится полоса с верхнего края картинки. Заодно сходится и картинка, которая сама без шва не повторяется.
    /// </summary>
    public static float[] Surface(Picture source, int repeats, int size)
    {
        int p = size / repeats, fade = size / 12;
        var s = Seamless.Channels(source, p);
        var to = new float[size * size * 3];
        Parallel.For(0, size, y =>
        {
            for (int x = 0; x < size; x++)
            {
                int dx = Math.Min(x, size - 1 - x), dy = Math.Min(y, size - 1 - y);
                float near = Math.Min(1f, Math.Min(dx, dy) / (float)fade), edge = 1 - near * near * (3 - 2 * near);
                float a = dx * dx + .01f, b = dy * dy + .01f, along = a / (a + b);
                for (int c = 0; c < 3; c++)
                {
                    float At(int u, int v) => s[(v % p * p + u % p) * 3 + c];
                    float inside = At(x, y);
                    to[(y * size + x) * 3 + c] = edge == 0 ? inside : inside * (1 - edge) + (At(dx, dy) * along + At(dy, dx) * (1 - along)) * edge;
                }
            }
        });
        return to;
    }

    /// <summary>Белая и жёлтая краска с тёмного асфальта. Потёртости остаются прозрачностью.</summary>
    static Layer Marks(Picture road)
    {
        var (w, h, p) = (road.Width, road.Height, road.Pixels);
        var to = new byte[p.Length];
        float Light(int x, int y) { int i = (Math.Clamp(y, 0, h - 1) * w + Math.Clamp(x, 0, w - 1)) * 4; return Math.Min(p[i + 1], p[i + 2]); }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = (y * w + x) * 4;
                float around = 0;
                for (int j = -1; j <= 1; j++) for (int k = -1; k <= 1; k++) around += Light(x + k, y + j) / 9;
                float yellow = Ramp(p[i + 2] - p[i], 35, 120);
                float white = Ramp(Light(x, y), 70, 185) * Ramp(around, 80, 115); // одиночные светлые камешки асфальта отсеивает среднее по соседям
                bool warm = p[i + 2] - p[i] > 35;
                float a = warm ? yellow : white;
                var (r, g, b) = warm ? (178, 132, 8) : (196, 197, 196);
                (to[i], to[i + 1], to[i + 2], to[i + 3]) = ((byte)(b * a), (byte)(g * a), (byte)(r * a), (byte)(255 * a));
            }
        return new(new(w, h, to));
    }

    static float Ramp(float v, float from, float to) => Math.Clamp((v - from) / (to - from), 0, 1);

    /// <summary>
    /// Земля одна и та же, а дорога под ней разная: чем слабее видна разница дорог, тем плотнее земля.
    /// Под линиями разметки дороги почти совпадают, поэтому решение берётся по окрестности с весом разницы.
    /// </summary>
    Layer Dirt(string climate)
    {
        Picture s1 = Original(Dark, RoadPiece.Straight, climate), s2 = Original(Light, RoadPiece.Straight, climate);
        Picture t1 = Original(Dark, RoadPiece.Transition, climate), t2 = Original(Light, RoadPiece.Transition, climate);
        int w = t1.Width, h = t1.Height;
        if (new[] { s1, s2, t2 }.Any(q => q.Width != w || q.Height != h)) throw new ModException(L.T("Картинки асфальта и бетона разного размера, переход не разобрать"));
        float[] top = new float[w * h], bottom = new float[w * h];
        for (int i = 0; i < w * h; i++)
            for (int c = 0; c < 3; c++)
            {
                float ds = s2.Pixels[i * 4 + c] - s1.Pixels[i * 4 + c];
                top[i] += ds * (t2.Pixels[i * 4 + c] - t1.Pixels[i * 4 + c]);
                bottom[i] += ds * ds;
            }
        var to = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                int i = y * w + x;
                float a = top[i], b = bottom[i];
                for (int r = 1; b < 3000 && r <= 12; r++)
                {
                    (a, b) = (0, 0);
                    for (int v = Math.Max(0, y - r); v <= Math.Min(h - 1, y + r); v++)
                        for (int u = Math.Max(0, x - r); u <= Math.Min(w - 1, x + r); u++) (a, b) = (a + top[v * w + u], b + bottom[v * w + u]);
                }
                float clear = b < 1 ? 1 : Math.Clamp(a / b, 0, 1);
                for (int c = 0; c < 3; c++) to[i * 4 + c] = (byte)Math.Clamp(t1.Pixels[i * 4 + c] - clear * s1.Pixels[i * 4 + c] + .5f, 0, 255 * (1 - clear));
                to[i * 4 + 3] = (byte)(255 * (1 - clear) + .5f);
            }
        return new(new(w, h, to));
    }

    /// <summary>Ровный блеск: рисунок блеска игры повторяет её трещины и швы, на другой картинке они лишние.</summary>
    static float[] Even(Picture shine, int size)
    {
        var s = Seamless.Channels(shine, size);
        for (int c = 0; c < 3; c++)
        {
            double sum = 0;
            for (int i = c; i < s.Length; i += 3) sum += s[i];
            for (int i = c; i < s.Length; i += 3) s[i] = (float)(sum / (size * size));
        }
        return s;
    }
}
