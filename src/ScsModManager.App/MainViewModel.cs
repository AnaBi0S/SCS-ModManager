using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using ScsModManager.Core;

namespace ScsModManager.App;

public sealed class Command(Func<object?, Task> run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? parameter) => true;
    public async void Execute(object? parameter) => await run(parameter);
}

/// <summary>Поле ввода в вопросе. Пока проверка находит ошибку, согласиться нельзя.</summary>
public sealed class PromptInput(string label, string text, Func<string, string?> check) : INotifyPropertyChanged
{
    string _text = text;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string Label => label;
    public string Text { get => _text; set { _text = value; PropertyChanged?.Invoke(this, new(null)); } }
    public string? Error => check(_text.Trim());
    public bool IsValid => Error == null;
}

/// <summary>Галочка в вопросе.</summary>
public sealed class PromptOption(string text)
{
    public string Text => text;
    public bool IsOn { get; set; }
}

/// <summary>Имя мода становится именем файла, а игру с кириллицей в нём мы не проверяли.</summary>
public static class ModNames
{
    public static string? Problem(string name) =>
        name == "" ? L.T("Введите название")
        : name.Length > 60 ? L.T("Не длиннее 60 знаков")
        : !name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-' or ' ') ? L.T("Только латинские буквы, цифры, пробел, дефис и подчёркивание")
        : !ModPath.IsSafeName(name) ? L.T("Windows не разрешает такое имя файла") : null;
}

/// <summary>Вопрос или сообщение поверх списка. Без Yes это просто сообщение.</summary>
public sealed record Prompt(string Title, string Text, string? Warning = null, IReadOnlyList<string>? Details = null,
    string? Yes = null, string? No = null, PromptInput? Input = null, PromptOption? Option = null)
{
    public string NoText => No ?? L.T("Закрыть");
    public TaskCompletionSource<bool> Answer { get; } = new();
}

/// <param name="StoredFile">Пакет в хранилище, если мод не установлен.</param>
public sealed record ModRow(string Name, string Details, string? Warning, bool IsOn, bool CanToggle, bool CanRemove, string? StoredFile, IReadOnlyList<ModPicture>? Pictures = null)
{
    public bool HasPictures => Pictures is { Count: > 0 };
    public bool CanInstall => StoredFile != null;
}

public sealed class MainViewModel : INotifyPropertyChanged
{
    static string CityNote => L.T("В городах, где вы использовали этот мод, его покрытия и здания пропадут. ")
        + L.T("Если сохранить такой город без мода, они могут не вернуться.");

    readonly ModLibrary _library;
    readonly Func<bool> _isGameRunning;
    readonly Action<GameInstall> _launch;
    GameInstall? _game;
    Task<TextureCatalog>? _catalog;
    Prompt? _prompt;
    string _status = "";
    bool _isGameOn, _isBusy;
    int _tab;
    string? _progressText;
    double _progress;

    public event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<ModRow> Mods { get; } = [];
    public TexturesViewModel Textures { get; }
    public RoadsViewModel Roads { get; }
    public GroundViewModel Ground { get; }
    public SkyViewModel Sky { get; }
    public ICommand Toggle { get; }
    public ICommand Remove { get; }
    public ICommand InstallStored { get; }
    public ICommand Restore { get; }
    public ICommand Erase { get; }
    public ICommand EraseCopies { get; }
    public ICommand Launch { get; }
    public ICommand Yes { get; }
    public ICommand No { get; }

    public MainViewModel(ModLibrary library, GameInstall? game, Func<bool> isGameRunning, Action<GameInstall> launch, Action<string>? reveal = null)
    {
        (_library, _game, _isGameRunning, _launch) = (library, game, isGameRunning, launch);
        Textures = new(this, library, reveal ?? (_ => { }));
        Roads = new(this, library, reveal ?? (_ => { }));
        Ground = new(this, library);
        Sky = new(this, library);
        Toggle = new Command(p => ToggleAsync((ModRow)p!));
        Remove = new Command(p => RemoveAsync((ModRow)p!));
        InstallStored = new Command(p => InstallAsync([((ModRow)p!).StoredFile!]));
        Restore = new Command(_ => RestoreAsync());
        Erase = new Command(p => EraseAsync((ModRow)p!));
        EraseCopies = new Command(_ => EraseCopiesAsync());
        Launch = new Command(_ => LaunchAsync());
        Yes = new Command(_ => Reply(true));
        No = new Command(_ => Reply(false));
    }

