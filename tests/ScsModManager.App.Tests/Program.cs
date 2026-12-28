using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using ScsModManager.App;
using ScsModManager.Core;

// Проводит окно через все сценарии на временной папке и снимает его. Игру и настоящие моды не трогает.
// Запуск: ScsModManager.App.Tests <папка для снимков> [Light|Dark]
static class Program
{
    static int _failed;

    [STAThread]
    static int Main(string[] args)
    {
        Console.OutputEncoding = Encoding.UTF8;
        var shots = Directory.CreateDirectory(args[0]).FullName;
        var theme = args.Length > 1 && args[1] == "Dark" ? ThemeMode.Dark : ThemeMode.Light;
        var app = new App { StartsManager = false };
        app.InitializeComponent();
        app.ThemeMode = theme;
        app.ShutdownMode = ShutdownMode.OnExplicitShutdown;
        SynchronizationContext.SetSynchronizationContext(new DispatcherSynchronizationContext());
        var run = args.Length > 2 ? RealGame(shots, args[2], args.ElementAtOrDefault(3), args.ElementAtOrDefault(4)) : Run(shots, theme.Value.ToLowerInvariant());
        run.ContinueWith(_ => app.Dispatcher.InvokeShutdown());
        Dispatcher.Run();
        if (run.Exception != null) { Console.WriteLine(run.Exception); return 1; }
        Console.WriteLine($"Упало: {_failed}");
        return _failed == 0 ? 0 : 1;
    }

    /// <summary>Третий параметр - слово для поиска здания: вкладка текстур на файлах настоящей игры, только чтение.</summary>
    /// <param name="grass">Картинка травы. Вместе с expected (её земля от reference\GroundBuilder.cs, рисунок 8, цвет 0.5) проверяет сборку земли.</param>
    static async Task RealGame(string shots, string word, string? grass, string? expected)
    {
        var dir = Path.Combine(Path.GetTempPath(), "scsmm-tests", Guid.NewGuid().ToString("N"));
        var game = GameInstall.Find()[0];
        var model = new MainViewModel(new ModLibrary(Path.Combine(dir, "mods"), dir, () => false), game, () => false, _ => { });
        var window = new MainWindow(model, new Settings(dir)) { Left = -20000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };
        window.Show();
        if (word == "installed") // моды хозяина: только чтение, работаем с копией
        {
            var from = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SimCity Societies");
            foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
            {
                var to = Path.Combine(dir, "mods", Path.GetRelativePath(from, f));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Copy(f, to);
            }
            await model.RefreshAsync();
            await Snap(window, Path.Combine(shots, "installed_list.png"));
            model.SelectedTab = 3;
            while (model.Ground.Before == null) await Settle();
            foreach (var map in Enumerable.Range(0, 7))
            {
                model.Ground.Map = map;
                await Task.Delay(1200);
                await Settle();
                Console.WriteLine($"{model.Ground.MapNames[map]}: " + string.Join(", ", model.Ground.Materials.Select(m => $"{m.Title} {(m.Color.Shown != null ? "из мода" : "-")}")));
            }
            model.Ground.Map = 4;
            await Task.Delay(1200);
            await SnapGround(window, shots, "installed_real");
            model.SelectedTab = 4;
            while (model.Sky.Scene == null) await Settle();
            await Settle();
            await Snap(window, Path.Combine(shots, "installed_sky.png"));
            foreach (var row in model.Mods.Where(m => m.HasPictures))
            {
                var album = new PicturesWindow(row.Name, row.Pictures!) { Left = -20000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
                album.Show();
                await album.Loading;
                Check(album.Shown.All(t => t.Image != null), $"{row.Name}: картинок {album.Shown.Count}");
                await Snap(album, Path.Combine(shots, $"installed_{row.Name}.png"));
                album.Close();
            }
            window.Close();
            Directory.Delete(dir, true);
            return;
        }
        if (word == "sky") // С‚РѕР»СЊРєРѕ РЅРµР±Рѕ, РґР»СЏ Р±С‹СЃС‚СЂС‹С… РїСЂРѕРіРѕРЅРѕРІ
        {
            Directory.CreateDirectory(dir);
            await RealSkyAsync(window, model, dir, shots);
            window.Close();
            Directory.Delete(dir, true);
            return;
        }
        model.SelectedTab = 1;
        while (model.Textures.Items == null) await Settle();
        model.Textures.Search = word;
        model.Textures.Selected = model.Textures.Items.Cast<ItemRow>().First();
        for (int i = 0; i < 6; i++) await Settle();
        await Snap(window, Path.Combine(shots, "real.png"));
        foreach (var (section, name) in new[] { (1, "1937Truck"), (2, "Bench"), (3, "Covered") })
        {
            model.Textures.Search = "";
            model.Textures.Section = section;
            await Settle();
            model.Textures.Selected = model.Textures.Items.Cast<ItemRow>().First(r => r.Name.Contains(name));
            for (int i = 0; i < 6; i++) await Settle();
            Check(model.Textures.Scene != null && model.Textures.Slots.Count > 0, $"раздел {section}: {model.Textures.Items.Cast<ItemRow>().Count()} моделей, {model.Textures.Selected.Name}, картинок {model.Textures.Slots.Count}");
            await Snap(window, Path.Combine(shots, $"real_section{section}.png"));
        }
        model.SelectedTab = 2;
        while (model.Roads.Items == null) await Settle();
        var roads = model.Roads.Items.Cast<ItemRow>().ToList();
        Console.WriteLine("дороги: " + string.Join("; ", roads.Select(r => $"{r.Name} [{r.Id}] {r.Item.Road.Count}/{r.Item.Textures.Count}")));
        foreach (var road in roads)
        {
            model.Roads.Selected = road;
            for (int i = 0; i < 3; i++) await Settle();
            Check(model.Roads.Plan != null && model.Roads.Slots.Count >= 7, $"{road.Name}: картинок {model.Roads.Slots.Count}");
            using var s = File.Create(Path.Combine(shots, $"plan_{road.Id}.png"));
            var png = new PngBitmapEncoder();
            png.Frames.Add(BitmapFrame.Create(model.Roads.Plan!));
            png.Save(s);
            if (road.Id == "SC5A_Asphalt") await Snap(window, Path.Combine(shots, "real_roads.png"));
            // Все дороги игры из одной картинки, ничего не сохраняя
            if (!model.Roads.CanSpread) { Check(road.Id == "SC5A_Country", $"{road.Name}: одна картинка не подходит"); continue; }
            var sample = Path.Combine(dir, "sample.png");
            Directory.CreateDirectory(dir);
            SavePicture(sample, 512, 512, (x, y) => { var v = (byte)(100 + (x * 7919 + y * 104729) % 23); return Color.FromRgb(v, v, (byte)(v + 6)); }, new PngBitmapEncoder());
            await model.Roads.SpreadAsync(sample);
            for (int i = 0; i < 2; i++) await Settle();
            await model.Roads.SpreadCurbAsync(sample);
            for (int i = 0; i < 2; i++) await Settle();
            var edge = model.Roads.Slots.Where(s => s.Texture.Name.Contains("Curb")).ToList();
            Check(edge.Count == 3 && edge.All(s => s.After != null && s.After.PixelWidth * 2 == s.After.PixelHeight), $"{road.Name}: тротуар " + string.Join(", ", edge.Select(s => $"{s.Texture.Kind} {s.After?.PixelWidth}x{s.After?.PixelHeight}")));
            Check(model.Roads.HasUnsaved && model.Roads.CanRevertAll, $"{road.Name}: {model.Roads.PendingText}");
            if (road.Id is "SC5A_Asphalt" or "SC5A_Paver") await Snap(window, Path.Combine(shots, $"real_one_{road.Id}.png"));
            model.Roads.RevertAll.Execute(null);
            await Settle();
        }
        await Task.Run(() =>
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var rows = model.Textures.Items.SourceCollection.Cast<ItemRow>().Where(r => r.Item.Section != GameSection.Buildings).ToList();
            var thumbs = rows.AsParallel().WithDegreeOfParallelism(4).Select(r => (r, r.Thumb)).ToList();
            // Две модели игры пустые, в них нет ни одного треугольника
            var none = thumbs.Where(t => t.Thumb == null && XacModel.Parse(File.ReadAllBytes(Path.Combine(game.Root, t.r.Item.ModelPath!))).Parts.Count > 0).Select(t => t.r.Id).ToList();
            Check(none.Count == 0, $"значков {rows.Count} за {watch.Elapsed.TotalSeconds:0.0} с, не нарисовано {none.Count}: {string.Join(", ", none.Take(8))}");
            foreach (var g in rows.GroupBy(r => r.Item.Section))
            {
                var some = g.Where((_, i) => i % Math.Max(1, g.Count() / 96) == 0).Take(96).ToList();
                var sheet = new byte[72 * 16 * 72 * 6 * 4];
                for (int i = 0; i < some.Count; i++) if (some[i].Thumb is { } thumb) thumb.CopyPixels(sheet, 72 * 16 * 4, (i / 16 * 72 * 72 * 16 + i % 16 * 72) * 4);
                File.WriteAllBytes(Path.Combine(shots, $"thumbs_{g.Key}.png"), new Picture(72 * 16, 72 * 6, sheet).ToPng(false));
            }
        });
        await RealSkyAsync(window, model, dir, shots);
        if (grass != null)
        {
            model.SelectedTab = 3;
            await Settle();
            await model.Ground.LoadAsync(model.Ground.CoverColor, grass);
            await model.Ground.LoadAsync(model.Ground.Materials[0].Color, grass);
            for (int i = 0; i < 12; i++) await Settle();
            Console.WriteLine(model.Ground.StateText);
            Check(model.Ground.After != null && model.Ground.CanBuild && model.Ground.Materials[0].Normal.HasPicture, "земля настоящей игры собрана, рельеф найден рядом");
            await SnapGround(window, shots, expected == null ? "own" : "real");
            var m = model.Ground.Materials[0];
            await Task.Run(() =>
            {
                if (expected == null)
                {
                    var own = Seamless.Relief(m.Normal.Picture!, 512);
                    double blue = 0, tilt = 0;
                    for (int i = 0; i < own.Length; i += 3) { blue += own[i + 2]; tilt += Math.Pow(own[i] / 127.5 - 1, 2) + Math.Pow(own[i + 1] / 127.5 - 1, 2); }
                    Check(blue / (own.Length / 3) > 235, $"рельеф из высот: синий {blue / (own.Length / 3):0}, наклон {Math.Sqrt(tilt / (own.Length / 3)):0.000}");
                    return;
                }
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var recipe = new GroundRecipe(new Dictionary<GroundMaterialKind, GroundMaterial> { [GroundMaterialKind.Grass] = new(m.Color.Picture!, m.Normal.Picture) }, 8, 0.5, false);
                var atlas = new GroundAtlas(game.Root);
                var prepared = GroundAtlas.Prepare(recipe);
                var files = GroundAtlas.Maps.SelectMany(map => atlas.Files(map, prepared)).ToList();
                Console.WriteLine($"14 картинок за {watch.Elapsed.TotalSeconds:0.0} с");
                foreach (var (path, png) in files)
                {
                    byte[] a = Picture.Decode(png, path).Pixels, b = Picture.Load(Path.Combine(expected!, Path.GetFileName(path))).Pixels;
                    long sum = 0;
                    int worst = 0;
                    for (int i = 0; i < a.Length; i++) { int d = Math.Abs(a[i] - b[i]); sum += d; worst = Math.Max(worst, d); }
                    Check(sum / (double)a.Length < 1.5, $"{Path.GetFileName(path)} отличие от прежнего построителя: среднее {sum / (double)a.Length:0.000}, наибольшее {worst}");
                }
            });
        }
        window.Close();

        var all = model.Textures.Items.SourceCollection.Cast<ItemRow>().SelectMany(b => b.Item.Textures).SelectMany(t => new[] { t.Path, t.LowPath })
            .OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        int bad = 0;
        await Task.Run(() => Parallel.ForEach(all, new ParallelOptions { MaxDegreeOfParallelism = 4 }, t =>
        {
            try { Picture.Load(Path.Combine(game.Root, t)); }
            catch (ModException e) { Interlocked.Increment(ref bad); Console.WriteLine($"{t}: {e.Message}"); }
        }));
        Check(bad == 0, $"картинок игры прочитано {all.Count - bad} из {all.Count}");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
    }

