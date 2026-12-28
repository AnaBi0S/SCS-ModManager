using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media.Imaging;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <summary>Место для одной своей картинки.</summary>
public sealed class PictureSlot : INotifyPropertyChanged
{
    readonly Action<PictureSlot, string?> _changed;

    public event PropertyChangedEventHandler? PropertyChanged;

    public PictureSlot(string hint, Action<PictureSlot, string?> changed)
    {
        (_hint, _changed) = (hint, changed);
        Clear = new Command(_ => { Set(null, null); return Task.CompletedTask; });
    }

    readonly string _hint;
    public string Hint => L.T(_hint);
    /// <summary>Подсказка у рельефа: что сюда класть.</summary>
    public string? Help => _hint != "Рельеф" ? null
        : L.T("Лучше всего карта нормалей: в имени normal или nor, вид DX или GL неважен. Подойдёт и серая карта высот: height или disp.\n\nЕсли оставить пустым, программа сделает рельеф сама по картинке.\n\nЗатенение (ao) и шероховатость (roughness) сюда не подходят.");
    public ICommand Clear { get; }
    public Picture? Picture { get; private set; }
    public BitmapSource? Image { get; private set; }
    public bool HasPicture => Picture != null;
    /// <summary>То, что уже стоит из включённого мода. Показывается, пока не выбрана своя картинка.</summary>
    public BitmapSource? Installed { get; private set; }
    public BitmapSource? Shown => Image ?? Installed;

    public void SetInstalled(Picture? picture)
    {
        if (picture == null && Installed == null) return;
        Installed = picture?.Square().Resize(128, 128).ToImage();
        PropertyChanged?.Invoke(this, new(null));
    }

    public void Set(Picture? picture, string? file)
    {
        (Picture, Image) = (picture, picture?.Square().Resize(128, 128).ToImage());
        PropertyChanged?.Invoke(this, new(null)); // изменилось всё сразу
        _changed(this, file);
    }
}

public sealed record MaterialRow(GroundMaterialKind Kind, string RussianTitle, string RussianAbout, PictureSlot Color, PictureSlot Normal)
{
    public string Title => L.T(RussianTitle);
    public string About => L.T(RussianAbout);
}

public sealed class GroundViewModel : INotifyPropertyChanged
{
    public const string GroundMod = "SCSMM_Ground", OldGroundMod = "SCSMM_Ground_old";
    static readonly ShaderLook?[] Looks = [null, ShaderLook.Soft, ShaderLook.Normal, ShaderLook.Strong];
    static readonly int[] Spans = [4, 8, 16], Repeats = [4, 8, 16];

    readonly MainViewModel _main;
    readonly ModLibrary _library;
    GroundAtlas? _atlas;
    TweakState _state = new(GroundDetail.Unknown, null, null);
    BitmapSource? _before, _after, _coverPreview;
    string _coverName = "", _coverNameEn = "", _stateText = "", _groundName = GroundMod;
    string? _installedText;
    int _coverSize = 1, _repeat = 2, _map = 4, _detail, _look, _previewTurn;
    double _ownColor = 0.5;

    public event PropertyChangedEventHandler? PropertyChanged;