    public GameInstall? Game { get => _game; set { _game = value; _catalog = null; Textures.Reset(); Roads.Reset(); Ground.Reset(); Sky.Reset(); OpenTab(); Changed(); Changed(nameof(GameText)); Changed(nameof(CanLaunch)); } }
    public string GameText => _game == null ? L.T("Игра не найдена. Укажите её папку") : _game.Root;
    public Prompt? Prompt { get => _prompt; private set { _prompt = value; Changed(); Changed(nameof(HasPrompt)); Changed(nameof(CanUseList)); } }
    /// <summary>0 - моды, 1 - модели, 2 - дороги, 3 - земля, 4 - небо.</summary>
    public int SelectedTab { get => _tab; set { _tab = value; Changed(); OpenTab(); } }
    /// <summary>0 - русский, 1 - английский.</summary>
    public int Language
    {
        get => L.IsEnglish ? 1 : 0;
        set { if (value is 0 or 1 && value != Language) LanguageChosen?.Invoke(value == 1); }
    }
    /// <summary>Окно надо построить заново: тексты разметки читаются один раз.</summary>
    public event Action<bool>? LanguageChosen;

    public Task SetLanguageAsync(bool english)
    {
        L.IsEnglish = english;
        _catalog = null; // названия в каталоге на прежнем языке
        Textures.Relanguage();
        Roads.Relanguage();
        Ground.Relanguage();
        Sky.Relanguage();
        Changed(null);
        OpenTab();
        return RefreshAsync();
    }

    public bool HasPrompt => _prompt != null;
    public string Status { get => _status; private set { _status = value; Changed(); } }
    public bool IsEmpty => Mods.Count == 0;
    public bool IsGameOn { get => _isGameOn; private set { if (_isGameOn == value) return; _isGameOn = value; Changed(); Changed(nameof(CanChange)); Changed(nameof(CanLaunch)); } }
    public bool IsBusy { get => _isBusy; private set { _isBusy = value; Changed(); Changed(nameof(CanChange)); Changed(nameof(CanLaunch)); } }
    /// <summary>Что делается сейчас. null - полосу не показывать.</summary>
    public string? ProgressText { get => _progressText; private set { _progressText = value; Changed(); } }
    /// <summary>От 0 до 1.</summary>
    public double Progress { get => _progress; private set { _progress = value; Changed(); } }
    public bool CanChange => !IsGameOn && !IsBusy;
    public bool CanUseList => !HasPrompt;
    public bool CanLaunch => _game != null && CanChange;

    public bool HasUnsaved => Textures.HasUnsaved || Roads.HasUnsaved;

    /// <summary>Каталог читается один раз на все вкладки. После неудачи следующее открытие попробует снова.</summary>
    internal Task<TextureCatalog> CatalogAsync()
    {
        if (_catalog is null or { IsFaulted: true })
        {
            var root = _game!.Root;
            _catalog = Task.Run(() => TextureCatalog.Load(root));
        }
        return _catalog;
    }

    void OpenTab()
    {
        if (_tab == 1) _ = Textures.OpenAsync();
        if (_tab == 2) _ = Roads.OpenAsync();
        if (_tab == 3) _ = Ground.OpenAsync();
        if (_tab == 4) _ = Sky.OpenAsync();
    }

    public async Task StartAsync()
    {
        CheckGame();
        await Guard(async () =>
        {
            if (!IsGameOn && await Task.Run(_library.RecoverInterrupted))
                await ShowAsync(new(L.T("Прошлая операция не закончилась"), L.T("Программа была закрыта посередине. Все файлы возвращены как были.")));
        });
        await RefreshAsync();
    }

    public void CheckGame() => IsGameOn = _isGameRunning();

    public async Task RefreshAsync() => await Guard(async () =>
    {
        var (mods, stored, loose) = await Task.Run(() => (_library.List(), _library.ListStored(), _library.FindLooseFiles().Count));
        Mods.Clear();
        foreach (var m in mods) Mods.Add(Row(m));
        foreach (var s in stored.Where(s => !mods.Any(m => m.Name.Equals(s.ModName, StringComparison.OrdinalIgnoreCase))))
            Mods.Add(new(Path.GetFileNameWithoutExtension(s.File), L.F($"Не установлен, копия сохранена. {Count(s.Manifest.Files.Count)}"), null, false, false, false, s.File, Packed(s)));
        Changed(nameof(IsEmpty));
        Status = L.F($"Включено модов: {mods.Count(m => m.State == ModState.Enabled)} из {mods.Count}.")
            + (loose > 0 ? L.F($" Вне модов: {Count(loose)}, менеджер их не трогает.") : "");
    });