    static async Task Snap(Window window, string file, bool settle = true)
    {
        if (settle) await Settle();
        var root = (FrameworkElement)window.FindName("Root");
        var image = new RenderTargetBitmap((int)(root.ActualWidth * 1.5), (int)(root.ActualHeight * 1.5), 144, 144, PixelFormats.Pbgra32);
        image.Render(root);
        var png = new PngBitmapEncoder();
        png.Frames.Add(BitmapFrame.Create(image));
        using var s = File.Create(file);
        png.Save(s);
    }

    /// <summary>Купол настоящей игры. Разметка та же, что в опыте 28.12.2026: в игре слева направо стояли 3, 2, 1, то есть картинка видна зеркально.</summary>
    static async Task RealSkyAsync(MainWindow window, MainViewModel model, string dir, string shots)
    {
        var s = model.Sky;
        model.SelectedTab = 4;
        while (s.Scene == null) await Settle();
        Console.WriteLine("небо: " + string.Join("; ", s.SetNames!));
        Check(s.SetNames!.Count == 16, $"наборов {s.SetNames.Count - 1}");
        var skies = await Task.Run(() => Skies.Load(model.Game!.Root));
        Check(skies.Sets.Count(x => x.Name == x.Id) == 0, "у всех наборов есть название");
        // Цвет точки говорит, куда она смотрит: красный растёт вправо, зелёный вверх
        const int w = 2048, h = 1024;
        var pixels = new byte[w * h * 4];
        for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) (pixels[(y * w + x) * 4 + 2], pixels[(y * w + x) * 4 + 1], pixels[(y * w + x) * 4 + 3]) = ((byte)(x * 255 / w), (byte)((h - y) * 255 / h), 255);
        var made = SkyPainter.Paint(skies.Dome, new Picture(w, h, pixels), SkyLayout.Sphere, 0, 1024);
        (int R, int G) At(double u, double v) { int i = ((int)(v * 1024) * 1024 + (int)(u * 1024)) * 4; return (made.Pixels[i + 2], made.Pixels[i + 1]); }
        Check(At(0.1, 0.49).R > At(0.3, 0.49).R && At(0.3, 0.49).R > At(0.45, 0.49).R, $"верхняя полоса зеркальна: {At(0.1, 0.49)} {At(0.3, 0.49)} {At(0.45, 0.49)}");
        Check(At(0.6, 0.99).R > At(0.9, 0.99).R && Math.Abs(At(0.25, 0.49).R - 127) < 4, $"нижняя полоса продолжает круг: {At(0.6, 0.99)} {At(0.9, 0.99)}, середина {At(0.25, 0.49)}");
        Check(Math.Abs(At(0.25, 0.49).G - 128) < 5 && At(0.25, 0.2).G > 155 && At(0.25, 0.2).G < 185, $"горизонт внизу полосы: {At(0.25, 0.49).G}, выше {At(0.25, 0.2).G}");
        double seam = Math.Max(Math.Abs(At(0.998, 0.4).R - At(0.002, 0.9).R), Math.Abs(At(0.002, 0.4).R - At(0.998, 0.9).R));
        Check(seam < 4, $"полосы стыкуются без шва, разница {seam}");
        Check(!made.HasAlpha, "непрозрачная панорама осталась непрозрачной");

