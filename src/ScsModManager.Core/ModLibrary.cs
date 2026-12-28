namespace ScsModManager.Core;

public enum ModState { Enabled, Disabled, Broken }

/// <param name="Problem">Почему мод сломан, если он сломан.</param>
/// <param name="Missing">Файлы из списка, которых нет на диске.</param>
public sealed record ModInfo(string Name, ModState State, IReadOnlyList<string> Files, IReadOnlyList<string> Missing,
    string? Description, string? Problem)
{
    public IEnumerable<string> CodeFiles => Files.Where(ModPath.IsCode);
}

/// <param name="Owner">Мод, которому принадлежит файл, или null, если файл не из мода.</param>
public sealed record ModConflict(string Path, string? Owner);

/// <summary>Пакет в хранилище менеджера.</summary>
public sealed record StoredPack(string File, string ModName, ModManifest Manifest);

public sealed class ModConflictException(string mod, IReadOnlyList<ModConflict> conflicts)
    : ModException(L.F($"Мод «{mod}» спорит за файлы ({conflicts.Count}): ")
        + string.Join(", ", conflicts.Select(c => c.Owner is null ? L.T("файлы не из модов") : $"«{c.Owner}»").Distinct()))
{
    public IReadOnlyList<ModConflict> Conflicts { get; } = conflicts;
}

/// <summary>
/// Моды в ProgramData\SimCity Societies. Раскладка та же, что у диспетчера самой игры, поэтому оба понимают друг друга:
/// включён - файлы на местах, Import\X.xml полный; выключен - файлы в Import\Disabled\..., список там же, Import\X.xml пустой.
/// </summary>
/// <param name="modsRoot">ProgramData\SimCity Societies.</param>
/// <param name="storeRoot">Папка менеджера: копии пакетов и журнал операций.</param>
/// <param name="isGameRunning">При запущенной игре менять файлы нельзя.</param>
public sealed class ModLibrary(string modsRoot, string storeRoot, Func<bool>? isGameRunning = null)
{
    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;

    readonly Func<bool> _isGameRunning = isGameRunning ?? GameInstall.IsRunning;
    string Import => Path.Combine(modsRoot, "Import");
    string Disabled => Path.Combine(Import, "Disabled");
    string Packs => Path.Combine(storeRoot, "packs");
    string Work => Path.Combine(storeRoot, "operation");

    string Live(string path) => Path.Combine(modsRoot, path);
    string Off(string path) => Path.Combine(Disabled, path);
    string ListOf(string mod) => Path.Combine(Import, mod + ".xml");
    string OffListOf(string mod) => Path.Combine(Disabled, mod + ".xml");
    public string PackOf(string mod) => Path.Combine(Packs, mod + ".SCSPack");

    public IReadOnlyList<ModInfo> List()
    {
        if (!Directory.Exists(Import)) return [];
        return [.. Directory.EnumerateFiles(Import, "*.xml").Order(Paths).Select(Describe)];
    }

    ModInfo Describe(string list)
    {
        var name = Path.GetFileNameWithoutExtension(list);
        try
        {
            bool off = new FileInfo(list).Length == 0;
            if (off && !File.Exists(OffListOf(name))) return Broken(L.T("Список пуст, а выключенной копии нет"));
            var manifest = ModManifest.Parse(File.ReadAllBytes(off ? OffListOf(name) : list));
            var missing = manifest.Files.Where(f => !File.Exists(off ? Off(f) : Live(f))).ToList();
            return new(name, off ? ModState.Disabled : ModState.Enabled, manifest.Files, missing, manifest.Description, null);
        }
        catch (ModException e)
        {
            return Broken(e.Message);
        }

        ModInfo Broken(string why) => new(name, ModState.Broken, [], [], null, why);
    }

    /// <summary>Пакеты в хранилище. Нечитаемые пропускаются.</summary>
    public IReadOnlyList<StoredPack> ListStored()
    {
        if (!Directory.Exists(Packs)) return [];
        var found = new List<StoredPack>();
        foreach (var file in Directory.EnumerateFiles(Packs, "*.SCSPack").Order(Paths))
        {
            try
            {
                var pack = ScsPack.Open(file);
                found.Add(new(file, pack.ModName, pack.Manifest));
            }
            catch (Exception e) when (e is ModException or IOException) { }
        }
        return found;
    }

