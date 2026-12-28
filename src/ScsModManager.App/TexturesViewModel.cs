using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <param name="draw">Рисует значок по модели, если готового в игре нет.</param>
public sealed class ItemRow(GameItem item, Func<GameItem, BitmapSource?> draw)
{
    static readonly SemaphoreSlim Drawing = new(2); // при прокрутке списка не занимать весь процессор
    BitmapSource? _drawn;

    public GameItem Item => item;
    public string Name => item.Name;
    public string Id => item.Id;

    /// <summary>Читается в фоне, только для видимых строк.</summary>
    public BitmapSource? Thumb
    {
        get
        {
            if (_drawn != null) return _drawn;
            try
            {
                if (item.Portrait == null)
                {
                    Drawing.Wait();
                    try { return _drawn = draw(item); }
                    finally { Drawing.Release(); }
                }
                var image = new BitmapImage();
                image.BeginInit();
                image.CacheOption = BitmapCacheOption.OnLoad;
                image.DecodePixelWidth = 80;
                image.UriSource = new Uri(item.Portrait);
                image.EndInit();
                image.Freeze();
                return image;
            }
            catch (AggregateException e) when (e.InnerException is ModException or IOException or UnauthorizedAccessException) { return null; }
            catch (Exception e) when (e is ModException or IOException or NotSupportedException or FormatException or UnauthorizedAccessException) { return null; }
        }
    }
}
/// <summary>Одна картинка выбранного: какая в игре и какая будет.</summary>
public sealed record SlotRow(GameTexture Texture, string Title, string Details, string? Shared, string? State,
    BitmapSource Before, BitmapSource? After, bool CanRevert, TexturesViewModel Owner)
{
    public string? Help => Texture.Kind != TextureKind.Bump ? null
        : L.T("Лучше всего карта нормалей: в имени normal или nor, вид DX. Подойдёт и серая карта высот: height или disp, программа сама сделает из неё нормали.\n\nЕсли не менять, останется рельеф игры.\n\nЗатенение (ao) и шероховатость (roughness) сюда не подходят.");
}

/// <summary>Вкладка «Модели»: здания, машины, пропы и мосты.</summary>
public class TexturesViewModel : INotifyPropertyChanged
{
    public const string DefaultMod = "SCSMM_Textures";

    readonly MainViewModel _main;
    readonly ModLibrary _library;
    readonly Action<string> _reveal;
    // Ещё не сохранённое: новая картинка или null, если надо вернуть оригинал
    readonly Dictionary<string, (GameTexture Texture, NewTexture? New)> _pending = new(StringComparer.OrdinalIgnoreCase);
    Dictionary<string, ModInfo> _owners = new(StringComparer.OrdinalIgnoreCase);
    TextureCatalog? _catalog;
    int _section;
    GameTexture? _paint;
    ICollectionView? _view;
    ItemRow? _selected;
    string _search = "", _modName, _message = "";
    bool _onlyChanged;
    int _showing, _sceneTurn, _modelLook, _dayTime;
    ModelScene? _scene;
    string? _sceneProblem;

    public event PropertyChangedEventHandler? PropertyChanged;