    public GroundViewModel(MainViewModel main, ModLibrary library)
    {
        (_main, _library) = (main, library);
        CoverNormal = new("Рельеф", (_, _) => { });
        CoverColor = new("Картинка", (slot, file) => { ShowCover(); _ = FindReliefAsync(file, CoverNormal); });
        Materials =
        [
            Row(GroundMaterialKind.Grass, "Трава", "основная часть карты"),
            Row(GroundMaterialKind.Dirt, "Голая земля", ""),
            Row(GroundMaterialKind.Sand, "Песок", "пляжи, а в пустыне почти всё"),
            Row(GroundMaterialKind.Rock, "Камень", "скалы и обрывы"),
        ];
        CreateCover = new Command(_ => CreateCoverAsync());
        BuildGround = new Command(_ => BuildGroundAsync());
        RemoveGround = new Command(_ => RemoveGroundAsync());
        ApplyTweaks = new Command(_ => TweakAsync((GroundDetail)(_detail + 1), Looks[_look]));
        ResetTweaks = new Command(_ => TweakAsync(GroundDetail.Game, null));
        main.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.CanChange)) Refresh(); };

        MaterialRow Row(GroundMaterialKind kind, string title, string about)
        {
            var normal = new PictureSlot("Рельеф", (slot, file) => _ = PreviewAsync());
            return new(kind, title, about, new("Картинка", (slot, file) => { _ = PreviewAsync(); _ = FindReliefAsync(file, normal); }), normal);
        }
    }

    public ICommand CreateCover { get; }
    public ICommand BuildGround { get; }
    public ICommand RemoveGround { get; }
    public ICommand ApplyTweaks { get; }
    public ICommand ResetTweaks { get; }

    // Покрытие для кисти
    public PictureSlot CoverColor { get; }
    public PictureSlot CoverNormal { get; }
    public string CoverName { get => _coverName; set { _coverName = value; Changed(); Refresh(); } }
    /// <summary>Для английской игры. Пустое - взять основное название.</summary>
    public string CoverNameEn { get => _coverNameEn; set { _coverNameEn = value; Changed(); } }
    public int CoverSize { get => _coverSize; set { _coverSize = value; Changed(); } }
    public BitmapSource? CoverPreview { get => _coverPreview; private set { _coverPreview = value; Changed(); } }
    public bool CanCreateCover => _main.CanChange && CoverColor.HasPicture && _coverName.Trim() != "";

    // Земля карты
    public IReadOnlyList<MaterialRow> Materials { get; }
    public IReadOnlyList<string> MapNames => [L.T("Альпы"), L.T("Пустыня"), L.T("Тропики"), L.T("Саванна"), L.T("Умеренная"), L.T("Умеренная с рекой"), L.T("Тундра")];
    public int Map { get => _map; set { _map = value; Changed(); _ = PreviewAsync(); } }
    public int Repeat { get => _repeat; set { _repeat = value; Changed(); _ = PreviewAsync(); } }
    public double OwnColor { get => _ownColor; set { _ownColor = value; Changed(); _ = PreviewAsync(); } }
    public BitmapSource? Before { get => _before; private set { _before = value; Changed(); } }
    /// <summary>Какая земля стоит сейчас. Null - игровая.</summary>
    public string? InstalledText { get => _installedText; private set { _installedText = value; Changed(); Changed(nameof(BeforeText)); } }
    public string BeforeText => _installedText == null ? L.T("В игре") : L.T("Сейчас");
    public BitmapSource? After { get => _after; private set { _after = value; Changed(); } }
    public bool CanBuild => _main.CanChange && _atlas != null && Materials.Any(m => m.Color.HasPicture);

    // Чёткость
    public int Detail { get => _detail; set { _detail = value; Changed(); Refresh(); } }
    public int Look { get => _look; set { _look = value; Changed(); Refresh(); } }
    public string StateText { get => _stateText; private set { _stateText = value; Changed(); } }
    public bool CanUseTweaks => _main.CanChange && _state.Detail != GroundDetail.Unknown;
    public bool CanApply => CanUseTweaks && ((GroundDetail)(_detail + 1) != _state.Detail || Looks[_look] != _state.Look);
    public bool CanReset => CanUseTweaks && (_state.Detail != GroundDetail.Game || _state.Look != null);

    public void Reset()
    {
        _atlas = null;
        _state = new(GroundDetail.Unknown, null, null);
        (Before, After, InstalledText) = (null, null, null);
        foreach (var m in Materials) { m.Color.SetInstalled(null); m.Normal.SetInstalled(null); }
        Refresh();
    }

    public Task OpenAsync() => _main.Guard(async () =>
    {
        if (_main.Game is not { } game) { StateText = L.T("Сначала укажите папку игры наверху"); return; }
        await ReadStateAsync(game);
        _atlas ??= await Task.Run(() => new GroundAtlas(game.Root));
        Refresh();
        await PreviewAsync();
    });

    async Task ReadStateAsync(GameInstall game)
    {
        _state = await Task.Run(() => GameTweaks.Read(game.Root));
        if (_state.Detail != GroundDetail.Unknown) _detail = (int)_state.Detail - 1;
        _look = Math.Max(0, Array.IndexOf(Looks, _state.Look));
        ShowState();
        Changed(nameof(Detail));
        Changed(nameof(Look));
        Refresh();
    }

    /// <summary>Перечитывает тексты после смены языка.</summary>
    public void Relanguage()
    {
        if (_main.Game != null && _state != new TweakState(GroundDetail.Unknown, null, null)) ShowState();
    }

    void ShowState() =>
        StateText = _state.Problem != null ? L.F($"Менять нельзя: {_state.Problem}")
            : L.T("Сейчас: ") + _state.Detail switch
            {
                GroundDetail.Game => L.T("как в игре, земля размыта"),
                GroundDetail.Full => L.T("полная, 2048"),
                GroundDetail.Extra => L.T("экспериментальная, 4096"),
                _ => L.T("неизвестно"),
            } + (_state.Look == null ? L.T(", шейдер игры") : L.T(", шейдер с деталями"));

    public Task LoadAsync(PictureSlot slot, string file) => _main.Guard(async () =>
    {
        bool relief = slot == CoverNormal || Materials.Any(m => m.Normal == slot);
        slot.Set(await Task.Run(() =>
        {
            var picture = Picture.Load(file);
            if (relief && Seamless.ReliefProblem(picture, Path.GetFileName(file)) is { } problem) throw new ModException(problem);
            return picture;
        }), file);
    });

    static readonly string[] ColorWords = ["_basecolor", "_base_color", "_base", "_diffuse", "_diff", "_albedo", "_color", "_col"];
    static readonly string[] ReliefWords = ["_normal", "_normaldx", "_normalgl", "_normal_dx", "_normal_gl", "_normal_directx", "_normal_opengl", "_nor_dx", "_nor_gl", "_nor", "_bump", "_n", "_displacement", "_disp", "_height"];

    /// <summary>Файл рельефа рядом с картинкой: сначала карта нормалей, потом высоты. Понимает имена с Poly Haven (x_diff_1k - x_disp_1k) и ambientCG (x_Color - x_NormalDX).</summary>
    public static string? FindRelief(string file)
    {
        string dir = Path.GetDirectoryName(file)!, stem = Path.GetFileNameWithoutExtension(file);
        foreach (var relief in ReliefWords)
            foreach (var name in ColorWords.Where(w => stem.Contains(w, StringComparison.OrdinalIgnoreCase))
                .Select(w => stem.Replace(w, relief, StringComparison.OrdinalIgnoreCase)).Append(stem + relief))
                foreach (var ext in new[] { ".png", ".jpg" })
                    if (File.Exists(Path.Combine(dir, name + ext))) return Path.Combine(dir, name + ext);
        return null;
    }

    /// <summary>Рядом с картинкой часто лежит её карта нормалей, берём её сами.</summary>
    Task FindReliefAsync(string? file, PictureSlot normal)
    {
        if (file == null) return Task.CompletedTask;
        if (FindRelief(file) is { } found) return LoadAsync(normal, found);
        normal.Set(null, null); // рельеф от прежней картинки к новой не подходит
        return Task.CompletedTask;
    }

    void ShowCover()
    {
        Refresh();
        if (CoverColor.Picture is not { } p) { CoverPreview = null; return; }
        // Четыре повтора рядом: сразу видно, есть ли шов
        const int half = 128;
        var one = p.Square().Resize(half, half).Pixels;
        var four = new byte[half * half * 16];
        for (int y = 0; y < half * 2; y++)
            for (int x = 0; x < 2; x++) Array.Copy(one, y % half * half * 4, four, (y * half * 2 + x * half) * 4, half * 4);
        CoverPreview = new Picture(half * 2, half * 2, four).ToImage();
    }

    Task CreateCoverAsync() => _main.Guard(async () =>
    {
        var (name, color, normal, span) = (_coverName.Trim(), CoverColor.Picture!, CoverNormal.Picture, Spans[_coverSize]);
        var mod = BrushCover.ModName(name);
        bool exists = await Task.Run(() => _library.List().Any(m => m.Name.Equals(mod, StringComparison.OrdinalIgnoreCase)));
        if (exists && !await _main.ShowAsync(new(L.F($"Заменить покрытие «{mod}»?"), L.T("Покрытие с таким именем уже есть. В городах, где оно нарисовано, вид изменится."), Yes: L.T("Заменить"), No: L.T("Отмена")))) return;
        var english = _coverNameEn;
        await _main.Work(L.T("Создаю покрытие"), report => _library.SaveOwn(mod, BrushCover.Files(name, english, color, normal, span), report));
        await _main.RefreshAsync();
        await _main.ShowAsync(new(L.F($"Покрытие «{name}» готово"), L.F($"Это мод «{mod}», он включён. После запуска игры ищите покрытие в меню рядом с асфальтом и бетоном.")));
    });

    GroundRecipe Recipe() => new(Materials.Where(m => m.Color.HasPicture).ToDictionary(m => m.Kind, m => new GroundMaterial(m.Color.Picture!, m.Normal.Picture)),
        Repeats[_repeat], _ownColor, _state.Detail != GroundDetail.Extra);

    Task PreviewAsync() => _main.Guard(async () =>
    {
        Refresh();
        int turn = ++_previewTurn;
        if (_atlas is not { } atlas) return;
        await Task.Delay(150); // ползунок двигают быстро, считаем только последнее положение
        if (turn != _previewTurn) return;
        var (recipe, map) = (Recipe(), GroundAtlas.Maps[_map]);
        var (before, after, text, samples) = await Task.Run(() =>
        {
            var live = Installed(atlas, map);
            var old = GroundAtlas.GrassSample(live?.Color ?? atlas.Original(map).Color, recipe.HalfDetail).ToImage();
            var made = recipe.Materials.Count == 0 ? null : GroundAtlas.GrassSample(atlas.Build(map, GroundAtlas.Prepare(recipe)).Color, recipe.HalfDetail).ToImage();
            // Выбрана своя картинка - земля соберётся заново, прежние материалы в неё не войдут
            return (old, made, live?.Text, live is { } l && recipe.Materials.Count == 0 ? atlas.Samples(map, l.Color, l.Bump) : null);
        });
        if (turn != _previewTurn) return;
        (Before, After, InstalledText) = (before, after, text);
        foreach (var m in Materials)
        {
            m.Color.SetInstalled(samples?[(int)m.Kind]?.Color);
            m.Normal.SetInstalled(samples?[(int)m.Kind]?.Bump);
        }
    });

    /// <summary>Земля этой карты из включённого мода или положенная вручную.</summary>
    (Picture Color, Picture Bump, string Text)? Installed(GroundAtlas atlas, string map)
    {
        string path = GroundAtlas.ColorPath(map);
        string? color = _library.FindLive(path), bump = _library.FindLive(GroundAtlas.BumpPath(map));
        if (color == null && bump == null) return null;
        try
        {
            var game = atlas.Original(map);
            var text = (color == null ? _library.OwnerOf(GroundAtlas.BumpPath(map)) : _library.OwnerOf(path)) is { } mod ? L.F($"Сейчас включена земля «{mod}», её картинки показаны ниже.") : L.T("Сейчас стоит земля не из модов, её картинки показаны ниже.");
            return (color == null ? game.Color : GroundAtlas.LoadLive(color), bump == null ? game.Bump : GroundAtlas.LoadLive(bump),
                text + " " + L.T("Если выбрать новую картинку, земля соберётся заново, и всё, что не выбрано, станет как в игре."));
        }
        catch (ModException) { return null; } // повреждённую картинку показать нельзя, но вкладка должна работать
    }

    Task BuildGroundAsync() => _main.Guard(async () =>
    {
        var (atlas, recipe) = (_atlas!, Recipe());
        var mods = await Task.Run(_library.List);
        var stored = await Task.Run(_library.ListStored);
        var busy = mods.Where(m => m.State == ModState.Enabled && GroundAtlas.HasOnlyGround(m)).Select(m => m.Name).ToList();
        ModInfo? Named(string name) => mods.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var input = new PromptInput(L.T("Название мода, только латиницей"), _groundName, name => ModNames.Problem(name)
            ?? (Named(name) is { } m && (!GroundAtlas.HasOnlyGround(m) || m.Description != ModLibrary.OwnMark)
                || stored.Any(s => s.ModName.Equals(name, StringComparison.OrdinalIgnoreCase) && (s.Manifest.Description != ModLibrary.OwnMark || !s.Manifest.Files.All(GroundAtlas.IsGround)))
                ? L.T("Это имя занято другим модом") : null));
        if (!await _main.ShowAsync(new(L.T("Как назвать землю?"), L.T("Подойдут латинские буквы, цифры, пробел, дефис и подчёркивание. Если земля с таким названием уже установлена, она заменится новой.")
            + (busy.Count > 0 ? L.F($"\n\nСейчас включена земля «{string.Join("», «", busy)}». Если название будет другим, она выключится и останется в списке.") : ""),
            Yes: L.T("Собрать"), No: L.T("Отмена"), Input: input))) return;
        var mod = _groundName = input.Text.Trim();
        if (!await ClearLooseAsync(L.T("Она уступит место новой."))) return;
        await _main.Work(L.T("Собираю землю"), report =>
        {
            var prepared = GroundAtlas.Prepare(recipe);
            report(0.1);
            var files = new Dictionary<string, byte[]?>(StringComparer.OrdinalIgnoreCase);
            foreach (var map in GroundAtlas.Maps)
                foreach (var (path, png) in atlas.Files(map, prepared))
                {
                    files[path] = png;
                    report(0.1 + 0.6 * files.Count / (GroundAtlas.Maps.Length * 2));
                }
            var off = busy.Where(b => !b.Equals(mod, StringComparison.OrdinalIgnoreCase)).ToList();
            foreach (var b in off) _library.Disable(b);
            try { _library.SaveOwn(mod, files, part => report(0.7 + 0.3 * part)); }
            catch
            {
                foreach (var b in off) _library.Enable(b); // без новой земли прежняя должна остаться включённой
                throw;
            }
        });
        await _main.RefreshAsync();
        await PreviewAsync();
        await _main.ShowAsync(new(L.T("Земля собрана"), L.F($"Это мод «{mod}», он включён для всех карт. Изменения появятся при следующем запуске игры.")
            + (_state.Detail == GroundDetail.Game ? L.T("\n\nСейчас игра рисует землю размыто. Чтобы увидеть детали, включите полную чёткость ниже.") : "")));
    });

    /// <summary>Земля, поставленная до менеджера, превращается в мод и уходит в хранилище. Ничего не теряется.</summary>
    async Task<bool> ClearLooseAsync(string why)
    {
        var loose = await Task.Run(() => _library.FindLooseFiles().Where(GroundAtlas.IsGround).ToList());
        if (loose.Count == 0) return true;
        if (!await _main.ShowAsync(new(L.T("Уже стоит другая земля"), L.F($"Она поставлена без менеджера, картинок: {loose.Count}. {why} ")
            + L.F($"Копия останется в списке модов под именем «{OldGroundMod}», её можно будет вернуть."), Yes: L.T("Продолжить"), No: L.T("Отмена")))) return false;
        await _main.Work(() =>
        {
            var taken = _library.List().Select(m => m.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = OldGroundMod;
            for (int i = 2; taken.Contains(name); i++) name = OldGroundMod + i;
            _library.Adopt(name, loose);
            _library.Remove(name);
        });
        return true;
    }

    Task RemoveGroundAsync() => _main.Guard(async () =>
    {
        if (!await ClearLooseAsync(L.T("Вернётся земля игры."))) return;
        var mods = await Task.Run(() => _library.List().Where(m => m.State != ModState.Broken && GroundAtlas.HasOnlyGround(m)).Select(m => m.Name).ToList());
        if (mods.Count > 0)
        {
            if (!await _main.ShowAsync(new(L.T("Вернуть землю игры?"), L.T("Эти моды будут удалены, их копии останутся в списке."), null, mods, L.T("Вернуть"), L.T("Отмена")))) return;
            await _main.Work(() => { foreach (var m in mods) _library.Remove(m); });
        }
        await _main.RefreshAsync();
        await PreviewAsync();
        await _main.ShowAsync(new(L.T("Стоит земля игры"), L.T("Своих картинок земли больше нет. Чёткость и шейдер настраиваются отдельно, ниже.")));
    });

    Task TweakAsync(GroundDetail detail, ShaderLook? look) => _main.Guard(async () =>
    {
        var game = _main.Game!;
        var plan = await Task.Run(() => GameTweaks.Plan(game.Root, detail, look));
        if (plan.Count > 0)
        {
            bool back = detail == GroundDetail.Game && look == null;
            var rebuild = (detail == GroundDetail.Extra) != (_state.Detail == GroundDetail.Extra) ? L.T("\n\nСвою землю после этого соберите заново: рисунок подгоняется под выбранную чёткость.") : "";
            if (!await _main.ShowAsync(new(back ? L.T("Вернуть файлы игры?") : L.T("Изменить файлы игры?"),
                (back ? L.T("Эти файлы станут такими, какими их выпустила EA.") : L.T("Это единственное, что менеджер меняет в самой папке игры. Копии оригиналов сохранятся, вернуть их можно одной кнопкой.")) + rebuild,
                detail == GroundDetail.Extra ? L.T("4096 - эксперимент. Игра занимает примерно на 200-350 МБ больше, игру дольше 15 минут мы не проверяли. Если начнутся вылеты, верните 2048.") : null,
                [.. plan.Select(c => Path.GetRelativePath(game.Root, c.File))], back ? L.T("Вернуть") : L.T("Изменить"), L.T("Отмена")))) return;
            await _main.Work(() => _library.ChangeGame(plan));
        }
        await ReadStateAsync(game);
        await PreviewAsync();
    });

    void Refresh()
    {
        foreach (var n in new[] { nameof(CanCreateCover), nameof(CanBuild), nameof(CanUseTweaks), nameof(CanApply), nameof(CanReset) }) Changed(n);
    }

    void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