    /// <summary>Отменяет операцию, которую прервал сбой. Вызывать при запуске программы.</summary>
    public bool RecoverInterrupted()
    {
        if (!Directory.Exists(Work)) return false;
        bool undone = false;
        Locked(() => undone = FileTransaction.Recover(Work));
        return undone;
    }

    /// <summary>Файлы вне Import, которых нет в списке ни одного включённого мода.</summary>
    public IReadOnlyList<string> FindLooseFiles()
    {
        var owned = Owners(List(), ModState.Enabled, null);
        if (!Directory.Exists(modsRoot)) return [];
        return [.. Directory.EnumerateDirectories(modsRoot).Where(d => !Same(Path.GetFileName(d), "Import"))
            .SelectMany(d => Directory.EnumerateFiles(d, "*", SearchOption.AllDirectories))
            .Select(f => Path.GetRelativePath(modsRoot, f))
            .Where(f => !owned.ContainsKey(f))];
    }

    /// <summary>Что помешает поставить пакет. Одинаковый файл, который уже принадлежит другому моду, не мешает.</summary>
    public IReadOnlyList<ModConflict> FindConflicts(ScsPack pack)
    {
        var owners = Owners(List(), ModState.Enabled, pack.ModName);
        return [.. pack.Files.Where(f => IsTaken(f.Path, owners, () => pack.Read(f)))
            .Select(f => new ModConflict(f.Path, owners.GetValueOrDefault(f.Path)))];
    }

    public ModInfo Install(string packFile) => Change(tx =>
    {
        var pack = ScsPack.Open(packFile);
        var name = pack.ModName;
        if (File.Exists(ListOf(name)) || File.Exists(OffListOf(name))) throw new ModException(L.F($"Мод «{name}» уже установлен"));
        var conflicts = FindConflicts(pack);
        if (conflicts.Count > 0) throw new ModConflictException(name, conflicts);

        bool kept = Same(Path.GetDirectoryName(Path.GetFullPath(packFile)), Path.GetFullPath(Packs))
            || ListStored().Any(s => SameContent(s.File, packFile));
        if (!kept) tx.Copy(packFile, File.Exists(PackOf(name)) ? FreeName(name) : PackOf(name));
        // Файл, который уже есть, здесь может быть только общим с другим модом и точно таким же
        foreach (var f in pack.Files)
            if (!File.Exists(Live(f.Path))) tx.Create(Live(f.Path), pack.Read(f));
        tx.Create(ListOf(name), pack.ManifestBytes);
        return name;
    });

    public ModInfo Disable(string mod) => Change(tx =>
    {
        var all = List();
        var info = Require(all, mod, ModState.Enabled);
        var others = Owners(all, ModState.Enabled, info.Name);
        var offOthers = Owners(all, ModState.Disabled, info.Name);
        Transfer(tx, info, Live, Off, others, offOthers);
        tx.Move(ListOf(info.Name), OffListOf(info.Name));
        tx.Create(ListOf(info.Name), []);
        return info.Name;
    });

    public ModInfo Enable(string mod) => Change(tx =>
    {
        var all = List();
        var info = Require(all, mod, ModState.Disabled);
        var others = Owners(all, ModState.Disabled, info.Name);
        var liveOthers = Owners(all, ModState.Enabled, info.Name);
        Transfer(tx, info, Off, Live, others, liveOthers);
        tx.Delete(ListOf(info.Name));
        tx.Move(OffListOf(info.Name), ListOf(info.Name));
        return info.Name;
    });

    /// <summary>Удаляет мод. Копия пакета остаётся в хранилище, при нужде собирается из установленных файлов.</summary>
    /// <returns>Пакет, из которого мод можно поставить снова.</returns>
    public string Remove(string mod)
    {
        string? kept = null;
        Run(tx =>
        {
            var all = List();
            var info = all.FirstOrDefault(m => Same(m.Name, mod)) ?? throw new ModException(L.F($"Мода «{mod}» нет"));
            if (info.State == ModState.Broken) throw new ModException(L.F($"Список мода «{mod}» не читается: {info.Problem}"));
            Func<string, string> at = info.State == ModState.Enabled ? Live : Off;
            kept = Keep(tx, info, at);
            var others = Owners(all, info.State, info.Name);
            var present = info.Files.Except(info.Missing, Paths).ToList();
            foreach (var f in present)
                if (!others.ContainsKey(f)) tx.Delete(at(f));
            tx.Delete(ListOf(info.Name));
            if (info.State == ModState.Disabled) tx.Delete(OffListOf(info.Name));
            foreach (var f in present) tx.PruneEmpty(Path.GetDirectoryName(at(f))!, modsRoot);
        });
        return kept!;
    }