    public TexturesViewModel(MainViewModel main, ModLibrary library, Action<string> reveal)
    {
        (_main, _library, _reveal) = (main, library, reveal);
        _modName = FirstModName;
        Revert = new Command(p => RevertAsync((SlotRow)p!));
        RevertAll = new Command(_ => RevertAllAsync());
        Save = new Command(_ => SaveAsync());
        main.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.CanChange)) Changed(nameof(CanSave)); };
    }

    protected virtual string FirstModName => DefaultMod;
    protected virtual string Hint => L.T("Выберите модель слева");
    protected TextureCatalog? Catalog => _catalog;
    protected Task Guard(Func<Task> work) => _main.Guard(work);
    /// <summary>Разделы списка или null, если делить нечего.</summary>
    public virtual IReadOnlyList<string>? Sections => [L.T("Здания"), L.T("Машины"), L.T("Пропы и растения"), L.T("Мосты")];
    protected virtual bool Belongs(GameItem item) => item.Section == (GameSection)_section;
    /// <summary>Номер раздела, порядок как в GameSection.</summary>
    public int Section { get => _section; set { if (value < 0 || value == _section) return; _section = value; Selected = null; Changed(); Filter(); } }

    public ICommand Revert { get; }
    /// <summary>То же для всех картинок выбранного сразу.</summary>
    public ICommand RevertAll { get; }
    public ICommand Save { get; }
    public ObservableCollection<SlotRow> Slots { get; } = [];
    public ICollectionView? Items { get => _view; private set { _view = value; Changed(); } }
    public string Message { get => _message; private set { _message = value; Changed(); } }
    public bool HasUnsaved => _pending.Count > 0;
    public bool CanSave => HasUnsaved && _main.CanChange;
    public string PendingText => HasUnsaved ? L.F($"Не сохранено: {_pending.Count}") : L.T("Все изменения сохранены");
    public string SelectedTitle => _selected == null ? "" : _selected.Name;

    public string Search { get => _search; set { _search = value; Changed(); Filter(); } }
    public bool OnlyChanged { get => _onlyChanged; set { _onlyChanged = value; Changed(); Filter(); } }

    public string ModName
    {
        get => _modName;
        set { _modName = value.Trim(); Changed(); _ = ShowSlotsAsync(); }
    }

    public ItemRow? Selected
    {
        get => _selected;
        set
        {
            _selected = value;
            Paints = value?.Item.Textures.Where(t => t.Paint != null).ToList() is { Count: > 1 } many ? many : null;
            _paint = Paints == null ? null : value!.Item.Paint;
            Changed();
            Changed(nameof(SelectedTitle));
            Changed(nameof(Paints));
            Changed(nameof(Paint));
            _ = ShowSlotsAsync();
        }
    }

    /// <summary>Окраски машины, если их несколько.</summary>
    public IReadOnlyList<GameTexture>? Paints { get; private set; }
    /// <summary>Какая окраска на модели, сначала записанная в ней самой.</summary>
    public GameTexture? Paint { get => _paint; set { _paint = value; Changed(); _ = ShowPreviewAsync(); } }

    public ModelScene? Scene { get => _scene; private set { _scene = value; Changed(); } }
    /// <summary>Почему модель не показана.</summary>
    public string? SceneProblem { get => _sceneProblem; private set { _sceneProblem = value; Changed(); } }
    /// <summary>0 - с заменами, 1 - как в игре.</summary>
    public int ModelLook { get => _modelLook; set { _modelLook = value; Changed(); _ = ShowPreviewAsync(); } }
    /// <summary>0 - день, 1 - ночь.</summary>
    public int DayTime { get => _dayTime; set { _dayTime = value; Changed(); Changed(nameof(IsNight)); } }
    public bool IsNight => _dayTime == 1;

    /// <summary>Сбрасывает каталог, когда указали другую папку игры.</summary>
    public void Reset()
    {
        _catalog = null;
        Items = null;
        _pending.Clear();
        Selected = null;
        PendingChanged();
    }

    /// <summary>После смены языка каталог читается заново: у зданий есть и русские, и английские названия.</summary>
    public void Relanguage()
    {
        _catalog = null;
        Items = null;
        Selected = null;
        PendingChanged();
        Changed(null);
    }

    /// <summary>Вызывается при каждом открытии вкладки: каталог читается один раз, а моды могли измениться.</summary>
    public Task OpenAsync() => _main.Guard(async () =>
    {
        if (_main.Game == null) { Message = L.T("Сначала укажите папку игры наверху"); return; }
        await ReadOwnersAsync();
        if (_catalog == null)
        {
            Message = L.T("Читаю файлы игры…");
            var catalog = _catalog = await _main.CatalogAsync();
            var mine = catalog.Items.Where(Known).ToList();
            // Продолжаем свой мод с картинками этой вкладки, а не землю или покрытие для кисти
            if (mine.SelectMany(i => i.Textures).Select(t => _owners.GetValueOrDefault(t.Path)).FirstOrDefault(m => m?.Description == ModLibrary.OwnMark) is { } own) { _modName = own.Name; Changed(nameof(ModName)); }
            Items = new ListCollectionView(mine.Select(i => new ItemRow(i, item => Draw(catalog, item))).ToList()) { Filter = o => Matches((ItemRow)o) };
            Message = mine.Count == 0 ? L.T("В папке игры ничего не нашлось") : Hint;
        }
        await ShowSlotsAsync();
    });

    /// <summary>Относится ли к вкладке, какой бы раздел ни был выбран.</summary>
    bool Known(GameItem item) => Sections == null ? Belongs(item) : (int)item.Section < Sections.Count;

    /// <summary>Значок по модели: только цвет, этого хватает.</summary>
    static BitmapSource? Draw(TextureCatalog catalog, GameItem item)
    {
        if (item.ModelPath == null) return null;
        var scene = ModelScene.Build(item.Id, XacModel.Parse(File.ReadAllBytes(catalog.FullPath(item.ModelPath))), name =>
            TextureCatalog.KindOf(name) is TextureKind.Color or TextureKind.Transparency && catalog.PathOf(name) is { } file ? Picture.Load(catalog.FullPath(file)) : null);
        return ModelRenderer.Render(scene, ModelCamera.Start, 72, 72, false, true).ToImage();
    }

    async Task ReadOwnersAsync()
    {
        var mods = await Task.Run(_library.List);
        var owners = new Dictionary<string, ModInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods.Where(m => m.State == ModState.Enabled))
            foreach (var f in m.Files) owners.TryAdd(f, m);
        _owners = owners;
    }

    bool Matches(ItemRow row)
    {
        if (!Belongs(row.Item)) return false;
        if (_onlyChanged && !row.Item.Textures.Any(t => _pending.ContainsKey(t.Path) || _owners.ContainsKey(t.Path))) return false;
        return _search.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w => Has(row.Name, w) || Has(row.Id, w) || row.Item.Textures.Any(t => Has(t.Name, w)));
        static bool Has(string text, string word) => text.Contains(word, StringComparison.CurrentCultureIgnoreCase);
    }

    void Filter() => _view?.Refresh();

    /// <summary>Картинки выбранного и их заголовки.</summary>
    protected virtual IEnumerable<(GameTexture Texture, string Title)> Shown(GameItem item) =>
        item.Textures.Select(t => (t, Title(t.Kind) + (t.Paint is { Length: > 0 } paint ? ": " + PaintName(paint) : "")));

    /// <summary>Имя окраски из файла игры: Green_Dirty.</summary>
    public static string PaintName(string paint) => paint.EndsWith("Dirty", StringComparison.OrdinalIgnoreCase)
        ? (paint[..^5].TrimEnd('_') + " " + L.T("(грязная)")).TrimStart() : paint.Length == 0 ? L.T("обычная") : paint;

    protected Task ShowSlotsAsync() => _main.Guard(async () =>
    {
        int turn = ++_showing;
        _ = ShowPreviewAsync();
        if (_selected is not { } row || _catalog is not { } catalog) { Slots.Clear(); return; }
        var work = Shown(row.Item).Select(s => (s.Texture, s.Title, pending: _pending.TryGetValue(s.Texture.Path, out var p) ? p : ((GameTexture, NewTexture?)?)null, owner: _owners.GetValueOrDefault(s.Texture.Path))).ToList();
        var mod = _modName;
        var slots = await Task.Run(() => work.AsParallel().AsOrdered().Select(w => Slot(catalog, row, w.Texture, w.Title, w.pending, w.owner, mod)).ToList());
        if (turn != _showing) return; // пока читали, выбрали другую строку
        Slots.Clear();
        foreach (var s in slots) Slots.Add(s);
    });

    /// <summary>Картинка по пути с учётом замен или как в игре, смотря что выбрано над просмотром.</summary>
    protected Func<string, Picture> Finder(TextureCatalog catalog)
    {
        bool original = _modelLook == 1;
        var pending = _pending.ToDictionary(StringComparer.OrdinalIgnoreCase);
        return file =>
        {
            if (!original && pending.TryGetValue(file, out var p)) return p.New?.Picture ?? Picture.Load(catalog.FullPath(file));
            return Picture.Load((original ? null : _library.FindLive(file)) ?? catalog.FullPath(file));
        };
    }

    protected virtual async Task ShowPreviewAsync()
    {
        int turn = ++_sceneTurn;
        ModelScene? scene = null;
        string? problem = null;
        if (_selected?.Item is { } item && _catalog is { } catalog)
        {
            bool original = _modelLook == 1;
            var find = Finder(catalog);
            var paint = _paint;
            try
            {
                scene = await Task.Run(() =>
                {
                    if (item.ModelPath is not { } path) throw new ModException(L.T("Эта модель не нашлась"));
                    var model = XacModel.Parse(File.ReadAllBytes((original ? null : _library.FindLive(path)) ?? catalog.FullPath(path)));
                    return ModelScene.Build(item.Id, model, name =>
                    {
                        if (catalog.PathOf(name) is not { } file) return null;
                        bool painted = paint != null && item.Textures.Any(t => t.Family == paint.Family && t.Path.Equals(file, StringComparison.OrdinalIgnoreCase));
                        return find(painted ? paint!.Path : file);
                    });
                });
            }
            catch (AggregateException e) when (e.InnerException is ModException or IOException or UnauthorizedAccessException) { problem = e.InnerException.Message; }
            catch (Exception e) when (e is ModException or IOException or UnauthorizedAccessException) { problem = e.Message; }
        }
        if (turn == _sceneTurn) (Scene, SceneProblem) = (scene, problem);
    }

    SlotRow Slot(TextureCatalog catalog, ItemRow row, GameTexture t, string title, (GameTexture, NewTexture? New)? pending, ModInfo? owner, string mod)
    {
        var before = Picture.Load(catalog.FullPath(t.Path));
        Picture? after = null;
        string? state = null;
        if (pending is { } p)
        {
            after = p.New?.Picture;
            state = p.New == null ? L.T("После сохранения вернётся оригинал")
                : L.F($"Новая, {p.New.Picture.Width}×{p.New.Picture.Height}. Ещё не сохранена") + (p.New.AlphaKept ? L.T(". Прозрачность взята от оригинала") : "");
        }
        else if (_library.FindLive(t.Path) is { } live)
        {
            after = Picture.Load(live);
            state = owner == null ? L.T("Заменена файлом не из модов") : L.F($"Заменена модом «{owner.Name}»");
        }
        var others = catalog.UsersOf(t).Where(b => !ReferenceEquals(b, row.Item)).Select(b => b.Name).ToList();
        var names = others.Distinct().ToList();
        var shared = others.Count == 0 ? null
            : L.F($"Изменится и у других ({others.Count}): ") + string.Join(", ", names.Take(3)) + (names.Count > 3 ? L.T(" и других") : "");
        return new(t, title, $"{t.Name}, {before.Width}×{before.Height}", shared, state, before.ToImage(), after?.ToImage(), pending != null || Ours(owner, mod), this);
    }

    static bool Ours(ModInfo? owner, string mod) => owner != null && owner.Description == ModLibrary.OwnMark && owner.Name.Equals(mod, StringComparison.OrdinalIgnoreCase);

    protected static string Title(TextureKind kind) => kind switch
    {
        TextureKind.Color => L.T("Цвет"),
        TextureKind.Bump => L.T("Рельеф"),
        TextureKind.Specular => L.T("Блеск"),
        TextureKind.Emissive => L.T("Ночной свет"),
        TextureKind.Ambient => L.T("Затенение"),
        _ => L.T("Прозрачность"),
    };

    public Task ReplaceAsync(SlotRow slot, string file) => _main.Guard(async () =>
    {
        var catalog = _catalog!;
        var t = slot.Texture;
        var made = await Task.Run(() =>
        {
            Picture source = Picture.Load(file), original = Picture.Load(catalog.FullPath(t.Path));
            if (t.Kind == TextureKind.Bump) source = Seamless.BuildingRelief(source, original, Path.GetFileName(file));
            return NewTexture.Make(source, original, t.LowPath == null ? null : Picture.Load(catalog.FullPath(t.LowPath)));
        });
        _pending[t.Path] = (t, made);
        PendingChanged();
        if (Paints?.FirstOrDefault(p => p.Path == t.Path) is { } painted) { _paint = painted; Changed(nameof(Paint)); } // показать то, что поменяли
        await ShowSlotsAsync();
    });

    public Task ExportAsync(SlotRow slot, string file) => _main.Guard(async () =>
    {
        var from = _catalog!.FullPath(slot.Texture.Path);
        if (Path.GetFullPath(file).StartsWith(Path.GetFullPath(_catalog.GameRoot) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new ModException(L.T("В папку игры сохранять нельзя, выберите другую"));
        await Task.Run(() => File.Copy(from, file, true));
    });

    async Task RevertAsync(SlotRow slot)
    {
        // Первое нажатие снимает несохранённую замену, для сохранённой просит вернуть оригинал
        if (!_pending.Remove(slot.Texture.Path)) _pending[slot.Texture.Path] = (slot.Texture, null);
        PendingChanged();
        await ShowSlotsAsync();
    }

    public bool CanRevertAll => _selected?.Item.Textures.Any(t => _pending.ContainsKey(t.Path) || Ours(_owners.GetValueOrDefault(t.Path), _modName)) == true;

    protected virtual async Task RevertAllAsync()
    {
        if (_selected?.Item is not { } item) return;
        // Как и у одной картинки: сначала снимается несохранённое, и только потом сохранённое
        var fresh = item.Textures.Where(t => _pending.ContainsKey(t.Path)).ToList();
        foreach (var t in fresh) _pending.Remove(t.Path);
        if (fresh.Count == 0) foreach (var t in item.Textures.Where(t => Ours(_owners.GetValueOrDefault(t.Path), _modName))) _pending[t.Path] = (t, null);
        PendingChanged();
        await ShowSlotsAsync();
    }

    /// <summary>Несколько готовых картинок разом.</summary>
    protected async Task PutAsync(IEnumerable<(GameTexture Texture, NewTexture New)> made)
    {
        foreach (var (t, picture) in made) _pending[t.Path] = (t, picture);
        PendingChanged();
        await ShowSlotsAsync();
    }

    Task SaveAsync() => _main.Guard(async () =>
    {
        if (ModNames.Problem(_modName) is { } problem)
        {
            await _main.ShowAsync(new(L.T("Имя мода не подходит"), problem));
            return;
        }
        var changes = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
        foreach (var (t, made) in _pending.Values)
        {
            changes[t.Path] = made?.Png;
            if (t.LowPath != null) changes[t.LowPath] = made?.Low;
        }
        string? pack = null;
        await _main.Work(L.T("Сохраняю текстуры"), report => pack = _library.SaveOwn(_modName, changes, report));
        _pending.Clear();
        PendingChanged();
        await ReadOwnersAsync();
        await _main.RefreshAsync();
        await ShowSlotsAsync();
        if (_onlyChanged) Filter();
        if (pack == null) await _main.ShowAsync(new(L.T("Оригиналы возвращены"), L.F($"В моде «{_modName}» ничего не осталось, он удалён.")));
        else if (await _main.ShowAsync(new(L.F($"Мод «{_modName}» сохранён и включён"), L.T("Изменения появятся при следующем запуске игры.\n\nЭтот файл можно передать другому человеку:\n") + pack, Yes: L.T("Показать файл"))))
            _reveal(pack);
    });

    void PendingChanged()
    {
        Changed(nameof(HasUnsaved));
        Changed(nameof(CanSave));
        Changed(nameof(PendingText));
    }

    protected void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