    static List<ModPicture> Packed(StoredPack s)
    {
        var pack = new Lazy<ScsPack>(() => ScsPack.Open(s.File));
        return [.. s.Manifest.Files.Where(ModPicture.IsPicture).Select(f => new ModPicture(Path.GetFileName(f), () => pack.Value.Read(pack.Value.Files.First(p => p.Path.Equals(f, StringComparison.OrdinalIgnoreCase)))))];
    }

    ModRow Row(ModInfo m)
    {
        if (m.State == ModState.Broken) return new(m.Name, L.T("Список мода не читается"), m.Problem, false, false, false, null);
        var warnings = new List<string>();
        if (m.CodeFiles.Any()) warnings.Add(L.T("Внутри есть скрипты"));
        if (m.Missing.Count > 0) warnings.Add(L.F($"На диске не хватает: {Count(m.Missing.Count)}"));
        var details = (m.State == ModState.Enabled ? L.T("Включён. ") : L.T("Выключен. ")) + Count(m.Files.Count) + (m.Description is { } d ? ". " + (d == ModLibrary.OwnMark ? L.T(d) : d) : "");
        return new(m.Name, details, warnings.Count > 0 ? string.Join(". ", warnings) : null, m.State == ModState.Enabled, true, true, null,
            [.. m.Files.Except(m.Missing, StringComparer.OrdinalIgnoreCase).Where(ModPicture.IsPicture).Select(f => new ModPicture(Path.GetFileName(f), () => File.ReadAllBytes(_library.PathOf(m, f))))]);
    }

    /// <summary>Показывает содержимое каждого пакета и ставит его после согласия.</summary>
    public async Task InstallAsync(IEnumerable<string> files)
    {
        foreach (var file in files)
            await Guard(async () =>
            {
                var (pack, conflicts) = await Task.Run(() => { var p = ScsPack.Open(file); return (p, _library.FindConflicts(p)); });
                if (Mods.Any(m => !m.CanInstall && m.Name.Equals(pack.ModName, StringComparison.OrdinalIgnoreCase)))
                {
                    await ShowAsync(new(L.F($"«{pack.ModName}» уже установлен"), L.T("Чтобы поставить другую версию, сначала удалите эту.")));
                    return;
                }
                if (conflicts.Count > 0)
                {
                    await ShowAsync(Conflict(L.F($"«{pack.ModName}» установить нельзя"), conflicts));
                    return;
                }
                var code = pack.Files.Where(f => ModPath.IsCode(f.Path)).ToList();
                bool yes = await ShowAsync(new(L.F($"Установить «{pack.ModName}»?"),
                    (pack.Manifest.Description is { } d ? d + "\n" : "") + $"{Count(pack.Files.Count)}, {Size(pack.Files.Sum(f => (long)f.Size))}.",
                    code.Count > 0
                        ? L.F($"В моде есть программный код ({Count(code.Count)}). Игра запустит его на вашем компьютере. Ставьте, только если доверяете автору.")
                        : null,
                    [.. code.Select(f => L.T("КОД  ") + f.Path), .. pack.Files.Except(code).Select(f => f.Path)], L.T("Установить"), L.T("Отмена")));
                if (yes) await Work(() => _library.Install(file));
            });
        await RefreshAsync();
    }

    async Task ToggleAsync(ModRow row)
    {
        await Guard(async () =>
        {
            if (!row.IsOn) await Work(() => _library.Enable(row.Name));
            else if (await ShowAsync(new(L.F($"Выключить «{row.Name}»?"), CityNote, Yes: L.T("Выключить"), No: L.T("Отмена"))))
                await Work(() => _library.Disable(row.Name));
        });
        await RefreshAsync(); // переключатель уже сдвинулся, при отказе его надо вернуть
    }

    async Task RemoveAsync(ModRow row)
    {
        await Guard(async () =>
        {
            var forever = new PromptOption(L.T("Стереть и копию, вернуть мод будет нельзя"));
            if (await ShowAsync(new(L.F($"Удалить «{row.Name}»?"), CityNote + L.T("\n\nЕсли не ставить галочку, копия пакета останется и мод можно будет поставить снова."), Yes: L.T("Удалить"), No: L.T("Отмена"), Option: forever)))
                await Work(() =>
                {
                    _library.Remove(row.Name);
                    if (forever.IsOn) _library.DeleteStored([.. _library.ListStored().Where(s => s.ModName.Equals(row.Name, StringComparison.OrdinalIgnoreCase)).Select(s => s.File)]);
                });
        });
        await RefreshAsync();
    }

