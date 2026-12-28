using System.Collections.ObjectModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media.Imaging;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <summary>Картинка мода: лежит на диске или внутри пакета.</summary>
public sealed record ModPicture(string Name, Func<byte[]> Read)
{
    /// <summary>Уменьшенные копии Low_ не показываем: это те же картинки.</summary>
    public static bool IsPicture(string path) => Path.GetExtension(path).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff" or ".dds"
        && !Path.GetFileName(path).StartsWith("Low_", StringComparison.OrdinalIgnoreCase);
}

public sealed record PictureTile(string Name, string Details, BitmapSource? Image);

/// <summary>Все картинки одного мода.</summary>
public partial class PicturesWindow : Window
{
    readonly CancellationTokenSource _closed = new();

    public PicturesWindow(string mod, IReadOnlyList<ModPicture> pictures)
    {
        InitializeComponent();
        Title = L.F($"Картинки мода «{mod}»");
        Tiles.ItemsSource = Shown;
        Closed += (_, _) => _closed.Cancel();
        Loading = LoadAsync(pictures);
    }

    public ObservableCollection<PictureTile> Shown { get; } = [];
    public Task Loading { get; }

    async Task LoadAsync(IReadOnlyList<ModPicture> pictures)
    {
        foreach (var picture in pictures)
        {
            Status.Text = L.F($"Читаю: {Shown.Count + 1} из {pictures.Count}");
            var tile = await Task.Run(() => Read(picture));
            if (_closed.IsCancellationRequested) return;
            Shown.Add(tile);
        }
        Status.Text = L.F($"Картинок: {pictures.Count}");
    }

    static PictureTile Read(ModPicture picture)
    {
        try
        {
            var data = picture.Read();
            var head = BitmapDecoder.Create(new MemoryStream(data), BitmapCreateOptions.DelayCreation | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.None).Frames[0];
            int width = head.PixelWidth, height = head.PixelHeight;
            var image = new BitmapImage();
            image.BeginInit();
            (image.CacheOption, image.CreateOptions, image.StreamSource) = (BitmapCacheOption.OnLoad, BitmapCreateOptions.IgnoreColorProfile, new MemoryStream(data));
            if (width >= height) image.DecodePixelWidth = Math.Min(width, 368); else image.DecodePixelHeight = Math.Min(height, 368);
            image.EndInit();
            image.Freeze();
            return new(picture.Name, $"{width}×{height}", image);
        }
        catch (Exception e) when (e is ModException or IOException or UnauthorizedAccessException or NotSupportedException or FormatException or ArgumentException or COMException or OverflowException)
        {
            return new(picture.Name, L.T("Не удалось показать"), null);
        }
    }
}
