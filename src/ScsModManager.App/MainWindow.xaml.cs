using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Threading;
using Microsoft.Win32;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <summary>Текст разметки на языке окна, ключ - русский текст.</summary>
public sealed class TExtension(string text) : System.Windows.Markup.MarkupExtension
{
    public override object ProvideValue(IServiceProvider services) => L.T(text);
}

public sealed class Not : IValueConverter
{
    public static Not Instance { get; } = new();
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is not true;
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Показывает элемент, только если значение есть.</summary>
public sealed class Present : IValueConverter
{
    public static Present Instance { get; } = new();
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value == null ? Visibility.Collapsed : Visibility.Visible;
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

/// <summary>Окраска машины словами.</summary>
public sealed class PaintText : IValueConverter
{
    public static PaintText Instance { get; } = new();
    public object Convert(object? value, Type t, object? p, CultureInfo c) => value is string paint ? TexturesViewModel.PaintName(paint) : "";
    public object ConvertBack(object? value, Type t, object? p, CultureInfo c) => throw new NotSupportedException();
}

public partial class MainWindow : Window
{
    readonly MainViewModel _model;
    readonly Settings _settings;

    public MainWindow(MainViewModel model, Settings settings)
    {
        InitializeComponent();
        Height = Math.Min(Height, SystemParameters.WorkArea.Height); // на небольшом экране окно не должно уходить за край
        DataContext = _model = model;
        _settings = settings;
        // Игра при запуске раз перезапускает себя, поэтому следим за именем процесса, а не за его номером
        var timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        timer.Tick += async (_, _) =>
        {
            bool was = model.IsGameOn;
            model.CheckGame();
            if (was && !model.IsGameOn) await model.RefreshAsync(); // моды могли поменять в самой игре
        };
        Loaded += async (_, _) => { timer.Start(); await model.StartAsync(); };
        Closed += (_, _) => timer.Stop();
        // Закрытие посреди операции оставило бы её на отмену при следующем запуске
        Closing += (_, e) => e.Cancel = !_replacing && (model.IsBusy || model.HasUnsaved
            && MessageBox.Show(this, L.T("Замены текстур не сохранены. Закрыть без сохранения?"), Title, MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes);
    }

    bool _replacing;

    /// <summary>Закрывает это окно и открывает такое же на другом языке. Выбранное и несохранённое живёт в модели и не теряется.</summary>
    public MainWindow Reopen(bool english)
    {
        var next = Application.Current.ShutdownMode;
        Application.Current.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        _replacing = true;
        var place = RestoreBounds;
        var state = WindowState;
        DataContext = null;
        Close();
        _ = _model.SetLanguageAsync(english);
        var window = new MainWindow(_model, _settings)
        {
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = place.Left, Top = place.Top, Width = place.Width, Height = place.Height,
            ShowActivated = ShowActivated, ShowInTaskbar = ShowInTaskbar,
        };
        window.Show();
        window.WindowState = state;
        Application.Current.MainWindow = window;
        Application.Current.ShutdownMode = next;
        return window;
    }

    async void OnPickPacks(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = L.T("Моды SimCity Societies|*.SCSPack"), Multiselect = true };
        if (dialog.ShowDialog(this) == true) await _model.InstallAsync(dialog.FileNames);
    }

    void OnPickGame(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = L.T("Папка игры, где лежит SCSDestinations.exe или SimCitySocieties.exe") };
        if (dialog.ShowDialog(this) != true) return;
        if (!GameInstall.IsGameFolder(dialog.FolderName))
        {
            MessageBox.Show(this, L.T("В этой папке игры нет."), Title);
            return;
        }
        _model.Game = new(dialog.FolderName);
        _settings.SaveGame(_model.Game);
    }

    public static string PictureFilter => L.T("Картинки|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff");

    void OnAbout(object sender, RoutedEventArgs e) => new AboutWindow(About.Donate) { Owner = this }.ShowDialog();

    static SlotRow SlotOf(object sender) => (SlotRow)((FrameworkElement)sender).DataContext;

    async void OnPickPicture(object sender, RoutedEventArgs e)
    {
        var slot = SlotOf(sender);
        var dialog = new OpenFileDialog { Filter = L.T("Картинки|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff") };
        if (dialog.ShowDialog(this) == true) await slot.Owner.ReplaceAsync(slot, dialog.FileName);
    }

    async void OnExportOriginal(object sender, RoutedEventArgs e)
    {
        var slot = SlotOf(sender);
        var dialog = new SaveFileDialog { FileName = slot.Texture.Name + ".png", Filter = "PNG|*.png" };
        if (dialog.ShowDialog(this) == true) await slot.Owner.ExportAsync(slot, dialog.FileName);
    }