    async Task EraseAsync(ModRow row)
    {
        await Guard(async () =>
        {
            if (await ShowAsync(new(L.F($"Стереть «{row.Name}» навсегда?"), L.F($"Файл {Path.GetFileName(row.StoredFile)}, {Size(new FileInfo(row.StoredFile!).Length)}. Вернуть его будет нельзя."), Yes: L.T("Стереть"), No: L.T("Отмена"))))
                await Work(() => _library.DeleteStored([row.StoredFile!]));
        });
        await RefreshAsync();
    }

    async Task EraseCopiesAsync()
    {
        await Guard(async () =>
        {
            var spare = await Task.Run(() => _library.FindSpareCopies().Select(s => (s.File, Size: new FileInfo(s.File).Length)).ToList());
            if (spare.Count == 0)
            {
                await ShowAsync(new(L.T("Лишних копий нет"), L.T("Установленные моды не занимают лишнего места.")));
                return;
            }
            if (await ShowAsync(new(L.T("Стереть лишние копии навсегда?"), L.F($"Освободится {Size(spare.Sum(s => s.Size))}. Это копии неустановленных модов и прежние версии установленных. Включённые и выключенные моды останутся."),
                L.T("Вернуть стёртое будет нельзя."), [.. spare.Select(s => $"{Path.GetFileName(s.File)}, {Size(s.Size)}")], L.T("Стереть"), L.T("Отмена"))))
                await Work(() => _library.DeleteStored([.. spare.Select(s => s.File)]));
        });
        await RefreshAsync();
    }

    async Task RestoreAsync()
    {
        await Guard(async () =>
        {
            var names = Mods.Where(m => m.CanRemove).Select(m => m.Name).ToList();
            if (names.Count == 0)
            {
                await ShowAsync(new(L.T("Возвращать нечего"), L.T("Ни одного мода не установлено.")));
                return;
            }
            if (await ShowAsync(new(L.T("Удалить все моды?"), CityNote + L.T("\n\nКопии пакетов останутся. Файлы вне модов не изменятся."), null, names, L.T("Удалить все"), L.T("Отмена"))))
                await Work(() => { foreach (var n in names) _library.Remove(n); });
        });
        await RefreshAsync();
    }

    Task LaunchAsync() => Guard(() =>
    {
        _launch(_game!);
        Status = L.T("Игра запускается");
        return Task.CompletedTask;
    });

    internal async Task Work(Action action)
    {
        IsBusy = true;
        try { await Task.Run(action); }
        finally { IsBusy = false; }
    }

    /// <summary>Долгая работа с полосой. Работа сообщает, какая доля сделана.</summary>
    internal async Task Work(string text, Action<Action<double>> action)
    {
        Progress = 0;
        ProgressText = text;
        IProgress<double> report = new Progress<double>(v => Progress = v);
        try { await Work(() => action(report.Report)); }
        finally { ProgressText = null; }
    }

    internal async Task Guard(Func<Task> action)
    {
        try { await action(); }
        catch (ModConflictException e) { await ShowAsync(Conflict(L.T("Файлы уже заняты"), e.Conflicts)); }
        catch (ModException e) { await ShowAsync(new(L.T("Не получилось"), e.Message)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception)
        {
            await ShowAsync(new(L.T("Не получилось"), L.T("Windows не дала выполнить действие. Начатые изменения отменены.\n\n") + e.Message));
        }
    }

    static Prompt Conflict(string title, IReadOnlyList<ModConflict> conflicts) => new(title,
        L.T("Эти файлы уже есть, и содержимое у них другое. Выключите или удалите мешающий мод и повторите. Ничего не изменено."),
        null, [.. conflicts.Select(c => $"{(c.Owner is null ? L.T("не из модов") : $"«{c.Owner}»")}:  {c.Path}")]);

    internal async Task<bool> ShowAsync(Prompt prompt)
    {
        while (_prompt is { } open) await open.Answer.Task; // второй вопрос ждёт ответа на первый
        Prompt = prompt;
        return await prompt.Answer.Task;
    }

    Task Reply(bool yes)
    {
        if (_prompt is not { } p) return Task.CompletedTask;
        Prompt = null;
        p.Answer.TrySetResult(yes && p.Yes != null);
        return Task.CompletedTask;
    }

    static string Count(int n) => $"{n} " + ((n % 100) is >= 11 and <= 14 ? L.T("файлов") : (n % 10) switch { 1 => L.T("файл"), 2 or 3 or 4 => L.T("файла"), _ => L.T("файлов") });
    static string Size(long bytes) => bytes >= 1 << 20 ? L.F($"{bytes / 1048576.0:0.#} МБ") : L.F($"{Math.Max(1, bytes / 1024)} КБ");

    void Changed([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