        await Snap(window, Path.Combine(shots, "real_sky_game.png"));
        var pano = Path.Combine(dir, "pano.png");
        SavePicture(pano, 4096, 2048, Panorama, new PngBitmapEncoder());
        var before = s.Scene;
        await s.LoadAsync(s.Day, pano);
        while (s.Scene == before) await Settle();
        await Settle();
        await Snap(window, Path.Combine(shots, "real_sky_own.png"));
        foreach (var hour in new[] { 5.5, 20, 21, 23 })
        {
            s.Hour = hour;
            await Settle();
            await Snap(window, Path.Combine(shots, $"real_sky_{hour:00.0}.png"), false);
        }
        var cubeDir = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(shots))!, "cube"); // шесть картинок для пробы, если их положили
        if (Directory.Exists(cubeDir))
        {
            s.Hour = 12;
            var box = new CubeWindow { Left = -20000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
            box.Show();
            await box.AddAsync(Directory.GetFiles(cubeDir));
            Console.WriteLine($"куб: {box.StatusText} {SkyCube.Seams(box.Sides)}");
            await Snap(box, Path.Combine(shots, "real_cube.png"));
            before = s.Scene;
            await s.AssembleAsync(s.Day, box.Sides);
            box.Close();
            while (s.Scene == before) await Settle();
            await Settle();
            await Snap(window, Path.Combine(shots, "real_sky_cube.png"));
        }
        var marked = Path.Combine(Environment.CurrentDirectory, @"experiments\sky\files\Data\Graphics\Textures\Environment\SC5S_DFT_Good Weather.png");
        if (!File.Exists(marked)) return;
        s.Hour = 12;
        before = s.Scene;
        await s.LoadAsync(s.Day, marked);
        while (s.Scene == before) await Settle();
        Check(s.Day.Layout == (int)SkyLayout.Game, "готовая раскладка узнана");
        await Settle();
        await Snap(window, Path.Combine(shots, "real_sky_marked.png"));

        static Color Panorama(int x, int y)
        {
            if (y >= 1024) return Color.FromRgb(60, 90, 50);
            int part = x / 512; // восемь сторон света, ровные вертикали и линия каждые 15 градусов
            bool line = x % 512 < 10 || y % 171 < 8;
            byte light = (byte)(70 + y * 130 / 1024);
            return line ? Colors.White : Color.FromRgb((byte)(part * 30), light, (byte)(230 - part * 12));
        }
    }

    static async Task SnapGround(Window window, string shots, string name)
    {
        double height = window.Height;
        window.Height = 1500; // вкладка прокручивается, снимаем её целиком
        await Settle();
        await Snap(window, Path.Combine(shots, $"ground_{name}.png"));
        window.Height = height;
    }

    static async Task Run(string shots, string theme)
    {
        var dir = Path.Combine(Path.GetTempPath(), "scsmm-tests", Guid.NewGuid().ToString("N"));
        string mods = Path.Combine(dir, "SimCity Societies"), store = Path.Combine(dir, "store"), packs = Path.Combine(dir, "packs");
        Directory.CreateDirectory(packs);
        Put(Path.Combine(mods, @"Data\Graphics\Textures\Environment\SC5T_Lush.png"), "наша земля");
        bool running = false;
        int launched = 0;
        string? revealed = null;
        var library = new ModLibrary(mods, store, () => running);
        var model = new MainViewModel(library, new GameInstall(FakeGame(Path.Combine(dir, "SimCity™ Город"))), () => running, _ => launched++, f => revealed = f);
        var window = new MainWindow(model, new Settings(store)) { Left = -20000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowInTaskbar = false, ShowActivated = false };

        var grass = Pack("SCSMM Трава", "Трава для кисти", (@"Data\Graphics\Textures\Environment\MyGrass.png", 2900000), (@"Localization\Russian\MyGrass.xml", 200));
        var fire = Pack("MRW_Western_main", null, (@"Data\Scripts\Western.cs", 5000), (@"Data\XMLDb\Game\Objects\BUILDINGS\Western Saloon.xml", 3000), (@"Data\Graphics\Textures\Buildings\MRW_Saloon.png", 700000));
        var other = Pack("grass10", null, (@"Data\Graphics\Textures\Environment\MyGrass.png", 100));
        try
        {
            window.Show();
            await Settle();
            Check(model.IsEmpty && model.Status.Contains("Вне модов: 1 файл,"), "пустой список: " + model.Status);
            await Shot("1_empty");

            string? opened = null;
            foreach (var donate in new[] { null, About.Donate })
            {
                var about = new AboutWindow(donate, url => opened = url) { Left = -20000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
                about.Show();
                await Snap(about, Path.Combine(shots, $"17_about{(donate == null ? "" : "_donate")}_{theme}.png"));
                var button = (System.Windows.Controls.Button)about.FindName("DonateButton");
                Check(button.IsVisible == (donate != null), "кнопка доната видна только со ссылкой");
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                Check(opened == donate, "кнопка открывает свою ссылку");
                ((System.Windows.Documents.Hyperlink)about.FindName("GitHubLink")).RaiseEvent(new RoutedEventArgs(System.Windows.Documents.Hyperlink.ClickEvent));
                Check(opened == About.GitHub, "ссылка на GitHub");
                about.Close();
            }

            var install = model.InstallAsync([grass]);
            await Settle();
            Check(model.Prompt?.Yes == "Установить" && model.Prompt.Warning == null, "предпросмотр");
            await Shot("2_install");
            model.No.Execute(null);
            await install;
            Check(model.IsEmpty, "отмена ничего не ставит");

            await Answered(model.InstallAsync([grass]), true);
            Check(model.Mods.Single().IsOn, "мод установлен");

            install = model.InstallAsync([fire]);
            await Settle();
            Check(model.Prompt?.Warning?.Contains("код") == true && model.Prompt.Details![0].StartsWith("КОД"), "предупреждение о коде");
            await Shot("3_code");
            model.Yes.Execute(null);
            await install;

            install = model.InstallAsync([other]);
            await Settle();
            Check(model.Prompt is { Yes: null } p && p.Details!.Single().Contains("SCSMM Трава"), "конфликт");
            await Shot("4_conflict");
            model.No.Execute(null);
            await install;
            Check(model.Mods.Count == 2, "конфликтный мод не установлен");

            await Press(model.Toggle, "MRW_Western_main", false);
            Check(Row("MRW_Western_main").IsOn, "отказ от выключения");
            await Press(model.Toggle, "MRW_Western_main", true);
            Check(!Row("MRW_Western_main").IsOn && !File.Exists(Path.Combine(mods, @"Data\Scripts\Western.cs")), "выключен");

            await Press(model.Remove, "SCSMM Трава", true);
            Check(Row("SCSMM Трава").CanInstall, "остался в хранилище");
            await Answered(model.InstallAsync([grass]), true);
            await Press(model.Remove, "SCSMM Трава", true);
            Check(model.Mods.Count(m => m.CanInstall) == 1, "копии не множатся");
            await Answered(model.InstallAsync([other]), true);
            await Shot("5_list");

            running = true;
            model.CheckGame();
            Check(!model.CanChange && !model.CanLaunch, "при запущенной игре всё закрыто");
            await Shot("6_game_running");
            running = false;
            model.CheckGame();

            model.Launch.Execute(null);
            Check(launched == 1, "запуск игры");

            File.WriteAllText(Path.Combine(packs, "плохой.SCSPack"), "мусор");
            await Answered(model.InstallAsync([Path.Combine(packs, "плохой.SCSPack")]), false);

            await Textures();
            await VehiclesAndRoads();

            model.Restore.Execute(null);
            await Settle();
            await Shot("7_restore");
            model.Yes.Execute(null);
            await Settle();
            var left = Directory.EnumerateFiles(mods, "*", SearchOption.AllDirectories).ToList();
            Check(left.Count == 1 && left[0].EndsWith("SC5T_Lush.png"), "после возврата остались: " + string.Join(", ", left));

            await Ground();
            await Sky();

            // Другой язык: новое окно, та же модель
            model.SelectedTab = 3;
            window = window.Reopen(true);
            await Settle(); await Settle();
            Check(model.Ground.StateText.StartsWith("Now:") && model.Ground.Materials[0].Title == "Grass" && model.Ground.CoverColor.HasPicture && model.Ground.Map == 4, "английский: " + model.Ground.StateText);
            Check(model.Status.StartsWith("Mods on:"), model.Status);
            await SnapGround(window, shots, "english_" + theme);
            model.SelectedTab = 0;
            await Shot("13_english");
            window = window.Reopen(false);
            await Settle();
            Check(model.Status.StartsWith("Включено"), "снова русский");
        }
        finally
        {
            window.Close();
            Directory.Delete(dir, true);
        }

        async Task Sky()
        {
            var s = model.Sky;
            model.SelectedTab = 4;
            while (s.Scene == null) await Settle();
            Check(!s.CanBuild && s.SetNames!.Count == 3 && s.Set == 0, "небо: наборы " + string.Join("; ", s.SetNames!));
            var pano = Path.Combine(packs, "небо.png");
            SavePicture(pano, 800, 400, (x, y) => Color.FromRgb((byte)(x * 255 / 800), (byte)(y < 200 ? 90 : 0), 200), new PngBitmapEncoder());
            var before = s.Scene;
            await s.LoadAsync(s.Day, pano);
            while (s.Scene == before) await Settle();
            Check(s.CanBuild && s.Day.Layout == (int)SkyLayout.Sphere, "панорама узнана по размеру");
            await Cube();
            (s.Set, s.Hour) = (2, 21);
            await Settle(); await Settle();
            Check(s.HourText == "21:00" && s.Note.Contains("40%"), "подсказка: " + s.Note);
            await Shot("18_sky");
            s.Play.Execute(null);
            await Task.Delay(700);
            Check(s.IsPlaying && s.Hour != 21, "сутки идут: " + s.HourText);
            model.SelectedTab = 0;
            Check(!s.IsPlaying, "на другой вкладке прокрутка стоит");
            model.SelectedTab = 4;
            await BuildSky("Sky A");
            string one = Path.Combine(mods, @"Data\Graphics\Textures\Environment\SC5S_One.png"), two = Path.Combine(mods, @"Data\Graphics\Textures\Environment\SC5S_Two.png");
            Check(File.Exists(two) && !File.Exists(one) && Row("Sky A").IsOn, "изменён только выбранный город");
            s.Set = 0;
            await BuildSky("Sky B");
            Check(File.Exists(one) && File.Exists(two) && Row("Sky B").IsOn && !Row("Sky A").IsOn, "второе небо сменило первое");
            Check(!File.Exists(Path.Combine(mods, @"Data\Graphics\Textures\Environment\SC5S_Dark.png")), "ночь без картинки не тронута");
            Check(Picture.Load(one) is { Width: 1024, Height: 1024, HasAlpha: false }, "размер и непрозрачность");
            await Answered(Pressed(s.Remove), true);
            await Settle();
            Check(!File.Exists(one) && Row("Sky B").CanInstall && Row("Sky A").CanInstall, "вернулось небо игры");

            // Включённое небо видно без своих картинок, а при новом дне прежняя ночь остаётся
            await s.LoadAsync(s.Night, pano);
            await BuildSky("Sky C");
            var dark = Path.Combine(mods, @"Data\Graphics\Textures\Environment\SC5S_Dark.png");
            var night = File.ReadAllBytes(dark);
            s.Day.Slot.Set(null, null);
            s.Night.Slot.Set(null, null);
            for (int i = 0; i < 40 && s.Night.Slot.Installed == null; i++) await Settle();
            Check(s.Day.Slot.Shown != null && s.Night.InstalledText?.Contains("Sky C") == true && !s.CanBuild, "стоящее небо показано: " + s.Night.InstalledText);
            await Settle();
            await Shot("21_sky_installed");
            await s.LoadAsync(s.Day, pano);
            await BuildSky("Sky D");
            Check(Row("Sky D").IsOn && !Row("Sky C").IsOn && File.ReadAllBytes(dark).SequenceEqual(night), "прежняя ночь перешла в новое небо");
            await Answered(Pressed(s.Remove), true);
            for (int i = 0; i < 40 && s.Night.Slot.Installed != null; i++) await Settle();
            Check(!File.Exists(dark) && s.Night.InstalledText == null, "после возврата показано небо игры");
            await Shot("21_sky_game");

            // Стороны нарисованы по правилам OpenGL, независимо от раскладки в программе: цвет точки равен направлению взгляда
            async Task Cube()
            {
                const int n = 256;
                (double X, double Y, double Z) To(int side, double a, double b) => side switch { 0 => (-1, -b, a), 1 => (a, -b, 1), 2 => (1, -b, -a), 3 => (-a, -b, -1), 4 => (a, 1, b), _ => (a, -1, -b) };
                static Color Of(double x, double y, double z)
                {
                    double r = Math.Sqrt(x * x + y * y + z * z);
                    return Color.FromRgb((byte)(127.5 + 127 * x / r), (byte)(127.5 + 127 * y / r), (byte)(127.5 + 127 * z / r));
                }
                string[] codes = ["nx", "pz", "px", "nz", "py", "ny"];
                var files = codes.Select(c => Path.Combine(packs, "cube", $"sky_{c}.png")).ToArray();
                for (int i = 0; i < 6; i++)
                {
                    int side = i;
                    SavePicture(files[i], n, n, (x, y) => { var (dx, dy, dz) = To(side, (x + 0.5) / n * 2 - 1, (y + 0.5) / n * 2 - 1); return Of(dx, dy, dz); }, new PngBitmapEncoder());
                }
                var sides = files.Select(f => (Picture?)SkyCube.Load(f)).ToArray();
                Check(SkyCube.Fits(sides), $"края куба сходятся: {SkyCube.Seams(sides)}");
                int Worst(Picture p)
                {
                    int worst = 0;
                    for (int y = 0; y < p.Height; y += 7) for (int x = 0; x < p.Width; x += 7)
                    {
                        double turn = ((x + 0.5) / p.Width * 4 - 1.5) * Math.PI / 2, up = (0.5 - (y + 0.5) / p.Height) * Math.PI;
                        var c = Of(Math.Cos(up) * Math.Sin(turn), Math.Sin(up), Math.Cos(up) * Math.Cos(turn));
                        int at = (y * p.Width + x) * 4;
                        worst = Math.Max(worst, Math.Max(Math.Abs(p.Pixels[at] - c.B), Math.Max(Math.Abs(p.Pixels[at + 1] - c.G), Math.Abs(p.Pixels[at + 2] - c.R))));
                    }
                    return worst;
                }
                int off = Worst(SkyCube.ToPanorama(sides));
                Check(off <= 3, $"панорама из куба смотрит куда надо, разница {off}");
                Picture?[] mixed = [sides[0], sides[2], sides[3], sides[1], SkyCube.Turned(sides[4]!), null];
                var fixedUp = SkyCube.Arrange(mixed);
                Check(!SkyCube.Fits(mixed) && SkyCube.Fits(fixedUp) && fixedUp[1] == sides[1] && fixedUp[4]!.Pixels.SequenceEqual(sides[4]!.Pixels), "перепутанные стороны и повёрнутый верх встали на место");
                Check(new[] { "SkyPosX.png", "day_front.jpg", "SKY_NZ.png", "box_up.png", "Sunset Left.png", "dn.png" }.Select(SkyCube.SideOf).SequenceEqual([2, 1, 3, 4, 0, 5]) && SkyCube.SideOf("облако 1.png") == null, "стороны узнаны по именам");

                var cross = Path.Combine(packs, "cross.png");
                SavePicture(cross, n * 4, n * 3, (x, y) =>
                {
                    int side = Array.IndexOf(SkyCube.Places, (x / n, y / n));
                    if (side < 0) return Colors.Black;
                    var (dx, dy, dz) = To(side, (x % n + 0.5) / n * 2 - 1, (y % n + 0.5) / n * 2 - 1);
                    return Of(dx, dy, dz);
                }, new PngBitmapEncoder());
                await s.LoadAsync(s.Night, cross);
                Check(s.Night.Layout == (int)SkyLayout.Cross && Worst(SkyCube.ToPanorama(SkyCube.Slice(s.Night.Slot.Picture!))) <= 3, "развёртка крестом узнана и разрезана");
                var photo = new Picture(1024, 768, new byte[1024 * 768 * 4]);
                for (int i = 0; i < photo.Pixels.Length; i++) photo.Pixels[i] = (byte)(i / 4096 + i % 4096 / 40);
                Check(SkyPainter.Guess(photo) == SkyLayout.Photo, "фото 4 к 3 не принято за развёртку");

                var box = new CubeWindow { Left = -20000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
                box.Show();
                Check(!box.IsReady && box.StatusText.Contains("PZ"), "пустое окно: " + box.StatusText);
                await Snap(box, Path.Combine(shots, $"19_cube_empty_{theme}.png"));
                await box.AddAsync([pano]);
                Check(!box.IsReady && box.StatusText.Contains("небо.png"), "непонятное имя: " + box.StatusText);
                await box.SetAsync(1, pano);
                Check(box.Sides[1] == null && box.StatusText.Contains("не квадратная"), "не квадрат: " + box.StatusText);
                await box.AddAsync(files[..5]);
                Check(box.IsReady && box.StatusText.StartsWith("Края сходятся,"), "без низа можно: " + box.StatusText);
                await Snap(box, Path.Combine(shots, $"19_cube_{theme}.png"));
                await s.AssembleAsync(s.Night, box.Sides);
                Check(s.Night.HasPicture && s.Night.Cube != null && s.Night.Layout == (int)SkyLayout.Sphere, "небо собрано из шести картинок");
                box.Close();
                s.Night.Slot.Set(null, null);
                Check(s.Night.Cube == null, "куб убран вместе с картинкой");
                await Settle();
            }

            async Task BuildSky(string name)
            {
                await Settle();
                s.Build.Execute(null);
                await Settle();
                model.Prompt!.Input!.Text = name;
                model.Yes.Execute(null);
                while (model.HasPrompt || model.IsBusy) await Settle();
                while (!model.HasPrompt) await Settle();
                model.No.Execute(null);
                await Settle();
            }
        }

        async Task Ground()
        {
            var g = model.Ground;
            string root = model.Game!.Root, loose = Path.Combine(mods, GroundAtlas.ColorPath("Lush"));
            var real = GameInstall.Find().FirstOrDefault(x => x.HasDestinations);
            string[] tweaked = [GameInstall.BaseExe, GameInstall.DestinationsExe, .. new[] { "Terrain.fx", "TerrainA.fx", "BlinnUnderWater.fx", "BlinnUnderWaterA.fx" }.Select(n => @"Data\Graphics\DXEffects\" + n)];
            if (real == null) Console.WriteLine("skip  игра не найдена, правки exe не проверены");
            else
                foreach (var t in tweaked)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, t))!);
                    File.Copy(Path.Combine(real.Root, t), Path.Combine(root, t));
                }
            string Print() => string.Join("|", tweaked.Where(t => File.Exists(Path.Combine(root, t))).Select(t => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(Path.Combine(root, t))))));

            model.SelectedTab = 3;
            for (int i = 0; i < 40 && g.Before == null; i++) await Settle();
            Check(!g.CanCreateCover && !g.CanBuild && g.Before != null, "без картинок делать нечего: " + g.StateText);

            Check(g.CoverNormal.Help?.Contains("карта нормалей") == true && g.CoverColor.Help == null && g.Materials.All(m => m.Normal.Help != null && m.Color.Help == null), "подсказка только у рельефа");
            var labels = Visuals(window).OfType<System.Windows.Controls.ContentControl>().Where(c => c.Tag is "Рельеф" && c.IsVisible).ToList();
            var tip = (System.Windows.Controls.ToolTip)labels[0].ToolTip;
            tip.PlacementTarget = labels[0];
            await Settle();
            Check(labels.Count == 5 && (tip.Content as System.Windows.Controls.TextBlock)?.Text == g.CoverNormal.Help, $"подсказок у рельефа {labels.Count}, текст на месте");

            static IEnumerable<DependencyObject> Visuals(DependencyObject of)
            {
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(of); i++)
                {
                    var child = VisualTreeHelper.GetChild(of, i);
                    yield return child;
                    foreach (var deeper in Visuals(child)) yield return deeper;
                }
            }

            string leaf = Path.Combine(packs, "лист.png"), leafNormal = Path.Combine(packs, "лист_normal.png");
            SavePicture(leaf, 600, 500, (x, y) => Color.FromRgb((byte)(60 + x % 50), (byte)(120 + y % 50), 40), new PngBitmapEncoder());
            SavePicture(leafNormal, 512, 512, (x, y) => Color.FromRgb(128, 128, 255), new PngBitmapEncoder());
            await g.LoadAsync(g.CoverColor, leaf);
            g.CoverName = "Моя трава №1";
            await Settle();
            Check(g.CanCreateCover && g.CoverNormal.HasPicture && g.CoverPreview != null, "покрытие можно создать, рельеф найден рядом");
            await Answered(Pressed(g.CreateCover), false);
            var cover = Row("SCSMM_Moya_trava_1");
            Check(cover.IsOn && File.Exists(Path.Combine(mods, @"Data\Graphics\Textures\Environment\SCSMM_Moya_trava_1_bump.png")), "покрытие стало модом");
            var icon = Picture.Load(Path.Combine(mods, @"Data\Graphics\Textures\interface\portraits\SCSMM_Moya_trava_1_icon.png"));
            var text = File.ReadAllText(Path.Combine(mods, @"Localization\Russian\SCSMM_Moya_trava_1_text.xml"));
            Check(icon is { Width: 128, Height: 128 } && text.Contains("Моя трава №1"), "значок и русское название");
            g.CoverSize = 2;
            await Answered(Pressed(g.CreateCover), true);
            await Answered(Task.CompletedTask, false);
            Check(File.ReadAllText(Path.Combine(mods, @"Data\XMLDb\Game\DECORATIVE TERRAIN SETS\SCSMM_Moya_trava_1.xml")).Contains("tileSpan=\"16\""), "повторное создание заменило размер");

            await g.LoadAsync(g.Materials[0].Color, leaf);
            for (int i = 0; i < 4; i++) await Settle();
            Check(g.CanBuild && g.After != null, "просмотр земли");
            await SnapGround(window, shots, theme);
            await Answered(Pressed(g.BuildGround), false);
            Check(File.ReadAllText(loose) == "наша земля", "отказ не тронул прежнюю землю");
            g.BuildGround.Execute(null);
            await Settle();
            var name = model.Prompt!.Input!;
            name.Text = "Моя земля";
            Check(!name.IsValid, "кириллица в имени: " + name.Error);
            await Shot("10_name");
            name.Text = "SCSMM_Moya_trava_1";
            Check(!name.IsValid, "имя занято покрытием: " + name.Error);
            name.Text = GroundViewModel.GroundMod;
            Check(name.IsValid, "латиница подходит");
            model.Yes.Execute(null);
            await Settle();
            Check(model.Prompt?.Text.Contains(GroundViewModel.OldGroundMod) == true, "предупреждение о прежней земле");
            var steps = new List<double>();
            string? work = null;
            model.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(model.Progress)) { steps.Add(model.Progress); work ??= model.ProgressText; } };
            model.Yes.Execute(null);
            while (model.ProgressText == null || model.Progress is < 0.3 or 1) await Task.Delay(20);
            await Snap(window, Path.Combine(shots, $"12_progress_{theme}.png"), false);
            while (!model.HasPrompt) await Settle();
            model.No.Execute(null);
            await Settle();
            Check(Row(GroundViewModel.GroundMod).IsOn && Row(GroundViewModel.OldGroundMod).CanInstall && new FileInfo(loose).Length > 10000, "земля собрана, прежняя в хранилище");
            Check(Directory.GetFiles(Path.GetDirectoryName(loose)!, "SC5T_*").Length == 14, "14 картинок");
            var grass = g.Materials[0];
            Check(grass.Color.Installed == null && g.InstalledText?.Contains(GroundViewModel.GroundMod) == true, "со своей картинкой прежние не показаны: " + g.InstalledText);
            grass.Color.Set(null, null);
            for (int i = 0; i < 40 && grass.Color.Installed == null; i++) await Settle();
            Check(grass.Color.Shown != null && !grass.Color.HasPicture && !g.CanBuild && g.BeforeText == "Сейчас", "трава включённого мода видна на вкладке");
            await SnapGround(window, shots, "installed_" + theme);
            var ground = Row(GroundViewModel.GroundMod);
            Check(ground.Pictures!.Count == 14, "у мода 14 картинок");
            var album = new PicturesWindow(ground.Name, ground.Pictures) { Left = -20000, Top = 0, WindowStartupLocation = WindowStartupLocation.Manual, ShowActivated = false };
            album.Show();
            await album.Loading;
            Check(album.Shown.Count == 14 && album.Shown.All(t => t.Image != null && t.Details == "2048×2048"), "все картинки мода показаны");
            await Snap(album, Path.Combine(shots, $"20_pictures_{theme}.png"));
            album.Close();
            Check(steps.Count > 15 && steps.Skip(1).Zip(steps).All(p => p.First >= p.Second || p.First == 0) && model.ProgressText == null, $"полоса росла, шагов {steps.Count}, потом убрана");

            await Answered(Pressed(g.RemoveGround), true);
            await Answered(Task.CompletedTask, false);
            Check(!File.Exists(loose) && Row(GroundViewModel.GroundMod).CanInstall, "вернулась земля игры");
            for (int i = 0; i < 40 && g.InstalledText != null; i++) await Settle();
            Check(g.InstalledText == null && grass.Color.Shown == null, "без мода места снова пустые");
            Check(Row(GroundViewModel.GroundMod).Pictures is { Count: 14 } packed && packed[0].Read().Length > 1000, "картинки видны и в копии");

            // Рельеф: серые высоты годятся, затенение и EXR нет
            string high = Path.Combine(packs, "песок_disp.png"), shade = Path.Combine(packs, "песок_ao.png"), exr = Path.Combine(packs, "песок_nor.exr");
            SavePicture(Path.Combine(packs, "песок_diff.png"), 256, 256, (x, y) => Colors.Tan, new PngBitmapEncoder());
            foreach (var file in new[] { high, shade }) SavePicture(file, 256, 256, (x, y) => { var v = (byte)(200 + 40 * Math.Sin(x * Math.PI / 32)); return Color.FromRgb(v, v, v); }, new PngBitmapEncoder());
            File.WriteAllText(exr, "exr");
            await g.LoadAsync(g.Materials[2].Color, Path.Combine(packs, "песок_diff.png"));
            await Settle();
            var relief = Seamless.Relief(g.Materials[2].Normal.Picture!, 256);
            Check(relief.Where((_, i) => i % 3 == 2).Average() > 230 && relief.Max() > 170, "серые высоты нашлись рядом и стали картой нормалей");
            await Answered(g.LoadAsync(g.Materials[2].Normal, shade), false);
            var set = Path.Combine(packs, "набор");
            string Of(string map) => Path.Combine(set, $"grass_02_{map}_4k.png");
            Directory.CreateDirectory(set);
            foreach (var map in new[] { "base", "height", "amibent_occlusion", "mask" }) File.Copy(high, Of(map));
            Check(GroundViewModel.FindRelief(Of("base")) == Of("height"), "у _base нашлись высоты");
            File.Copy(leafNormal, Of("normal_gl"));
            Check(GroundViewModel.FindRelief(Of("base")) == Of("normal_gl"), "нормали важнее высот");
            File.Copy(leafNormal, Of("normal_dx"));
            Check(GroundViewModel.FindRelief(Of("base")) == Of("normal_dx"), "сначала вид DirectX");
            Check(new[] { "amibent_occlusion", "mask" }.All(n => Seamless.ReliefProblem(Picture.Load(high), Path.GetFileName(Of(n))) != null) && Seamless.ReliefProblem(Picture.Load(high), Path.GetFileName(Of("height"))) == null, "затенение и маска отклонены, высоты приняты");
            await Answered(g.LoadAsync(g.Materials[2].Normal, exr), false);
            await Answered(g.LoadAsync(g.Materials[2].Normal, leaf), false);

            // Две земли с разными именами: работает последняя, прежняя выключена
            async Task Build(string name)
            {
                g.BuildGround.Execute(null);
                await Settle();
                model.Prompt!.Input!.Text = name;
                model.Yes.Execute(null);
                while (model.HasPrompt || model.IsBusy) await Settle();
                while (!model.HasPrompt) await Settle();
                model.No.Execute(null);
                await Settle();
            }
            await Build("Ground A");
            await Build("Ground B");
            Check(!Row("Ground A").IsOn && Row("Ground A").CanToggle && Row("Ground B").IsOn, "вторая земля сменила первую");
            var forever = Pressed(model.Remove, Row("Ground B"));
            await Settle();
            model.Prompt!.Option!.IsOn = true;
            await Shot("11_remove_forever");
            model.Yes.Execute(null);
            while (model.HasPrompt || model.IsBusy) await Settle();
            await Settle();
            Check(model.Mods.All(m => m.Name != "Ground B"), "удалена вместе с копией");
            await Press(model.Remove, "Ground A", true);
            await Press(model.Erase, "Ground A", true);
            Check(model.Mods.All(m => m.Name != "Ground A"), "копия стёрта навсегда");
            await Answered(model.InstallAsync([Row(GroundViewModel.OldGroundMod).StoredFile!]), true);
            Check(File.ReadAllText(loose) == "наша земля", "прежняя земля возвращается из списка");

            if (real == null) return;
            // Настоящая игра могла быть уже изменена менеджером, начинаем с оригинала
            if (g.CanReset) { await Answered(Pressed(g.ResetTweaks), true); await Settle(); }
            var clean = Print();
            Check(g.CanUseTweaks && !g.CanApply && !g.CanReset, "файлы игры оригинальные");
            (g.Detail, g.Look) = (1, 2);
            Check(g.CanApply, "есть что применить");
            await Answered(Pressed(g.ApplyTweaks), false);
            Check(Print() == clean, "отказ ничего не меняет");
            await Answered(Pressed(g.ApplyTweaks), true);
            for (int i = 0; i < 3; i++) await Settle();
            Check(Print() != clean && g.CanReset && g.StateText.Contains("2048"), g.StateText);
            await Answered(Pressed(g.ResetTweaks), true);
            for (int i = 0; i < 3; i++) await Settle();
            Check(Print() == clean && !g.CanReset, "возврат побайтовый: " + g.StateText);
        }

        async Task VehiclesAndRoads()
        {
            string Live(string path) => Path.Combine(mods, path);
            string red = @"Data\Graphics\Textures\Vehicles\SC5V_Van_Red.png", straight = @"Data\Graphics\Textures\Environment\R Straight.png";
            var tx = model.Textures;
            model.SelectedTab = 1;
            tx.Section = 1;
            await Settle();
            Check(tx.Selected == null && tx.Items!.Cast<ItemRow>().Single().Name == "Van", "раздел машин");
            Check(Lines() == 1, "машина видна в списке окна");
            tx.Selected = tx.Items!.Cast<ItemRow>().Single();
            for (int i = 0; i < 3; i++) await Settle();
            Check(tx.Paints!.Count == 3 && tx.Paint!.Paint == "Green" && tx.Slots[2].Title == "Цвет: Red (грязная)", "все окраски: " + string.Join("; ", tx.Slots.Select(s => s.Title)));
            Check(tx.Selected!.Thumb != null, "значок нарисован по модели");
            var green = tx.Scene;
            tx.Paint = tx.Paints[1];
            for (int i = 0; i < 2; i++) await Settle();
            Check(!Same(green!, tx.Scene!), "другая окраска видна на модели");
            tx.Paint = tx.Paints[0];
            var yellow = Path.Combine(packs, "желтая.png");
            SavePicture(yellow, 256, 256, (x, y) => Colors.Gold, new PngBitmapEncoder());
            await tx.ReplaceAsync(tx.Slots[1], yellow);
            for (int i = 0; i < 2; i++) await Settle();
            Check(tx.Paint!.Paint == "Red", "после замены показана изменённая окраска");
            await Shot("14_vehicles");
            await Answered(Pressed(tx.Save), false);
            Check(File.Exists(Live(red)) && Row(TexturesViewModel.DefaultMod).IsOn, "машина сохранена в мод");

            var roads = model.Roads;
            model.SelectedTab = 2;
            for (int i = 0; i < 3; i++) await Settle();
            Check(roads.Items!.Cast<ItemRow>().Count() == 3 && Lines() == 3, "дороги отдельно");
            roads.Selected = roads.Items!.Cast<ItemRow>().Single(i => i.Name == "A");
            for (int i = 0; i < 3; i++) await Settle();
            Check(roads.Slots.Select(s => s.Title).SequenceEqual(["Прямая. Цвет", "Прямая. Рельеф", "Переход в просёлок. Цвет", "Край дороги. Цвет"]), string.Join("; ", roads.Slots.Select(s => s.Title)));
            var plan = roads.Plan!;
            Check(At(plan, 128, 384) == Colors.DimGray && At(plan, 5, 384) == Colors.White && At(plan, 1530, 128) == Colors.Peru && At(plan, 1290, 128) == Colors.DimGray, "участки и тротуар на местах");
            roads.Climate = 2;
            for (int i = 0; i < 2; i++) await Settle();
            Check(At(roads.Plan!, 1530, 128) == Colors.Khaki, "переход пустыни");
            await roads.ReplaceAsync(roads.Slots[0], yellow);
            for (int i = 0; i < 2; i++) await Settle();
            Check(At(roads.Plan!, 128, 384) == Colors.Gold && roads.HasUnsaved && !tx.HasUnsaved, "замена видна на плане");
            await Shot("15_roads");
            roads.ModelLook = 1;
            for (int i = 0; i < 2; i++) await Settle();
            Check(At(roads.Plan!, 128, 384) == Colors.DimGray, "оригинал для сравнения");
            roads.ModelLook = 0;
            await Answered(Pressed(roads.Save), false);
            Check(File.Exists(Live(straight)) && Row("SCSMM_Roads").IsOn && !File.Exists(Live(@"Data\Graphics\Textures\Environment\R Straight_Bump.png")), "дорога сохранена отдельным модом");
            await Pressed(roads.Revert, roads.Slots[0]);
            await Settle();
            await Answered(Pressed(roads.Save), false);
            Check(!File.Exists(Live(straight)) && model.Mods.All(m => m.Name != "SCSMM_Roads" || !m.IsOn), "оригинал дороги вернулся");

            // Одна картинка на все участки: покрытие своё, разметка и земля сняты с асфальта и бетона
            var gray = Path.Combine(packs, "серая.png");
            SavePicture(gray, 100, 80, (x, y) => Color.FromRgb(90, 100, 110), new PngBitmapEncoder());
            roads.Climate = 0;
            Check(roads.CanSpread && !roads.CanRevertAll, "режим одной картинки доступен");
            await roads.SpreadAsync(gray);
            for (int i = 0; i < 2; i++) await Settle();
            var own = Color.FromRgb(90, 100, 110);
            Check(At(roads.Plan!, 60, 384) == own && At(roads.Plan!, 1290, 60) == own && At(roads.Plan!, 128, 384).R > 180 && Near(At(roads.Plan!, 1530, 128), Colors.Peru), $"покрытие, разметка и земля: {At(roads.Plan!, 60, 384)} {At(roads.Plan!, 128, 384)} {At(roads.Plan!, 1530, 128)}");
            Check(roads.PendingText.Contains("4") && roads.Slots.Single(s => s.Title.StartsWith("Край")).After == null && roads.SpreadText.Contains("серая.png"), "край не тронут: " + roads.PendingText);
            // Тротуар: слева тёмная треть, справа светлая, середина своя. Обрезка по ширине оставляет середину без сжатия
            var slab = Path.Combine(packs, "плитка.png");
            SavePicture(slab, 400, 400, (x, y) => x < 90 || x >= 310 ? Colors.Black : y < 200 ? Colors.Teal : Colors.Orchid, new PngBitmapEncoder());
            Check(roads.CanSpreadCurb, "тротуар можно выбрать");
            await roads.SpreadCurbAsync(slab);
            for (int i = 0; i < 2; i++) await Settle();
            var curb = roads.Slots.Single(s => s.Title == "Край дороги. Цвет").After!;
            Check(curb is { PixelWidth: 512, PixelHeight: 1024 } && Near(At(curb, 2, 300), Colors.Teal) && Near(At(curb, 509, 300), Colors.Teal) && Near(At(curb, 256, 700), Colors.Orchid), "пропорции тротуара сохранены");
            Check(Near(At(curb, 256, 0), At(curb, 256, 1023)) && roads.PendingText.Contains("5") && roads.SpreadText.Contains("серая.png") && roads.SpreadText.Contains("плитка.png"), "тротуар повторяется без шва: " + roads.SpreadText);
            await Shot("16_one_picture");
            roads.Marks = 1;
            for (int i = 0; i < 3; i++) await Settle();
            Check(At(roads.Plan!, 128, 384) == own, "без разметки");
            await Pressed(roads.RevertAll);
            for (int i = 0; i < 2; i++) await Settle();
            Check(!roads.HasUnsaved && At(roads.Plan!, 60, 384) == Colors.DimGray && !roads.CanRevertAll, "все участки вернулись до сохранения");
            roads.Marks = 0;
            await Settle();
            Check(!roads.HasUnsaved, "после отмены выбор разметки ничего не создаёт");
            await roads.SpreadAsync(gray);
            await Answered(Pressed(roads.Save), false);
            Check(new[] { "R Straight", "R Straight_Bump", "T", "T_Desert" }.All(n => File.Exists(Live($@"Data\Graphics\Textures\Environment\{n}.png"))) && !File.Exists(Live(@"Data\Graphics\Textures\Environment\R Curb.png")), "все участки сохранены в мод");
            await Pressed(roads.RevertAll);
            await Settle();
            await Answered(Pressed(roads.Save), false);
            Check(!File.Exists(Live(straight)) && model.Mods.All(m => m.Name != "SCSMM_Roads" || !m.IsOn), "и вернулись все разом");
            var tile = RoadSkin.Surface(Picture.Load(Path.Combine(packs, "новая.jpg")), 2, 256);
            Check(Enumerable.Range(0, 256).All(i => Enumerable.Range(0, 3).All(c => Math.Abs(tile[i * 3 + c] - tile[i * 256 * 3 + c]) < 0.5 && Math.Abs(tile[i * 3 + c] - tile[(255 * 256 + i) * 3 + c]) < 0.5
                && Math.Abs(tile[i * 3 + c] - tile[(i * 256 + 255) * 3 + c]) < 0.5 && Math.Abs(tile[i * 3 + c] - tile[(255 - i) * 3 + c]) < 0.5)), "края плитки одинаковы при любом повороте");
            model.SelectedTab = 0;
            await Settle();

            static bool Near(Color a, Color b) => Math.Abs(a.R - b.R) < 4 && Math.Abs(a.G - b.G) < 4 && Math.Abs(a.B - b.B) < 4;
            int Lines() => Below((DependencyObject)window.FindName("Root")).OfType<System.Windows.Controls.ListBoxItem>().Count(i => i.DataContext is ItemRow && i.IsVisible);
            static IEnumerable<DependencyObject> Below(DependencyObject d) =>
                Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(d)).Select(i => VisualTreeHelper.GetChild(d, i)).SelectMany(c => Below(c).Prepend(c));
            static Color At(BitmapSource image, int x, int y)
            {
                var p = new byte[4];
                image.CopyPixels(new Int32Rect(x, y, 1, 1), p, 4, 0);
                return Color.FromRgb(p[2], p[1], p[0]);
            }
            static bool Same(ModelScene a, ModelScene b) => ModelRenderer.Render(a, ModelCamera.Start, 60, 60, false, false).Pixels.AsSpan().SequenceEqual(ModelRenderer.Render(b, ModelCamera.Start, 60, 60, false, false).Pixels);
        }

        async Task Textures()
        {
            var tx = model.Textures;
            string color = @"Data\Graphics\Textures\Buildings\Wall.png", low = @"Data\Graphics\Textures\Buildings\Low_Wall.png", glass = @"Data\Graphics\Textures\Buildings\Wall_Ems.png";
            string Live(string path) => Path.Combine(mods, path);
            model.SelectedTab = 1;
            await Settle();
            Check(tx.Items!.Cast<ItemRow>().Count() == 2, "каталог из двух зданий");
            tx.Search = "ратуша";
            tx.Selected = tx.Items!.Cast<ItemRow>().Single();
            tx.Search = "";
            await Settle();
            Check(tx.Slots.Count == 3 && tx.Slots[0].Title == "Цвет" && tx.Slots[0].Shared!.Contains("Дом") && tx.Slots[2].Shared == null, "картинки здания");
            Check(!tx.CanSave && tx.Slots.All(s => !s.CanRevert && s.After == null), "пока менять нечего");
            var view = (ModelView)window.FindName("Model");
            async Task<byte[]> Drawn()
            {
                await Settle();
                while (view.IsDrawing) await Task.Delay(20);
                return ModelRenderer.Render(tx.Scene!, view.Camera, 200, 150, view.IsNight, false).Pixels;
            }
            var day = await Drawn();
            Check(tx.Scene!.Parts.Single().Maps.Count == 3 && tx.SceneProblem == null, "модель показана");
            await Shot("8_textures");
            tx.DayTime = 1;
            var night = await Drawn();
            Check(day.Average(b => b) > night.Average(b => b) + 30, "ночью темнее");
            await Shot("8_textures_night");
            tx.DayTime = 0;
            view.Camera = view.Camera with { Yaw = 2 };
            Check(!Enumerable.SequenceEqual(day, await Drawn()), "модель повернулась");
            var hall = tx.Selected;
            tx.Selected = tx.Items!.Cast<ItemRow>().First(b => b.Id == "House");
            await Settle();
            Check(tx.Scene == null && tx.SceneProblem != null, "битая модель не мешает: " + tx.SceneProblem);
            tx.Selected = hall;
            Check(Enumerable.SequenceEqual(day, await Drawn()), "у нового здания обычный вид");

            var copy = Path.Combine(packs, "копия.png");
            await tx.ExportAsync(tx.Slots[0], copy);
            var source = Path.Combine(model.Game!.Root, color);
            Check(File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(source)), "копия оригинала");
            await Answered(tx.ExportAsync(tx.Slots[2], source), false);
            Check(File.ReadAllBytes(copy).AsSpan().SequenceEqual(File.ReadAllBytes(source)), "в папку игры не пишем");

            var big = Path.Combine(packs, "новая.jpg");
            SavePicture(big, 3000, 2000, (x, y) => Color.FromRgb((byte)(x / 12), (byte)(y / 8), 60), new JpegBitmapEncoder());
            await tx.ReplaceAsync(tx.Slots[0], big);
            await tx.ReplaceAsync(tx.Slots[2], big);
            var changed = await Drawn();
            Check(!Enumerable.SequenceEqual(day, changed), "несохранённая замена видна на модели");
            tx.ModelLook = 1;
            Check(Enumerable.SequenceEqual(day, await Drawn()), "оригинал для сравнения");
            tx.ModelLook = 0;
            await Drawn();
            Check(tx.CanSave && tx.Slots[0].After is { PixelWidth: 1024, PixelHeight: 1024 }, "новая картинка 1024");
            Check(!File.Exists(Live(color)), "до сохранения на диске ничего нет");
            await Shot("9_replaced");

            // Рисунок из Paint в рельеф не идёт, серые высоты становятся картой нормалей, карта нормалей не меняется
            string gray = Path.Combine(packs, "кирпич_height.bmp"), blue = Path.Combine(packs, "кирпич_normal.png");
            await Answered(tx.ReplaceAsync(tx.Slots[1], big), false);
            SavePicture(gray, 300, 200, (x, y) => { var v = (byte)(x / 20 % 2 * 200 + 20); return Color.FromRgb(v, v, v); }, new BmpBitmapEncoder());
            await tx.ReplaceAsync(tx.Slots[1], gray);
            await Settle();
            var made = new byte[tx.Slots[1].After!.PixelWidth * tx.Slots[1].After!.PixelHeight * 4];
            tx.Slots[1].After!.CopyPixels(made, tx.Slots[1].After!.PixelWidth * 4, 0);
            Check(tx.Slots[1].After is { PixelWidth: 256, PixelHeight: 128 } && made.Where((_, i) => i % 4 == 0).Average(b => b) > 220 && made.Where((_, i) => i % 4 == 2).Max() > 150, "высоты стали картой нормалей");
            SavePicture(blue, 256, 128, (x, y) => Color.FromRgb((byte)(120 + x % 16), (byte)(120 + y % 16), 250), new PngBitmapEncoder());
            var bump = Seamless.BuildingRelief(Picture.Load(blue), Picture.Load(blue), "кирпич_normal.png");
            Check(bump.Pixels.AsSpan().SequenceEqual(Picture.Load(blue).Pixels), "карта нормалей не изменилась");
            await Pressed(tx.Revert, tx.Slots[1]);
            await Settle();

            // Крошечная чёрно-белая картинка, как её сохраняет Paint
            var tiny = Path.Combine(packs, "paint.bmp");
            SavePicture(tiny, 7, 3, (x, y) => x > 3 ? Colors.White : Colors.Black, new BmpBitmapEncoder());
            await tx.ReplaceAsync(tx.Slots[0], tiny);
            await Settle();
            Check(tx.Slots[0].After is { PixelWidth: 512, PixelHeight: 512 }, "крошечная картинка растянута до размера оригинала");
            await tx.ReplaceAsync(tx.Slots[0], big);
            await Settle();

            tx.ModName = "Мои";
            await Answered(Pressed(tx.Save), false);
            Check(tx.HasUnsaved && !File.Exists(Live(color)), "кириллица в имени не принята");
            tx.ModName = TexturesViewModel.DefaultMod;
            await Answered(Pressed(tx.Save), true);
            Check(revealed != null && File.Exists(revealed) && !tx.HasUnsaved, "мод сохранён, пакет показан");
            var saved = Picture.Load(Live(color));
            var small = Picture.Load(Live(low));
            Check(saved.Width == 1024 && small.Width == 64, "размеры на диске");
            Check(Math.Abs(small.Pixels[(32 * 64 + 32) * 4 + 2] - 125) < 6 && Math.Abs(small.Pixels[(32 * 64 + 32) * 4 + 1] - 125) < 6, "Low_ сделана из новой картинки");
            var lit = Picture.Load(Live(glass));
            Check(lit.Pixels[3] == 0 && lit.Pixels[^1] == 255, "прозрачность оригинала сохранена");
            Check(!saved.HasAlpha && Row(TexturesViewModel.DefaultMod).IsOn, "непрозрачная осталась непрозрачной, мод в списке");

            await Pressed(tx.Revert, tx.Slots[0]);
            await Settle();
            Check(tx.Slots[0].State!.Contains("вернётся"), "просьба вернуть оригинал");
            await Answered(Pressed(tx.Save), false);
            Check(!File.Exists(Live(color)) && !File.Exists(Live(low)) && File.Exists(Live(glass)), "вернулась только одна картинка");
            tx.OnlyChanged = true;
            Check(tx.Items!.Cast<ItemRow>().Single().Id == "Hall", "только изменённые");
            tx.OnlyChanged = false;

            var bad = Path.Combine(packs, "плохая.png");
            File.WriteAllText(bad, "мусор");
            await Answered(tx.ReplaceAsync(tx.Slots[0], bad), false);
            Check(!tx.HasUnsaved, "битая картинка не принята");
            model.SelectedTab = 0;
            await Settle();
        }

        static Task Pressed(ICommand command, object? parameter = null)
        {
            command.Execute(parameter);
            return Task.CompletedTask;
        }

        ModRow Row(string name) => model.Mods.Single(m => m.Name == name);

        async Task Press(ICommand command, string mod, bool yes)
        {
            command.Execute(Row(mod));
            await Settle();
            Check(model.HasPrompt, $"нет вопроса про {mod}");
            (yes ? model.Yes : model.No).Execute(null);
            await Settle(); await Settle();
        }

        async Task Answered(Task work, bool yes)
        {
            await Settle();
            Check(model.HasPrompt, "нет вопроса");
            (yes ? model.Yes : model.No).Execute(null);
            await work;
            await Settle();
        }

        string Pack(string name, string? about, params (string Path, int Size)[] files)
        {
            var file = Path.Combine(packs, name + ".SCSPack");
            var bytes = new ModManifest([.. files.Select(f => f.Path)], about).ToBytes();
            ScsPack.Write(file, name, bytes, p => new byte[files.Single(f => f.Path == p).Size]);
            return file;
        }

        Task Shot(string name) => Snap(window, Path.Combine(shots, $"{name}_{theme}.png"));
    }

    /// <summary>Игра из двух зданий с нарисованными картинками. Файлов EA здесь нет.</summary>
    static string FakeGame(string root)
    {
        void Model(string name, params string[] textures) =>
            Put(Path.Combine(root, "Data", "Graphics", "Models", name + ".xac"), "    " + string.Concat(textures.Select(t => (char)t.Length + "\0\0\0" + t)));
        string Texture(string name) => Path.Combine(root, "Data", "Graphics", "Textures", "Buildings", name + ".png");
        string objects = Path.Combine(root, "Data", "XMLDb", "Game", "Objects", "BUILDINGS");
        Put(Path.Combine(root, "Data", "TileMatching.xml"), "<T><Terrain terraintype='1'><MacroTile row='24' column='0' width='8' height='8' /></Terrain></T>");
        foreach (var map in GroundAtlas.Maps)
        {
            SavePicture(Path.Combine(root, GroundAtlas.ColorPath(map)), 2048, 2048, (x, y) => Color.FromRgb((byte)(90 + x / 32 % 8), 110, 60), new PngBitmapEncoder());
            SavePicture(Path.Combine(root, GroundAtlas.BumpPath(map)), 2048, 2048, (x, y) => Color.FromRgb(128, 128, 255), new PngBitmapEncoder());
        }
        var cube = Path.Combine(root, "Data", "Graphics", "Models", "Hall.xac");
        Directory.CreateDirectory(Path.GetDirectoryName(cube)!);
        File.WriteAllBytes(cube, TestModel.Cube(("diffuseTexture", "Wall.dds"), ("emissiveTexture", "Wall_Ems.dds"), ("normalTexture", "Wall_Bump.dds")));
        Model("House", "Wall.dds");
        var van = Path.Combine(root, "Data", "Graphics", "Models", "Vehicles", "SC5V_Van.xac");
        Directory.CreateDirectory(Path.GetDirectoryName(van)!);
        File.WriteAllBytes(van, TestModel.Cube(("diffuseTexture", "SC5V_Van_Green.dds")));
        foreach (var (name, color) in new[] { ("Green", Colors.SeaGreen), ("Red", Colors.Firebrick), ("Red_Dirty", Colors.Maroon) })
            SavePicture(Path.Combine(root, "Data", "Graphics", "Textures", "Vehicles", $"SC5V_Van_{name}.png"), 64, 64, (x, y) => color, new PngBitmapEncoder());
        foreach (var (name, color) in new[] { ("R Straight", Colors.DimGray), ("R Straight_Bump", Color.FromRgb(128, 128, 255)), ("R Curb", Colors.White) })
            SavePicture(Path.Combine(root, "Data", "Graphics", "Textures", "Environment", name + ".png"), name == "R Curb" ? 32 : 64, 64, (x, y) => color, new PngBitmapEncoder());
        foreach (var (name, color) in new[] { ("T", Colors.Peru), ("T_Desert", Colors.Khaki) })
            SavePicture(Path.Combine(root, "Data", "Graphics", "Textures", "Environment", name + ".png"), 64, 64, (x, y) => y < 32 ? color : Colors.DimGray, new PngBitmapEncoder());
        // Асфальт и бетон с белой полосой посередине, на переходе сверху одна и та же земля
        foreach (var (name, shade) in new[] { ("SC5A_Asphalt", (byte)40), ("SC5A_Concrete", (byte)120) })
        {
            Color Road(int x) => x is >= 26 and < 38 ? Color.FromRgb(196, 197, 196) : Color.FromRgb(shade, shade, shade);
            string folder = Path.Combine(root, "Data", "Graphics", "Textures", "Environment");
            SavePicture(Path.Combine(folder, name + " Straight.png"), 64, 64, (x, y) => Road(x), new PngBitmapEncoder());
            SavePicture(Path.Combine(folder, name + " to Country.png"), 64, 64, (x, y) => y < 32 ? Colors.Peru : Road(x), new PngBitmapEncoder());
            Put(Path.Combine(root, "Data", "XMLDb", "Roads", name + ".xml"), $"<Road style='{name}'><Texture type='ENVIRONMENT_DEFAULT' texture='{name} Straight'/><TextureTransition type='ENVIRONMENT_DEFAULT' texture='{name} to Country'/></Road>");
        }
        Put(Path.Combine(root, "Data", "XMLDb", "Roads", "a.xml"), "<Road style='A'><TraitList><Trait name='Sidewalk' height='0.06'/></TraitList><Texture type='ENVIRONMENT_DEFAULT' texture='R Straight'/><Sidewalk type='ENVIRONMENT_DEFAULT' texture='R Curb'/>"
            + "<TextureTransition type='ENVIRONMENT_DEFAULT' texture='T'/><TextureTransition type='ENVIRONMENT_DESERT' texture='T_Desert'/></Road>");
        foreach (var (name, color) in new[] { ("One", Colors.LightSkyBlue), ("Two", Colors.Plum), ("Dark", Colors.MidnightBlue) })
            SavePicture(Path.Combine(root, "Data", "Graphics", "Textures", "Environment", $"SC5S_{name}.png"), 64, 64, (x, y) => color, new PngBitmapEncoder());
        File.WriteAllBytes(Path.Combine(root, "Data", "Graphics", "Models", "SC5_Skybox.xac"), TestModel.Cube());
        Put(Path.Combine(root, "Data", "XMLDb", "Art", "Skies", "a.xml"), "<T><SkySet name='Default'><Sky day='SC5S_One' night='SC5S_Dark'/></SkySet><SkySet name='Fun City'><Sky day='SC5S_Two' night='SC5S_dark'/></SkySet><SkySet name='Unused'><Sky day='SC5S_One' night='SC5S_One'/></SkySet></T>");
        foreach (var (name, clouds) in new[] { ("Default", "0.85"), ("Fun City", "0.4") })
        {
            Put(Path.Combine(root, "Data", "XMLDb", "Art", "LightingSets", name + ".xml"), $"<T><LightingSet ID='{name}'><Color time='0' cloudAlpha='0'><SkyLow r='0.1' g='0.1' b='0.3'/><SkyMid r='0.1' g='0.1' b='0.2'/><SkyHigh r='0' g='0' b='0.1'/></Color>"
                + $"<Color time='7' cloudAlpha='{clouds}'><SkyLow r='0.5' g='0.7' b='0.9'/><SkyMid r='0.3' g='0.5' b='0.8'/><SkyHigh r='0.2' g='0.4' b='0.6'/></Color><Color time='21' cloudAlpha='0.1'><SkyLow r='1.1' g='0.6' b='0.3'/><SkyMid r='0.6' g='0.3' b='0.4'/><SkyHigh r='0.2' g='0.1' b='0.3'/></Color></LightingSet></T>");
            Put(Path.Combine(root, "Data", "XMLDb", "Game", "Profiles", name + ".xml"), $"<Profile name='{name}' lighting='{name}' sky='{name.ToLowerInvariant()}'/>");
        }
        Put(Path.Combine(objects, "hall.xml"), "<Building ID='Hall'><Model>Hall</Model><portrait>Face</portrait></Building>");
        Put(Path.Combine(objects, "house.xml"), "<Building ID='House'><Model>House</Model></Building>");
        Put(Path.Combine(root, "Localization", "Russian", "ObjectText", "BuildingText.xml"),
            "<T><Building id='Hall'><Name>Ратуша</Name></Building><Building id='House'><Name>Дом</Name></Building></T>");
        SavePicture(Texture("Face"), 64, 64, (x, y) => Colors.SteelBlue, new PngBitmapEncoder());
        SavePicture(Texture("Wall"), 512, 512, (x, y) => (x / 64 + y / 32) % 2 == 0 ? Colors.Firebrick : Colors.Tan, new PngBitmapEncoder());
        SavePicture(Texture("Low_Wall"), 64, 64, (x, y) => Colors.Firebrick, new PngBitmapEncoder());
        SavePicture(Texture("Wall_Bump"), 256, 128, (x, y) => Color.FromRgb(128, 128, 255), new PngBitmapEncoder());
        SavePicture(Texture("Wall_Ems"), 256, 256, (x, y) => Color.FromArgb((byte)(y < 128 ? 0 : 255), 250, 220, 90), new PngBitmapEncoder());
        return root;
    }

    static void SavePicture(string file, int width, int height, Func<int, int, Color> color, BitmapEncoder encoder)
    {
        var pixels = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            var c = color(i % width, i / width);
            (pixels[i * 4], pixels[i * 4 + 1], pixels[i * 4 + 2], pixels[i * 4 + 3]) = (c.B, c.G, c.R, c.A);
        }
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4)));
        using var s = File.Create(file);
        encoder.Save(s);
    }

    static void Put(string path, string text)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    /// <summary>Ждёт, пока окно и фоновая работа успокоятся.</summary>
    static async Task Settle()
    {
        await Task.Delay(250);
        // Под нагрузкой операция идёт дольше, после неё список ещё перечитывается
        while (Application.Current.Windows.OfType<MainWindow>().Any(w => w.DataContext is MainViewModel { IsBusy: true })) await Task.Delay(200);
        await Dispatcher.CurrentDispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
    }

    static void Check(bool ok, string what)
    {
        Console.WriteLine((ok ? "ok    " : "FAIL  ") + what);
        if (!ok) _failed++;
    }
}