    async void OnPickSlot(object sender, RoutedEventArgs e)
    {
        var slot = (PictureSlot)((FrameworkElement)sender).DataContext;
        var dialog = new OpenFileDialog { Filter = L.T("Картинки|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff") };
        if (dialog.ShowDialog(this) == true) await LoadAsync(slot, dialog.FileName);
    }

    async void OnPictureSlotDrop(object sender, DragEventArgs e)
    {
        if (PictureIn(e) is not { } file) return;
        e.Handled = true;
        await LoadAsync((PictureSlot)((FrameworkElement)sender).DataContext, file);
    }

    Task LoadAsync(PictureSlot slot, string file) =>
        new[] { _model.Sky.Day, _model.Sky.Night }.FirstOrDefault(s => s.Slot == slot) is { } sky ? _model.Sky.LoadAsync(sky, file) : _model.Ground.LoadAsync(slot, file);

    void OnPictures(object sender, RoutedEventArgs e)
    {
        var row = (ModRow)((FrameworkElement)sender).DataContext;
        new PicturesWindow(row.Name, row.Pictures!) { Owner = this }.ShowDialog();
    }

    async void OnCube(object sender, RoutedEventArgs e) => await CubeAsync(sender, []);

    async Task CubeAsync(object sender, string[] files)
    {
        var slot = (SkySlot)((FrameworkElement)sender).DataContext;
        var window = new CubeWindow(slot.Cube) { Owner = this };
        if (files.Length > 0) window.Loaded += async (_, _) => await window.AddAsync(files);
        if (window.ShowDialog() == true) await _model.Sky.AssembleAsync(slot, window.Sides);
    }

    static string[] PicturesIn(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] files && files.All(IsPicture) ? files : [];

    void OnSkyDragOver(object sender, DragEventArgs e)
    {
        if (PicturesIn(e).Length == 0) return;
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    async void OnSkyDrop(object sender, DragEventArgs e)
    {
        if (PicturesIn(e) is { Length: > 1 } sides)
        {
            e.Handled = true;
            await CubeAsync(sender, sides);
            return;
        }
        if (PictureIn(e) is not { } file) return;
        e.Handled = true;
        await _model.Sky.LoadAsync((SkySlot)((FrameworkElement)sender).DataContext, file);
    }

    static string? PictureIn(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) is string[] { Length: 1 } files
        && IsPicture(files[0]) ? files[0] : null;

    static bool IsPicture(string file) => Path.GetExtension(file).ToLowerInvariant() is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".tif" or ".tiff";

    void OnSlotDragOver(object sender, DragEventArgs e)
    {
        if (PictureIn(e) == null) return; // пакеты мода примет окно
        e.Effects = DragDropEffects.Copy;
        e.Handled = true;
    }

    async void OnSlotDrop(object sender, DragEventArgs e)
    {
        if (PictureIn(e) is not { } file) return;
        e.Handled = true;
        var slot = SlotOf(sender);
        await slot.Owner.ReplaceAsync(slot, file);
    }

    async void OnPickSpread(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = L.T("Картинки|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff") };
        if (dialog.ShowDialog(this) == true) await _model.Roads.SpreadAsync(dialog.FileName);
    }

    async void OnPickCurb(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = L.T("Картинки|*.png;*.jpg;*.jpeg;*.bmp;*.tif;*.tiff") };
        if (dialog.ShowDialog(this) == true) await _model.Roads.SpreadCurbAsync(dialog.FileName);
    }

    async void OnCurbDrop(object sender, DragEventArgs e)
    {
        if (PictureIn(e) is not { } file) return;
        e.Handled = true; // иначе карточка примет её за дорогу
        await _model.Roads.SpreadCurbAsync(file);
    }

    async void OnSpreadDrop(object sender, DragEventArgs e)
    {
        if (PictureIn(e) is not { } file) return;
        e.Handled = true;
        await _model.Roads.SpreadAsync(file);
    }

    static string[] Packs(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] files ? [.. files.Where(f => f.EndsWith(".SCSPack", StringComparison.OrdinalIgnoreCase))] : [];

    bool Accepts(DragEventArgs e) => _model.CanChange && !_model.HasPrompt && Packs(e).Length > 0;

    void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = Accepts(e) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void OnDrop(object sender, DragEventArgs e)
    {
        if (Accepts(e)) await _model.InstallAsync(Packs(e));
    }
}
