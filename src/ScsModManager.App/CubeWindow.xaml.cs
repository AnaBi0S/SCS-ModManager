using System.ComponentModel;
using System.Windows;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <summary>Одна сторона куба в окне.</summary>
public sealed class CubeCell(int side) : INotifyPropertyChanged
{
    Picture? _picture;

    public event PropertyChangedEventHandler? PropertyChanged;

    public int Side => side;
    public int Column => SkyCube.Places[side].Column;
    public int Row => SkyCube.Places[side].Row;
    public string Title => side == SkyCube.Top ? L.T("PY (верх)") : side == SkyCube.Bottom ? L.T("NY (низ)") : SkyCube.Codes[side];
    public BitmapSource? Image { get; private set; }

    public Picture? Picture
    {
        get => _picture;
        set
        {
            if (value == _picture) return;
            (_picture, Image) = (value, value?.Resize(132, 132).ToImage());
            PropertyChanged?.Invoke(this, new(null));
        }
    }
}

/// <summary>Собирает небо из шести сторон куба, разложенных крестом.</summary>
public partial class CubeWindow : Window
{
    readonly CubeCell[] _cells = [.. Enumerable.Range(0, 6).Select(i => new CubeCell(i))];

    /// <param name="sides">Что было выбрано в прошлый раз.</param>
    public CubeWindow(IReadOnlyList<Picture?>? sides = null)
    {
        InitializeComponent();
        if (sides != null) Put(sides);
        Cells.ItemsSource = _cells;
        Refresh();
    }

    public Picture?[] Sides => [.. _cells.Select(c => c.Picture)];
    public string StatusText => Status.Text;
    public bool IsReady => _cells.All(c => c.Picture != null || c.Side == SkyCube.Bottom);

    /// <summary>Раскладывает файлы по именам, а порядок проверяет по краям картинок.</summary>
    public Task AddAsync(IReadOnlyList<string> files) => Try(async () =>
    {
        var named = files.Select(f => (File: f, Side: SkyCube.SideOf(f))).ToList();
        if (named.Where(n => n.Side == null).Select(n => Path.GetFileName(n.File)).ToList() is { Count: > 0 } unknown)
            throw new ModException(L.F($"По имени непонятно, какая это сторона: {string.Join(", ", unknown)}. Положите на нужное место по одной."));
        if (named.GroupBy(n => n.Side).FirstOrDefault(g => g.Count() > 1) is { } twice)
            throw new ModException(L.F($"Для одной стороны нашлось несколько файлов: {string.Join(", ", twice.Select(n => Path.GetFileName(n.File)))}."));
        var sides = Sides;
        var arranged = await Task.Run(() =>
        {
            foreach (var (file, side) in named) sides[side!.Value] = SkyCube.Load(file);
            return sides.Take(SkyCube.Bottom).All(s => s != null) ? SkyCube.Arrange(sides) : sides;
        });
        Put(arranged);
    });

    public Task SetAsync(int side, string file) => Try(async () => _cells[side].Picture = await Task.Run(() => SkyCube.Load(file)));

    public Task ArrangeAsync() => Try(async () => { var sides = Sides; Put(await Task.Run(() => SkyCube.Arrange(sides))); });

    void Put(IReadOnlyList<Picture?> sides) { foreach (var c in _cells) c.Picture = sides[c.Side]; }

    async Task Try(Func<Task> work)
    {
        Root.IsEnabled = false;
        string? problem = null;
        try { await work(); }
        catch (Exception e) when (e is ModException or IOException or UnauthorizedAccessException) { problem = e.Message; }
        Root.IsEnabled = true;
        Refresh();
        if (problem != null) Status.Text = problem;
    }

    void Refresh()
    {
        DoneButton.IsEnabled = ArrangeButton.IsEnabled = IsReady;
        var missing = _cells.Where(c => c.Picture == null && c.Side != SkyCube.Bottom).Select(c => c.Title).ToList();
        Status.Text = missing.Count > 0 ? L.F($"Не хватает: {string.Join(", ", missing)}.")
            : SkyCube.Fits(Sides) ? L.T("Края сходятся, небо будет без швов.")
            : L.T("Края сходятся не везде, на небе будут видны границы. Попробуйте подобрать порядок или поменяйте картинки местами.");
    }

    static string[] Files(DragEventArgs e) => e.Data.GetData(DataFormats.FileDrop) as string[] ?? [];

    void OnDragOver(object sender, DragEventArgs e)
    {
        e.Effects = Files(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    async void OnDrop(object sender, DragEventArgs e) { e.Handled = true; if (Files(e) is { Length: > 0 } files) await AddAsync(files); }

    async void OnCellDrop(object sender, DragEventArgs e)
    {
        e.Handled = true;
        if (Files(e) is { Length: 1 } one) await SetAsync(CellOf(sender).Side, one[0]);
        else if (Files(e) is { Length: > 1 } files) await AddAsync(files);
    }

    async void OnPick(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = MainWindow.PictureFilter };
        if (dialog.ShowDialog(this) == true) await SetAsync(CellOf(sender).Side, dialog.FileName);
    }

    async void OnPickAll(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Filter = MainWindow.PictureFilter, Multiselect = true };
        if (dialog.ShowDialog(this) == true) await AddAsync(dialog.FileNames);
    }

    async void OnArrange(object sender, RoutedEventArgs e) => await ArrangeAsync();
    void OnDone(object sender, RoutedEventArgs e) => DialogResult = true;

    static CubeCell CellOf(object sender) => (CubeCell)((FrameworkElement)sender).DataContext;
}
