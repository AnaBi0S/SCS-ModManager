using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <summary>Своя картинка неба и то, как её читать.</summary>
public sealed class SkySlot : INotifyPropertyChanged
{
    readonly Action _changed;
    int _layout;

    public event PropertyChangedEventHandler? PropertyChanged;

    public SkySlot(string title, Action changed)
    {
        (RussianTitle, _changed) = (title, changed);
        Slot = new("Картинка", (slot, _) =>
        {
            Cube = null;
            if (slot.Picture is { } p) _layout = (int)SkyPainter.Guess(p);
            Update();
        });
    }

    string RussianTitle { get; }
    public string Title => L.T(RussianTitle);
    public PictureSlot Slot { get; }
    public bool HasPicture => Slot.HasPicture;
    /// <summary>Стороны куба, если картинка собрана из них: окно откроется с ними же.</summary>
    public IReadOnlyList<Picture?>? Cube { get; private set; }

    public void SetCube(IReadOnlyList<Picture?> sides, Picture panorama) { Slot.Set(panorama, null); Cube = sides; }

    /// <summary>Номер в SkyLayout.</summary>
    public int Layout { get => _layout; set { if (value < 0 || value == _layout) return; _layout = value; Update(); } }

    /// <summary>Чья картинка стоит сейчас. Null - игровая или уже выбрана своя.</summary>
    public string? InstalledText => HasPicture ? null : _installed;
    string? _installed;

    public void SetInstalled(Picture? picture, string? text)
    {
        Slot.SetInstalled(picture);
        _installed = text;
        PropertyChanged?.Invoke(this, new(nameof(InstalledText)));
    }

    void Update() { PropertyChanged?.Invoke(this, new(null)); _changed(); }

    /// <param name="size">0 - по размеру исходной картинки.</param>
    public Func<Picture>? Painter(Skies skies, double lift, int size = 0)
    {
        if (Slot.Picture is not { } p) return null;
        var layout = (SkyLayout)_layout;
        return () => SkyPainter.Paint(skies.Dome, p, layout, lift, size == 0 ? SkyPainter.SizeFor(p, layout) : size);
    }
}

public sealed class SkyViewModel : INotifyPropertyChanged
{
    public const string SkyMod = "SCSMM_Sky";
    const double DaySeconds = 24; // сутки в просмотре

    readonly MainViewModel _main;
    readonly ModLibrary _library;
    readonly DispatcherTimer _clock = new(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(33) };
    Skies? _skies;
    SkyScene? _scene;
    string _name = SkyMod;
    int _set, _turn;
    double _hour = 12, _lift = 3;
    DateTime _tick;

    public event PropertyChangedEventHandler? PropertyChanged;