    /// <summary>Пометка модов, которые собрал сам менеджер. Только их можно менять по одному файлу.</summary>
    public const string OwnMark = "Собрано в SCS Mod Manager";

    /// <summary>
    /// Создаёт или меняет собственный мод: новое содержимое файла или null, чтобы убрать файл из мода.
    /// После сохранения мод включён, пакет в хранилище соответствует новому содержимому. Опустевший мод удаляется.
    /// </summary>
    /// <returns>Пакет мода или null, если в моде ничего не осталось.</returns>
    public string? SaveOwn(string mod, IReadOnlyDictionary<string, byte[]?> changes, Action<double>? progress = null)
    {
        if (!ModPath.IsSafeName(mod)) throw new ModException(L.F($"Недопустимое имя мода: «{mod}»"));
        string? saved = null;
        Run(tx =>
        {
            var all = List();
            var old = all.FirstOrDefault(m => Same(m.Name, mod));
            if (old is { State: ModState.Broken }) throw new ModException(L.F($"Список мода «{mod}» не читается: {old.Problem}"));
            if (old != null && old.Description != OwnMark
                || old == null && ListStored().Any(s => Same(s.ModName, mod) && s.Manifest.Description != OwnMark))
                throw new ModException(L.F($"Имя «{mod}» занято чужим модом, выберите другое"));
            mod = old?.Name ?? mod;

            var files = new SortedDictionary<string, byte[]>(Paths);
            if (old != null)
            {
                Func<string, string> at = old.State == ModState.Enabled ? Live : Off;
                var present = old.Files.Except(old.Missing, Paths).ToList();
                foreach (var f in present) files[f] = File.ReadAllBytes(at(f));
                // Пакет прежней версии заменит новый, иначе копии копились бы с каждым сохранением
                foreach (var s in ListStored().Where(s => Same(s.ModName, mod) && Holds(s.File, files))) tx.Delete(s.File);
                var others = Owners(all, old.State, mod);
                foreach (var f in present.Where(f => !others.ContainsKey(f))) tx.Delete(at(f));
                tx.Delete(ListOf(mod));
                if (old.State == ModState.Disabled) tx.Delete(OffListOf(mod));
            }
            foreach (var (path, data) in changes)
                if (data == null) files.Remove(ModPath.Normalize(path));
                else files[ModPath.Normalize(path)] = data;

            if (files.Count > 0)
            {
                var owners = Owners(all, ModState.Enabled, mod);
                var conflicts = files.Where(f => IsTaken(f.Key, owners, () => f.Value))
                    .Select(f => new ModConflict(f.Key, owners.GetValueOrDefault(f.Key))).ToList();
                if (conflicts.Count > 0) throw new ModConflictException(mod, conflicts);

                var manifest = new ModManifest([.. files.Keys], OwnMark).ToBytes();
                var temp = Path.Combine(Work, "new.SCSPack");
                int packed = 0;
                ScsPack.Write(temp, mod, manifest, f => { progress?.Invoke((double)packed++ / files.Count); return files[f]; });
                saved = File.Exists(PackOf(mod)) ? FreeName(mod) : PackOf(mod);
                tx.Move(temp, saved);
                foreach (var (path, data) in files)
                    if (!File.Exists(Live(path))) tx.Create(Live(path), data);
                tx.Create(ListOf(mod), manifest);
            }
            if (old != null)
                foreach (var f in old.Files)
                    tx.PruneEmpty(Path.GetDirectoryName(old.State == ModState.Enabled ? Live(f) : Off(f))!, modsRoot);
        });
        return saved;
    }

