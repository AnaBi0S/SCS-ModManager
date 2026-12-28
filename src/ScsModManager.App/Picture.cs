using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <summary>Картинка в памяти, 4 байта на точку: синий, зелёный, красный, прозрачность.</summary>
public sealed record Picture(int Width, int Height, byte[] Pixels)
{
    const int MaxInput = 16384;

    public static Picture Load(string file) => Decode(File.ReadAllBytes(file), Path.GetFileName(file));

    public static Picture Decode(byte[] data, string name)
    {
        if (name.EndsWith(".exr", StringComparison.OrdinalIgnoreCase))
            throw new ModException(L.F($"«{name}»: формат EXR программа не читает. Возьмите PNG или JPG, для рельефа подойдёт файл с _disp или _nor в имени"));
        try
        {
            var frame = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.None).Frames[0];
            if (frame.PixelWidth > MaxInput || frame.PixelHeight > MaxInput) throw new ModException(L.F($"«{name}» слишком большая, предел {MaxInput} точек по стороне"));
            var bgra = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            var pixels = new byte[bgra.PixelWidth * bgra.PixelHeight * 4];
            bgra.CopyPixels(pixels, bgra.PixelWidth * 4, 0);
            return new(bgra.PixelWidth, bgra.PixelHeight, pixels);
        }
        catch (Exception e) when (e is NotSupportedException or FormatException or ArgumentException or COMException or OverflowException or IOException)
        {
            throw new ModException(L.F($"«{name}» не похожа на картинку или повреждена"), e);
        }
    }

    public bool HasAlpha
    {
        get
        {
            for (int i = 3; i < Pixels.Length; i += 4) if (Pixels[i] != 255) return true;
            return false;
        }
    }

    /// <summary>Берёт прозрачность другой картинки, подогнав её размер.</summary>
    public Picture WithAlphaOf(Picture other)
    {
        var from = other.Resize(Width, Height).Pixels;
        var to = (byte[])Pixels.Clone();
        for (int i = 3; i < to.Length; i += 4) to[i] = from[i];
        return this with { Pixels = to };
    }

    /// <summary>Середина картинки, если она не квадратная.</summary>
    public Picture Square()
    {
        if (Width == Height) return this;
        int side = Math.Min(Width, Height), left = (Width - side) / 2, top = (Height - side) / 2;
        var part = new byte[side * side * 4];
        for (int y = 0; y < side; y++) Array.Copy(Pixels, ((top + y) * Width + left) * 4, part, y * side * 4, side * 4);
        return new(side, side, part);
    }

    /// <summary>Есть ли в файле PNG канал прозрачности. Читает только заголовок.</summary>
    public static bool PngHasAlpha(string file)
    {
        using var s = File.OpenRead(file);
        var head = new byte[26];
        s.ReadExactly(head);
        return head[25] is 4 or 6;
    }

    /// <param name="wrap">Картинка повторяется без шва: у края берутся точки с противоположной стороны.</param>
    public Picture Resize(int width, int height, bool wrap = false)
    {
        if (width == Width && height == Height) return this;
        var (first, second) = (Weights(Width, width, wrap), Weights(Height, height, wrap));
        var middle = new float[width * Height * 4];
        Parallel.For(0, Height, y =>
        {
            for (int x = 0; x < width; x++)
                foreach (var (at, w) in first[x])
                    for (int c = 0; c < 4; c++) middle[(y * width + x) * 4 + c] += w * Pixels[(y * Width + at) * 4 + c];
        });
        var result = new byte[width * height * 4];
        Parallel.For(0, height, y =>
        {
            for (int i = 0; i < width * 4; i++)
            {
                float sum = 0;
                foreach (var (at, w) in second[y]) sum += w * middle[at * width * 4 + i];
                result[y * width * 4 + i] = (byte)Math.Clamp(sum + 0.5f, 0, 255);
            }
        });
        return new(width, height, result);
    }

    /// <summary>Треугольный фильтр: при уменьшении усредняет все точки, при увеличении сглаживает между соседними.</summary>
    static (int At, float Weight)[][] Weights(int from, int to, bool wrap)
    {
        float scale = (float)from / to, reach = Math.Max(1, scale);
        return [.. Enumerable.Range(0, to).Select(i =>
        {
            float center = (i + 0.5f) * scale - 0.5f;
            int start = (int)MathF.Ceiling(center - reach), end = (int)MathF.Floor(center + reach);
            if (!wrap) (start, end) = (Math.Max(0, start), Math.Min(from - 1, end));
            var raw = Enumerable.Range(start, end - start + 1).Select(at => (at, w: 1 - MathF.Abs(at - center) / reach)).Where(p => p.w > 0).ToArray();
            float total = raw.Sum(p => p.w);
            return raw.Select(p => ((p.at % from + from) % from, p.w / total)).ToArray();
        })];
    }

    public byte[] ToPng(bool withAlpha)
    {
        BitmapSource image = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgra32, null, Pixels, Width * 4);
        if (!withAlpha) image = new FormatConvertedBitmap(image, PixelFormats.Bgr24, null, 0);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        var stream = new MemoryStream();
        png.Save(stream);
        return stream.ToArray();
    }

    /// <summary>Для показа. Прозрачность не показывается: у многих картинок игры в ней лежит служебное, и они выглядели бы пустыми.</summary>
    public BitmapSource ToImage()
    {
        var image = BitmapSource.Create(Width, Height, 96, 96, PixelFormats.Bgr32, null, Pixels, Width * 4);
        image.Freeze();
        return image;
    }
}

/// <param name="Low">Уменьшенная копия, если она была у оригинала.</param>
/// <param name="AlphaKept">Своей прозрачности у новой картинки не было, взята от оригинала.</param>
public sealed record NewTexture(Picture Picture, byte[] Png, byte[]? Low, bool AlphaKept)
{
    /// <summary>Самые большие картинки зданий у самой игры 1024.</summary>
    public const int MaxSide = 1024;

    /// <summary>Подгоняет картинку под оригинал: те же пропорции и вид прозрачности, размер такой же, вдвое или вчетверо больше.</summary>
    public static NewTexture Make(Picture source, Picture original, Picture? low)
    {
        int k = 1;
        while (original.Width * k * 2 <= Math.Min(source.Width, MaxSide) && original.Height * k * 2 <= Math.Min(source.Height, MaxSide)) k *= 2;
        bool alpha = original.HasAlpha, kept = alpha && !source.HasAlpha;
        var picture = source.Resize(original.Width * k, original.Height * k);
        if (kept) picture = picture.WithAlphaOf(original);
        return new(picture, picture.ToPng(alpha), low == null ? null : picture.Resize(low.Width, low.Height).ToPng(alpha), kept);
    }
}
