using ScsModManager.Core;

// Служебная программа для проверки ядра. Моды меняет только remove, repack пишет новый пакет, остальное читает.
Console.OutputEncoding = System.Text.Encoding.UTF8;
try
{
    switch (args)
    {
        case ["find"]:
            foreach (var g in GameInstall.Find()) Console.WriteLine($"{g.Root}  дополнение: {(g.HasDestinations ? "есть" : "нет")}");
            Console.WriteLine($"Моды: {GameInstall.ModsRoot}  игра запущена: {(GameInstall.IsRunning() ? "да" : "нет")}");
            break;
        case ["list"]:
            var library = new ModLibrary(GameInstall.ModsRoot, Path.GetTempPath());
            foreach (var m in library.List()) Console.WriteLine($"{m.State} {m.Name}: файлов {m.Files.Count}, нет на диске {m.Missing.Count} {m.Problem}");
            Console.WriteLine($"Файлов не из модов: {library.FindLooseFiles().Count}");
            break;
        case ["show", var file]:
            var pack = ScsPack.Open(file);
            Console.WriteLine($"{pack.ModName}: файлов {pack.Files.Count}, хвост сходится: {pack.TailMatches}");
            foreach (var f in pack.Files)
            {
                pack.Read(f);
                Console.WriteLine($"  {f.Size,10} {f.Path}{(ModPath.IsCode(f.Path) ? "  КОД" : "")}");
            }
            break;
        case ["repack", var from, var to]:
            var source = ScsPack.Open(from);
            var byPath = source.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
            ScsPack.Write(to, source.ModName, source.ManifestBytes, p => source.Read(byPath[p]));
            Console.WriteLine($"Собран {to}");
            break;
        case ["check", var file]:
            var expected = ScsPack.Open(file);
            int same = expected.Files.Count(f => Path.Combine(GameInstall.ModsRoot, f.Path) is var p && File.Exists(p)
                && File.ReadAllBytes(p).AsSpan().SequenceEqual(expected.Read(f)));
            Console.WriteLine($"{expected.ModName}: на диске совпало {same} из {expected.Files.Count}");
            break;
        case ["textures", .. var words]:
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var catalog = TextureCatalog.Load(GameInstall.Find()[0].Root);
            var all = catalog.Buildings.SelectMany(b => b.Textures).DistinctBy(t => t.Path.ToLowerInvariant()).ToList();
            Console.WriteLine($"Зданий {catalog.Buildings.Count}, без значка {catalog.Buildings.Count(b => b.Portrait == null)}, без перевода {catalog.Buildings.Count(b => b.Name == b.Id)}; "
                + $"картинок {all.Count}, без Low_ {all.Count(t => t.LowPath == null)}, общих {all.Count(t => catalog.UsersOf(t).Count > 1)}; {clock.ElapsedMilliseconds} мс");
            foreach (var g in all.GroupBy(t => t.Kind)) Console.WriteLine($"  {g.Key} {g.Count()}");
            foreach (var p in catalog.Problems) Console.WriteLine("  ! " + p);
            foreach (var b in catalog.Buildings.Where(b => words.Any(w => b.Id.Contains(w, StringComparison.OrdinalIgnoreCase))))
            {
                Console.WriteLine($"{b.Name} [{b.Id}]");
                foreach (var t in b.Textures) Console.WriteLine($"    {t.Kind} {t.Path}  {(t.LowPath == null ? "без Low_" : "")} зданий: {catalog.UsersOf(t).Count}");
            }
            break;
        case ["remove", var mod, var store]:
            Console.WriteLine("Удалён. Пакет: " + new ModLibrary(GameInstall.ModsRoot, store).Remove(mod));
            break;
        default:
            Console.WriteLine("find | list | textures [здание...] | show <пакет> | check <пакет> | repack <пакет> <новый пакет> | remove <мод> <хранилище>");
            return 2;
    }
    return 0;
}
catch (ModException e)
{
    Console.Error.WriteLine(e.Message);
    return 1;
}