    public SkyViewModel(MainViewModel main, ModLibrary library)
    {
        (_main, _library) = (main, library);
        Day = new("День", () => _ = PreviewAsync());
        Night = new("Ночь", () => _ = PreviewAsync());
        Build = new Command(_ => BuildAsync());
        Remove = new Command(_ => RemoveAsync());
        Play = new Command(_ => { IsPlaying = !IsPlaying; return Task.CompletedTask; });
        _clock.Tick += (_, _) =>
        {
            var now = DateTime.UtcNow;
            Hour = (_hour + (now - _tick).TotalSeconds * 24 / DaySeconds) % 24;
            _tick = now;
        };
        main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.CanChange)) Refresh();
            if (e.PropertyName == nameof(MainViewModel.SelectedTab)) IsPlaying = false;
        };
    }

    public ICommand Build { get; }
    public ICommand Remove { get; }
    public ICommand Play { get; }
    public SkySlot Day { get; }
    public SkySlot Night { get; }

    public IReadOnlyList<string>? SetNames => _skies == null ? null : [L.T("Все города"), .. _skies.Sets.Select(s => s.Name)];
    /// <summary>0 - все города, дальше наборы по порядку.</summary>
    public int Set { get => _set; set { if (value < 0) return; _set = value; Changed(); _ = PreviewAsync(); } }
    public double Lift { get => _lift; set { _lift = value; Changed(); _ = PreviewAsync(); } }
    public double Hour { get => _hour; set { _hour = Math.Clamp(value, 0, 24); Changed(); Changed(nameof(HourText)); } }
    public string HourText { get { int m = (int)(_hour * 60) % 1440; return $"{m / 60:00}:{m % 60:00}"; } }
    public bool IsPlaying
    {
        get => _clock.IsEnabled;
        set
        {
            if (value == _clock.IsEnabled) return;
            _tick = DateTime.UtcNow;
            _clock.IsEnabled = value;
            Changed();
            Changed(nameof(PlayText));
        }
    }
    public string PlayText => IsPlaying ? L.T("Пауза") : L.T("Прокрутить сутки");
    public SkyScene? Scene { get => _scene; private set { _scene = value; Changed(); } }
    public bool CanBuild => _main.CanChange && _skies != null && (Day.HasPicture || Night.HasPicture);

    IReadOnlyList<SkySet> Chosen => _skies == null ? [] : _set == 0 ? _skies.Sets : [_skies.Sets[_set - 1]];

    /// <summary>Чего ждать в этом городе: заметность дневной картинки и общие файлы.</summary>
    public string Note
    {
        get
        {
            if (_skies == null) return "";
            if (_set == 0) return L.T("Заметность дневной картинки зависит от города: где-то она закрывает небо целиком, а в финансовом центре днём почти не видна.");
            var set = Chosen[0];
            int min = (int)Math.Round(Math.Clamp(set.Clouds.Min, 0, 1) * 100), max = (int)Math.Round(Math.Clamp(set.Clouds.Max, 0, 1) * 100);
            var text = min == max ? L.F($"В полдень игра показывает дневную картинку на {max}%.") : L.F($"В полдень игра показывает дневную картинку на {min}-{max}%, смотря какой город.");
            if (set.Day.Equals(set.Night, StringComparison.OrdinalIgnoreCase)) text += " " + L.T("Днём и ночью здесь одна картинка, используется дневная.");
            bool none = !Day.HasPicture && !Night.HasPicture;
            var shared = _skies.SharedWith(set, Day.HasPicture || none, Night.HasPicture || none).Select(s => s.Name).ToList();
            return shared.Count == 0 ? text : text + " " + L.F($"Картинки общие, изменятся и эти: {string.Join("; ", shared)}.");
        }
    }

    public void Reset() { (_skies, Scene, _set) = (null, null, 0); IsPlaying = false; Changed(null); }

    /// <summary>Перечитывает названия после смены языка.</summary>
    public void Relanguage() { _skies = null; Changed(null); }

    public Task OpenAsync() => _main.Guard(async () =>
    {
        if (_main.Game is not { } game) return;
        if (_skies != null) { await PreviewAsync(); return; } // моды могли включить или выключить
        var skies = await Task.Run(() => Skies.Load(game.Root));
        if (_main.Game != game) return;
        int keep = _set;
        _skies = skies;
        Changed(nameof(SetNames)); // список сбрасывает выбор
        _set = keep;
        Changed(null);
        await PreviewAsync();
    });

    public Task LoadAsync(SkySlot slot, string file) => _main.Guard(async () => slot.Slot.Set(await Task.Run(() => Picture.Load(file)), file));

    public Task AssembleAsync(SkySlot slot, IReadOnlyList<Picture?> sides) => _main.Guard(async () => slot.SetCube(sides, await Task.Run(() => SkyCube.ToPanorama(sides))));

    Task PreviewAsync() => _main.Guard(async () =>
    {
        Refresh();
        int turn = ++_turn;
        await Task.Delay(120); // ползунок двигают быстро
        if (turn != _turn || _skies is not { } skies) return;
        var set = Chosen[0];
        var (day, night) = (Day.Painter(skies, _lift, 1024), Night.Painter(skies, _lift, 1024));
        bool same = set.Day.Equals(set.Night, StringComparison.OrdinalIgnoreCase);
        var (scene, dayNow, nightNow) = await Task.Run(() =>
        {
            var (dayNow, nightNow) = (Installed(set.Day), same ? default : Installed(set.Night));
            var light = Shown(day, dayNow.Picture, set.Day);
            return (new SkyScene(skies.Dome, set, light, same ? light : Shown(night, nightNow.Picture, set.Night)), dayNow, nightNow);
        });
        if (turn != _turn) return;
        Scene = scene;
        Day.SetInstalled(dayNow.Picture, dayNow.Text);
        Night.SetInstalled(nightNow.Picture, nightNow.Text);

        (Picture? Picture, string? Text) Installed(string file)
        {
            if (_library.FindLive(file) is not { } live) return default;
            try { return (Picture.Load(live), _library.OwnerOf(file) is { } mod ? L.F($"Сейчас из мода «{mod}»") : L.T("Сейчас стоит картинка не из модов")); }
            catch (ModException) { return default; } // повреждённая картинка не должна мешать вкладке
        }

        BitmapSource Shown(Func<Picture>? own, Picture? installed, string file)
        {
            var p = own?.Invoke() ?? installed ?? Picture.Load(Path.Combine(skies.GameRoot, file));
            var image = BitmapSource.Create(p.Width, p.Height, 96, 96, PixelFormats.Bgra32, null, p.Pixels, p.Width * 4);
            image.Freeze();
            return image;
        }
    });

    Task BuildAsync() => _main.Guard(async () =>
    {
        var skies = _skies!;
        var targets = Skies.Targets(Chosen, Day.HasPicture, Night.HasPicture);
        if (targets.Count == 0) throw new ModException(L.T("Днём и ночью здесь одна картинка. Выберите дневную."));
        var mods = await Task.Run(_library.List);
        var stored = await Task.Run(_library.ListStored);
        var busy = mods.Where(m => m.State == ModState.Enabled && Skies.HasOnlySky(m) && m.Files.Any(targets.ContainsKey)).Select(m => m.Name).ToList();
        ModInfo? Named(string name) => mods.FirstOrDefault(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var input = new PromptInput(L.T("Название мода, только латиницей"), _name, name => ModNames.Problem(name)
            ?? (Named(name) is { } m && (!Skies.HasOnlySky(m) || m.Description != ModLibrary.OwnMark)
                || stored.Any(s => s.ModName.Equals(name, StringComparison.OrdinalIgnoreCase) && (s.Manifest.Description != ModLibrary.OwnMark || !s.Manifest.Files.All(Skies.IsSky)))
                ? L.T("Это имя занято другим модом") : null));
        if (!await _main.ShowAsync(new(L.T("Как назвать небо?"), L.T("Подойдут латинские буквы, цифры, пробел, дефис и подчёркивание. Если небо с таким названием уже есть, новые картинки добавятся к нему или заменят прежние.")
            + (busy.Count > 0 ? L.F($"\n\nТе же картинки меняет «{string.Join("», «", busy)}». Если название будет другим, этот мод выключится и останется в списке, а картинки неба, которых вы сейчас не меняете, перейдут в новый.") : ""),
            Yes: L.T("Собрать"), No: L.T("Отмена"), Input: input))) return;
        var mod = _name = input.Text.Trim();
        var (day, night) = (Day.Painter(skies, _lift), Night.Painter(skies, _lift));
        await _main.Work(L.T("Собираю небо"), report =>
        {
            byte[]? Png(Func<Picture>? paint) { if (paint == null) return null; var p = paint(); return p.ToPng(p.HasAlpha); }
            var (light, dark) = (Png(day), Png(night));
            report(0.5);
            var files = targets.ToDictionary(t => t.Key, t => t.Value ? dark : light, StringComparer.OrdinalIgnoreCase);
            var off = busy.Where(b => !b.Equals(mod, StringComparison.OrdinalIgnoreCase)).ToList();
            // Остальные картинки прежнего неба остаются на месте, как и показано в просмотре
            foreach (var m in mods.Where(m => off.Contains(m.Name)))
                foreach (var f in m.Files.Except(m.Missing, StringComparer.OrdinalIgnoreCase))
                    if (Skies.IsSky(f) && !files.ContainsKey(f)) files[f] = File.ReadAllBytes(_library.PathOf(m, f));
            foreach (var b in off) _library.Disable(b);
            try { _library.SaveOwn(mod, files, part => report(0.5 + 0.5 * part)); }
            catch
            {
                foreach (var b in off) _library.Enable(b); // без нового неба прежнее должно остаться
                throw;
            }
        });
        await _main.RefreshAsync();
        await PreviewAsync();
        await _main.ShowAsync(new(L.T("Небо собрано"), L.F($"Это мод «{mod}», он включён. Небо изменится при следующем запуске игры.")));
    });

    Task RemoveAsync() => _main.Guard(async () =>
    {
        var mods = await Task.Run(() => _library.List().Where(m => m.State != ModState.Broken && Skies.HasOnlySky(m)).Select(m => m.Name).ToList());
        if (mods.Count == 0) { await _main.ShowAsync(new(L.T("Стоит небо игры"), L.T("Модов, которые меняют только небо, нет."))); return; }
        if (!await _main.ShowAsync(new(L.T("Вернуть небо игры?"), L.T("Эти моды будут удалены, их копии останутся в списке."), null, mods, L.T("Вернуть"), L.T("Отмена")))) return;
        await _main.Work(() => { foreach (var m in mods) _library.Remove(m); });
        await _main.RefreshAsync();
        await PreviewAsync();
    });

    void Refresh() { Changed(nameof(CanBuild)); Changed(nameof(Note)); }
    void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