    /// <summary>Копии, без которых можно обойтись: пакеты неустановленных модов и прежние версии установленных.</summary>
    public IReadOnlyList<StoredPack> FindSpareCopies()
    {
        var installed = List().Select(m => m.Name).ToHashSet(Paths);
        return [.. ListStored().GroupBy(s => s.ModName, Paths)
            .SelectMany(g => installed.Contains(g.Key) ? g.OrderByDescending(s => File.GetLastWriteTimeUtc(s.File)).Skip(1) : g)];
    }

    /// <summary>Стирает пакеты из хранилища насовсем. Файлы вне хранилища не принимает.</summary>
    public void DeleteStored(IReadOnlyList<string> files) => Run(tx =>
    {
        foreach (var f in files)
        {
            if (!Same(Path.GetDirectoryName(Path.GetFullPath(f)), Path.GetFullPath(Packs)) || !f.EndsWith(".SCSPack", StringComparison.OrdinalIgnoreCase))
                throw new ModException(L.F($"Это не копия из хранилища: {f}"));
            if (File.Exists(f)) tx.Delete(f);
        }
    });

    /// <summary>Делает из файлов, лежащих вне модов, обычный мод. Сами файлы остаются на месте.</summary>
    public string Adopt(string mod, IReadOnlyList<string> paths)
    {
        string target = "";
        Run(tx =>
        {
            if (File.Exists(ListOf(mod)) || File.Exists(OffListOf(mod))) throw new ModException(L.F($"Мод «{mod}» уже установлен"));
            var owners = Owners(List(), ModState.Enabled, null);
            foreach (var p in paths)
                if (owners.TryGetValue(p, out var owner)) throw new ModException(L.F($"Файл уже принадлежит моду «{owner}»: {p}"));
            var manifest = new ModManifest([.. paths.Select(ModPath.Normalize)], OwnMark).ToBytes();
            var temp = Path.Combine(Work, "new.SCSPack");
            ScsPack.Write(temp, mod, manifest, f => File.ReadAllBytes(Live(f)));
            target = File.Exists(PackOf(mod)) ? FreeName(mod) : PackOf(mod);
            tx.Move(temp, target);
            tx.Create(ListOf(mod), manifest);
        });
        return target;
    }

    /// <summary>Меняет файлы в папке игры: все или ни одного. Копия оригинала сначала попадает в хранилище.</summary>
    public void ChangeGame(IReadOnlyList<GameFileChange> changes) => Run(tx =>
    {
        foreach (var c in changes)
        {
            if (!File.ReadAllBytes(c.File).AsSpan().SequenceEqual(c.Now)) throw new ModException(L.F($"Файл изменился, повторите: {Path.GetFileName(c.File)}"));
            var copy = Path.Combine(storeRoot, "originals", Path.GetFileName(c.File));
            if (!File.Exists(copy)) tx.Create(copy, c.Original);
            else if (!File.ReadAllBytes(copy).AsSpan().SequenceEqual(c.Original)) throw new ModException(L.F($"Копия оригинала в хранилище не сходится: {copy}"));
        }
        foreach (var c in changes)
        {
            tx.Delete(c.File);
            tx.Create(c.File, c.Wanted);
        }
    });

    static bool Holds(string packFile, IReadOnlyDictionary<string, byte[]> files)
    {
        try
        {
            var pack = ScsPack.Open(packFile);
            return pack.Files.Count == files.Count
                && pack.Files.All(f => files.TryGetValue(f.Path, out var data) && pack.Read(f).AsSpan().SequenceEqual(data));
        }
        catch (ModException) { return false; }
    }

    /// <summary>Где сейчас лежит файл установленного мода.</summary>
    public string PathOf(ModInfo mod, string file) => mod.State == ModState.Enabled ? Live(file) : Off(file);

    /// <summary>Включённый мод, которому принадлежит файл.</summary>
    public string? OwnerOf(string path) => List().FirstOrDefault(m => m.State == ModState.Enabled && m.Files.Contains(path, Paths))?.Name;

    /// <summary>Где лежит действующий файл мода, если он есть.</summary>
    public string? FindLive(string path) => File.Exists(Live(path)) ? Live(path) : null;

    void Transfer(FileTransaction tx, ModInfo info, Func<string, string> from, Func<string, string> to,
        Dictionary<string, string> sharedAtSource, Dictionary<string, string> sharedAtTarget)
    {
        var present = info.Files.Except(info.Missing, Paths).ToList();
        var conflicts = present
            .Where(f => File.Exists(to(f)) && !(sharedAtTarget.ContainsKey(f) && SameContent(from(f), to(f))))
            .Select(f => new ModConflict(f, sharedAtTarget.GetValueOrDefault(f))).ToList();
        if (conflicts.Count > 0) throw new ModConflictException(info.Name, conflicts);
        foreach (var f in present)
        {
            bool needed = sharedAtSource.ContainsKey(f), there = File.Exists(to(f));
            if (needed && !there) tx.Copy(from(f), to(f));
            else if (!needed && there) tx.Delete(from(f));
            else if (!needed) tx.Move(from(f), to(f));
        }
    }

    /// <summary>Гарантирует, что установленное сейчас содержимое мода есть в хранилище в виде пакета.</summary>
    string Keep(FileTransaction tx, ModInfo info, Func<string, string> at)
    {
        var present = info.Files.Except(info.Missing, Paths).ToList();
        var same = ListStored().FirstOrDefault(s => Same(s.ModName, info.Name) && Matches(s.File));
        if (same != null) return same.File;

        var target = File.Exists(PackOf(info.Name)) ? FreeName(info.Name) : PackOf(info.Name);
        var bytes = (info.State == ModState.Enabled ? ListOf(info.Name) : OffListOf(info.Name)) is var list && info.Missing.Count == 0
            ? File.ReadAllBytes(list)
            : new ModManifest(present, info.Description).ToBytes();
        var temp = Path.Combine(Work, "new.SCSPack"); // папка операции, при отмене исчезнет сама
        ScsPack.Write(temp, info.Name, bytes, f => File.ReadAllBytes(at(f)));
        tx.Move(temp, target);
        return target;

        bool Matches(string file)
        {
            try
            {
                var pack = ScsPack.Open(file);
                return pack.Files.Select(f => f.Path).ToHashSet(Paths).SetEquals(present)
                    && pack.Files.All(f => pack.Read(f).AsSpan().SequenceEqual(File.ReadAllBytes(at(f.Path))));
            }
            catch (ModException) { return false; }
        }
    }

    string FreeName(string mod)
    {
        for (int i = 2; ; i++)
        {
            var path = PackOf($"{mod} ({i})");
            if (!File.Exists(path)) return path;
        }
    }

    bool IsTaken(string path, Dictionary<string, string> owners, Func<byte[]> content) =>
        File.Exists(Live(path)) && !(owners.ContainsKey(path) && content().AsSpan().SequenceEqual(File.ReadAllBytes(Live(path))));

    static Dictionary<string, string> Owners(IEnumerable<ModInfo> mods, ModState state, string? except)
    {
        var owners = new Dictionary<string, string>(Paths);
        foreach (var m in mods.Where(m => m.State == state && !Same(m.Name, except)))
            foreach (var f in m.Files.Except(m.Missing, Paths)) owners.TryAdd(f, m.Name);
        return owners;
    }

    static ModInfo Require(IEnumerable<ModInfo> all, string mod, ModState state)
    {
        var info = all.FirstOrDefault(m => Same(m.Name, mod)) ?? throw new ModException(L.F($"Мода «{mod}» нет"));
        if (info.State == state) return info;
        throw new ModException(info.State switch
        {
            ModState.Broken => L.F($"Список мода «{mod}» не читается: {info.Problem}"),
            ModState.Enabled => L.F($"Мод «{mod}» уже включён"),
            _ => L.F($"Мод «{mod}» уже выключен"),
        });
    }

    ModInfo Change(Func<FileTransaction, string> action)
    {
        string name = "";
        Run(tx => name = action(tx));
        return List().First(m => Same(m.Name, name));
    }

    void Run(Action<FileTransaction> action)
    {
        Locked(() =>
        {
            using var tx = new FileTransaction(Work);
            action(tx);
            tx.Commit();
        });
    }

    void Locked(Action action)
    {
        if (_isGameRunning()) throw new ModException(L.T("Игра запущена. Закройте её и повторите"));
        Directory.CreateDirectory(storeRoot);
        FileStream gate;
        try { gate = new FileStream(Path.Combine(storeRoot, "lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) { throw new ModException(L.T("Менеджер уже меняет моды в другом окне"), e); }
        using (gate) action();
    }

    static bool Same(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    static bool SameContent(string a, string b) =>
        new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
}
