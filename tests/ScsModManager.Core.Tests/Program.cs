using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using ScsModManager.Core;

// Свой маленький прогон вместо тестовой библиотеки: ничего не надо скачивать.
// Все тесты работают в новых временных папках, настоящую игру и ProgramData не трогают.
Console.OutputEncoding = Encoding.UTF8;
var tests = typeof(Tests).GetMethods().Where(m => m.DeclaringType == typeof(Tests) && m.IsStatic && m.GetParameters().Length == 0).ToList();
int failed = 0, skipped = 0;
Parallel.ForEach(tests, t =>
{
    string line;
    try { t.Invoke(null, null); line = $"ok    {t.Name}"; }
    catch (System.Reflection.TargetInvocationException e) when (e.InnerException is Skip s) { Interlocked.Increment(ref skipped); line = $"SKIP  {t.Name}: {s.Message}"; }
    catch (System.Reflection.TargetInvocationException e) { Interlocked.Increment(ref failed); line = $"FAIL  {t.Name}: {e.InnerException}"; }
    lock (tests) Console.WriteLine(line);
});
Console.WriteLine($"Всего {tests.Count}, упало {failed}, пропущено {skipped}");
return failed == 0 ? 0 : 1;

sealed class Skip(string why) : Exception(why);

/// <summary>Временная копия мира: папка модов и хранилище менеджера, в пути кириллица и ™.</summary>
sealed class World : IDisposable
{
    public readonly string Dir = Path.Combine(Path.GetTempPath(), "scsmm-tests", Guid.NewGuid().ToString("N"), "Город с характером™");
    public string Mods => Path.Combine(Dir, "SimCity Societies");
    public string Store => Path.Combine(Dir, "store");
    public bool Running;
    public ModLibrary Library => new(Mods, Store, () => Running);

    public World() => Directory.CreateDirectory(Path.Combine(Mods, "Import"));

    public string Pack(string mod, params (string Path, string Text)[] files)
    {
        var file = Path.Combine(Dir, $"{mod}-{Guid.NewGuid():N}.SCSPack");
        var map = files.ToDictionary(f => ModPath.Normalize(f.Path), f => Encoding.UTF8.GetBytes(f.Text), StringComparer.OrdinalIgnoreCase);
        ScsPack.Write(file, mod, new ModManifest([.. files.Select(f => f.Path)], null).ToBytes(), p => map[p]);
        return file;
    }

    public void Put(string path, string text)
    {
        path = Path.Combine(Mods, path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
    }

    public string Text(string path) => File.ReadAllText(Path.Combine(Mods, path));
    public bool Has(string path) => File.Exists(Path.Combine(Mods, path));

    /// <summary>Все папки и файлы с хешем и временем изменения.</summary>
    public string Snapshot() => string.Join('\n', Directory.EnumerateFileSystemEntries(Mods, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(p => File.Exists(p) ? $"{p} {Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(p)))} {File.GetLastWriteTimeUtc(p).Ticks}" : p));

    public void Dispose() => Directory.Delete(Path.GetDirectoryName(Dir)!, true);
}

static class Tests
{
    const string A = @"Data\Graphics\a.png", B = @"DataXP1\XMLDb\b.xml", C = @"Localization\Russian\c.xml";

    static void Check(bool ok, string what) { if (!ok) throw new Exception(what); }
    static void Equal<T>(T want, T got) { if (!Equals(want, got)) throw new Exception($"ждали «{want}», вышло «{got}»"); }
    static T Throws<T>(Action a) where T : Exception
    {
        try { a(); }
        catch (T e) { return e; }
        throw new Exception($"не было {typeof(T).Name}");
    }
    static string Project()
    {
        for (var d = AppContext.BaseDirectory; d != null; d = Path.GetDirectoryName(d))
            if (File.Exists(Path.Combine(d, "ScsModManager.slnx"))) return d;
        throw new Skip("папка проекта не найдена");
    }

    public static void Paths_are_normalized()
    {
        Equal(@"Data\x\y.png", ModPath.Normalize(@"\data/x\y.png"));
        Equal(@"DataXP1\y.xml", ModPath.Normalize(@"DATAXP1\y.xml"));
        Equal(@"Height Maps\m.tga", ModPath.Normalize(@"Height Maps\m.tga"));
    }

    public static void Model_is_read()
    {
        var m = XacModel.Parse(TestModel.Cube(("diffuseTexture", "Wall.dds"), ("emissiveTexture", @"c:\art\Wall_Ems.dds")));
        var p = m.Parts.Single();
        Check(p.Positions.Length == 24 && p.Indices.Length == 36 && p.Uv2 != null, "размеры куба");
        Equal(0f, p.Positions.Min(v => v.Y));
        Equal(2f, p.Positions.Max(v => v.Y));
        var material = m.Materials[p.Material];
        Equal("Blinn.fx", material.Effect);
        Check(material.Textures[TextureKind.Color] == "Wall" && material.Textures[TextureKind.Emissive] == "Wall_Ems", "картинки");
    }

    public static void Damaged_models_are_rejected()
    {
        var good = TestModel.Cube(("diffuseTexture", "Wall.dds"));
        Throws<ModException>(() => XacModel.Parse([]));
        Throws<ModException>(() => XacModel.Parse("не модель"u8.ToArray()));
        var random = new Random(1);
        for (int i = 0; i < 3000; i++)
        {
            var bad = good[..random.Next(8, good.Length + 1)];
            for (int k = 0; k < 4; k++) bad[random.Next(8, Math.Max(9, bad.Length)) % bad.Length] = (byte)random.Next(256);
            try { XacModel.Parse(bad); } catch (ModException) { } // любое другое исключение уронит тест
        }
    }

    public static void Every_building_model_of_the_game_is_read()
    {
        var game = GameInstall.Find().FirstOrDefault() ?? throw new Skip("игра не найдена");
        var catalog = TextureCatalog.Load(game.Root);
        var paths = catalog.Items.Where(b => b.Section == GameSection.Buildings).Select(b => b.ModelPath ?? throw new Exception(b.Id + ": нет модели")).Distinct().ToList();
        Check(paths.Count > 600, "моделей " + paths.Count);
        foreach (var p in paths) Check(XacModel.Parse(File.ReadAllBytes(catalog.FullPath(p))).Parts.Count > 0, p);
    }

    public static void Vehicles_props_bridges_and_roads_are_listed()
    {
        using var w = new World();
        void Model(string path, params string[] textures) => w.Put($@"Data\Graphics\Models\{path}.xac", "    " + string.Concat(textures.Select(t => (char)t.Length + "\0\0\0" + t)));
        void Texture(string folder, params string[] names) { foreach (var n in names) w.Put($@"Data\Graphics\Textures\{folder}\{n}.png", ""); }
        Texture("", "white", "SC5BR_Arch", "SC5_water_blue");
        Texture("Vehicles", "SC5V_Van_Red", "SC5V_Van_Red_Dirty", "SC5V_Van_Blue", "SC5V_Van_Bump", "SC5V_Van2_Red", "SC5V_Limo", "SC5V_Limo_Dirty");
        Texture("Props", "SC5PR_Sheet"); Texture("Clothing", "skin_am_1");
        Texture("Environment", "R Straight", "R Straight_Bump", "R Curb", "T", "T_Desert", "T_B", "Dug");
        Model(@"Vehicles\SC5V_Van", "white.dds", "SC5V_Van_Red.dds", "SC5V_Van_Bump.dds"); Model(@"Vehicles\SC5V_Limo", "SC5V_Limo.dds");
        Model(@"Vehicles\SC5PF_Rider", "skin_am_1.dds", "SC5V_Van_Blue.dds"); Model(@"Props\SC5PR_Bench_1", "SC5PR_Sheet.dds"); Model(@"Props\SC5PR_Nothing", "white.dds");
        Model(@"Transportation\SC5BR_Arch", "SC5BR_Arch.dds", "SC5_water_blue.dds"); Model(@"Props\Used", "SC5PR_Sheet.dds");
        w.Put(@"Data\XMLDb\Game\Objects\BUILDINGS\b.xml", "<Building ID='B'><Model>Used</Model></Building>");
        w.Put(@"Data\XMLDb\Roads\t.xml", "<Roads><Road style='TemplateStreet'><TraitList><Trait name='Construction_Texture' texture='Dug'/></TraitList></Road></Roads>");
        const string road = "<Road style='{0}'><Texture type='ENVIRONMENT_DEFAULT' texture='R Straight'/><Sidewalk type='ENVIRONMENT_DEFAULT' texture='R Curb'/></Road>";
        w.Put(@"Data\XMLDb\Roads\a.xml", string.Format(road, "A")); w.Put(@"Data\XMLDb\Roads\b.xml", string.Format(road, "B"));
        w.Put(@"DataXP1\XMLDb\Roads\a.xml", "<Road style='A' override='true'><TextureTransition type='ENVIRONMENT_XP1_DEFAULT' texture='T' bump_map='T_B'/><TextureTransition type='ENVIRONMENT_XP1_DESERT' texture='T_Desert'/></Road>");

        var c = TextureCatalog.Load(w.Mods);
        string List(GameSection s) => string.Join("; ", c.Items.Where(i => i.Section == s).Select(i => i.Name + ": " + string.Join(",", i.Textures.Select(t => t.Name))));
        Equal("Limo: SC5V_Limo,SC5V_Limo_Dirty; Van: SC5V_Van_Blue,SC5V_Van_Red,SC5V_Van_Red_Dirty,SC5V_Van_Bump", List(GameSection.Vehicles));
        Equal("Blue,Red,Red_Dirty,", string.Join(",", c.Items.Single(i => i.Name == "Van").Textures.Select(t => t.Paint)));
        Equal("Bench 1: SC5PR_Sheet", List(GameSection.Props));
        Equal("Arch: SC5BR_Arch", List(GameSection.Bridges));
        Equal("Rider: SC5V_Van_Blue,skin_am_1", List(GameSection.People));
        var r = c.Items.Single(i => i.Section == GameSection.Roads);
        Equal("A, B", r.Name);
        string Climate(string name) => string.Join(" ", r.RoadIn(name).Select(p => p.Piece + "=" + string.Join("+", p.Textures.Select(t => t.Name))));
        Equal("Straight=R Straight+R Straight_Bump Transition=T+T_B Curb=R Curb Construction=Dug", Climate("ALPINE"));
        Check(Climate("DESERT").Contains("Transition=T_Desert "), "климат");
        Equal(2, c.UsersOf(c.Items.Single(i => i.Name == "Bench 1").Textures[0]).Count);
    }

    public static void Dangerous_paths_are_rejected()
    {
        foreach (var p in new[] { "", "Data", @"..\x", @"Data\..\..\x.dll", @"C:\Windows\x", @"Data\C:x", @"\\server\share\x", @"Import\x.xml",
            @"Data\.\x", @"Data\\x", @"Data\x. ", @"Data\x.", @"Data\NUL.png", @"Data\com1", @"Data\a:b", "Data\\a\0b", @"\IMPORT/Disabled\x" })
            Throws<ModException>(() => ModPath.Normalize(p));
    }

    public static void Manifest_rejects_dtd_and_garbage()
    {
        Throws<ModException>(() => ModManifest.Parse("<!DOCTYPE a [<!ENTITY x 'y'>]><Package/>"u8.ToArray()));
        Throws<ModException>(() => ModManifest.Parse("не xml"u8.ToArray()));
        Throws<ModException>(() => ModManifest.Parse("<Other/>"u8.ToArray()));
    }

    public static void Manifest_round_trip()
    {
        var m = ModManifest.Parse(new ModManifest([A, B], "Описание & ещё").ToBytes());
        Check(m.Files.SequenceEqual([A, B]), "файлы");
        Equal("Описание & ещё", m.Description);
    }

    static Dictionary<string, byte[]?> Changes(params (string Path, string? Text)[] files) =>
        files.ToDictionary(f => f.Path, f => f.Text == null ? null : Encoding.UTF8.GetBytes(f.Text));

    static string[] StoredFiles(World w) => Directory.GetFiles(Path.Combine(w.Store, "packs"));

    public static void Own_mod_is_created_changed_and_emptied()
    {
        using var w = new World();
        w.Put(@"Data\Graphics\land.png", "земля");
        var before = w.Snapshot();
        w.Library.SaveOwn("Own", Changes((A, "1"), (B, "2")));
        Equal(ModState.Enabled, w.Library.List().Single().State);
        w.Library.SaveOwn("Own", Changes((A, "новое"), (B, null), (C, "3")));
        Equal("новое", w.Text(A));
        Check(!w.Has(B) && w.Text(C) == "3", "файлы второй версии");
        Equal(1, StoredFiles(w).Length);
        var pack = ScsPack.Open(StoredFiles(w)[0]);
        Check(pack.Files.Count == 2 && pack.Files.All(f => File.ReadAllBytes(Path.Combine(w.Mods, f.Path)).AsSpan().SequenceEqual(pack.Read(f))), "пакет равен моду");
        Check(w.Library.SaveOwn("Own", Changes((A, null), (C, null))) == null, "пустой мод");
        Equal(0, w.Library.List().Count);
        Equal(string.Join('\n', before.Split('\n').Select(l => l.Split(' ')[0])), string.Join('\n', w.Snapshot().Split('\n').Select(l => l.Split(' ')[0])));
        Equal("земля", w.Text(@"Data\Graphics\land.png"));
    }

    public static void Saving_a_disabled_own_mod_enables_it()
    {
        using var w = new World();
        w.Library.SaveOwn("Own", Changes((A, "1")));
        w.Library.Disable("Own");
        w.Library.SaveOwn("own", Changes((B, "2")));
        var m = w.Library.List().Single();
        Check(m.State == ModState.Enabled && m.Files.Count == 2 && w.Text(A) == "1" && w.Text(B) == "2", "оба файла на месте");
        Check(!Directory.Exists(Path.Combine(w.Mods, "Import", "Disabled")), "выключенных копий нет");
    }

    public static void Own_mod_conflict_changes_nothing()
    {
        using var w = new World();
        w.Library.Install(w.Pack("Чужой", (B, "чужое")));
        w.Library.SaveOwn("Own", Changes((A, "1")));
        var before = w.Snapshot();
        var e = Throws<ModConflictException>(() => w.Library.SaveOwn("Own", Changes((A, "2"), (B, "моё"))));
        Equal("Чужой", e.Conflicts.Single().Owner);
        Equal(before, w.Snapshot());
        Equal(2, StoredFiles(w).Length);
        Throws<ModException>(() => w.Library.SaveOwn("Чужой", Changes((A, "2"))));
        w.Running = true;
        Throws<ModException>(() => w.Library.SaveOwn("Own", Changes((A, "2"))));
        Equal(before, w.Snapshot());
    }

    public static void Loose_files_become_a_mod_and_go_to_the_store()
    {
        using var w = new World();
        w.Put(A, "земля"); w.Put(B, "ещё");
        w.Library.Adopt("Old", [A, B]);
        Equal(0, w.Library.FindLooseFiles().Count);
        Equal("земля", w.Text(A));
        var pack = w.Library.Remove("Old");
        Check(!w.Has(A) && !w.Has(B), "файлы убраны");
        w.Library.Install(pack);
        Check(w.Text(A) == "земля" && w.Text(B) == "ещё", "вернулись из хранилища");
        Throws<ModException>(() => w.Library.Adopt("Other", [A]));
    }

    /// <summary>Копия игры: оба exe и четыре шейдера. Берётся из настоящей папки, она только читается.</summary>
    static string GameCopy(World w)
    {
        var game = GameInstall.Find().FirstOrDefault(g => g.HasDestinations) ?? throw new Skip("игра не найдена");
        var root = Path.Combine(w.Dir, "game");
        foreach (var f in new[] { GameInstall.BaseExe, GameInstall.DestinationsExe, "Terrain.fx", "TerrainA.fx", "BlinnUnderWater.fx", "BlinnUnderWaterA.fx" })
        {
            var path = f.EndsWith(".fx") ? Path.Combine("Data", "Graphics", "DXEffects", f) : f;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(root, path))!);
            File.Copy(Path.Combine(game.Root, path), Path.Combine(root, path));
        }
        if (GameTweaks.Read(root) is not { Detail: GroundDetail.Game, Look: null }) w.Library.ChangeGame(GameTweaks.Plan(root, GroundDetail.Game, null));
        return root;
    }

    static string Hashes(string dir) => string.Join('\n', Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal)
        .Select(f => f[dir.Length..] + " " + Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(f)))));

    public static void Game_tweaks_match_the_tested_files_and_roll_back()
    {
        using var w = new World();
        var root = GameCopy(w);
        var before = Hashes(root);
        w.Library.ChangeGame(GameTweaks.Plan(root, GroundDetail.Full, ShaderLook.Normal));
        Equal(new TweakState(GroundDetail.Full, ShaderLook.Normal, null), GameTweaks.Read(root));
        // Файлы, проверенные в игре до появления менеджера. В репозитории их нет, тогда сверка пропускается
        var tested = Path.Combine(Project(), "backups", "game_folder_2026-12-27", "patched");
        if (Directory.Exists(tested))
            foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                Check(File.ReadAllBytes(f).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(tested, Path.GetFileName(f)))), $"{Path.GetFileName(f)} отличается от проверенного в игре");
        w.Library.ChangeGame(GameTweaks.Plan(root, GroundDetail.Extra, ShaderLook.Strong));
        Equal(new TweakState(GroundDetail.Extra, ShaderLook.Strong, null), GameTweaks.Read(root));
        Equal(0, GameTweaks.Plan(root, GroundDetail.Extra, ShaderLook.Strong).Count);
        w.Library.ChangeGame(GameTweaks.Plan(root, GroundDetail.Game, null));
        Equal(before, Hashes(root));
    }

    public static void Unknown_game_files_are_left_alone()
    {
        using var w = new World();
        var root = GameCopy(w);
        var exe = Path.Combine(root, GameInstall.DestinationsExe);
        var bytes = File.ReadAllBytes(exe);
        bytes[0x3F6A74 - 1] ^= 1;
        File.WriteAllBytes(exe, bytes);
        File.AppendAllText(Path.Combine(root, "Data", "Graphics", "DXEffects", "Terrain.fx"), "чужое");
        var before = Hashes(root);
        var state = GameTweaks.Read(root);
        Check(state.Detail == GroundDetail.Unknown && state.Problem!.Contains("Terrain.fx") && state.Problem.Contains("SCSDestinations"), state.Problem ?? "нет причины");
        Throws<ModException>(() => GameTweaks.Plan(root, GroundDetail.Full, null));
        Equal(before, Hashes(root));
    }

    public static void Spare_copies_can_be_erased()
    {
        using var w = new World();
        Dictionary<string, byte[]?> Put(string text) => new() { [A] = Encoding.UTF8.GetBytes(text) };
        w.Library.SaveOwn("One", Put("1"));
        w.Library.Remove("One");
        w.Library.SaveOwn("One", Put("2"));
        w.Library.Remove("One");
        Equal(2, w.Library.FindSpareCopies().Count);
        var now = w.Library.SaveOwn("One", Put("3"))!;
        File.SetLastWriteTimeUtc(now, DateTime.UtcNow.AddMinutes(1));
        var spare = w.Library.FindSpareCopies().Select(s => s.File).ToList();
        Check(spare.Count == 2 && !spare.Contains(now), "копия установленного мода не лишняя");
        w.Library.DeleteStored(spare);
        Equal(now, w.Library.ListStored().Single().File);
        Equal("3", w.Text(A));
        var outside = Path.Combine(w.Dir, "чужой.SCSPack");
        File.WriteAllText(outside, "x");
        Throws<ModException>(() => w.Library.DeleteStored([now, outside]));
        Check(File.Exists(outside) && File.Exists(now), "отказ ничего не стёр");
    }

    public static void Every_text_has_an_english_version()
    {
        var src = Path.Combine(Project(), "src");
        var english = File.ReadAllText(Path.Combine(src, "ScsModManager.Core", "English.cs"));
        var keys = new HashSet<string>();
        foreach (var f in Directory.EnumerateFiles(src, "*.*", SearchOption.AllDirectories).Where(f => !f.Contains(@"\obj\") && !f.Contains(@"\bin\") && Path.GetFileName(f) != "English.cs"))
        {
            if (!f.EndsWith(".cs") && !f.EndsWith(".xaml")) continue;
            var text = File.ReadAllText(f);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"\{local:T '([^']*)'\}")) keys.Add(m.Groups[1].Value);
            if (f.EndsWith(".xaml"))
                foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(System.Text.RegularExpressions.Regex.Replace(text, @"\{local:T '[^']*'\}|<!--.*?-->", ""), "[а-яёА-ЯЁ]+"))
                    Check(m.Value is "Русский" or "Язык", $"{Path.GetFileName(f)}: текст без перевода «{m.Value}»");
            foreach (var call in new[] { "L.T(\"", "L.F($\"" })
                for (int at = text.IndexOf(call); at >= 0; at = text.IndexOf(call, at + 1)) keys.Add(Template(text, at + call.Length, call[2] == 'F'));
        }
        var missing = keys.Where(k => !english.Contains($"[\"{k}\"]")).ToList();
        Check(keys.Count > 200 && missing.Count == 0, $"ключей {keys.Count}, без перевода: {string.Join(" | ", missing)}");
        foreach (var (ru, en) in English.Words)
            for (int i = 0; i < 4; i++) Check(ru.Contains($"{{{i}") == en.Contains($"{{{i}"), $"подстановки не совпали: {ru}");

        // Строка до закрывающей кавычки, вставки {…} заменены номерами, как в FormattableString
        static string Template(string t, int i, bool holes)
        {
            var key = new StringBuilder();
            for (int n = 0; t[i] != '"'; i++)
            {
                if (t[i] == '\\') key.Append(t[i++]);
                else if (holes && t[i] == '{')
                {
                    int depth = 0, format = -1;
                    bool quoted = false;
                    for (i++; quoted || depth > 0 || t[i] != '}'; i++)
                    {
                        if (t[i] == '"') quoted = !quoted;
                        else if (quoted) continue;
                        else if (t[i] is '(' or '[' or '{') depth++;
                        else if (t[i] is ')' or ']' or '}') depth--;
                        else if (t[i] == ':' && depth == 0) format = i;
                    }
                    key.Append('{').Append(n++).Append(format < 0 ? "" : t[format..i]).Append('}');
                    continue;
                }
                key.Append(t[i]);
            }
            return key.ToString();
        }
    }

    public static void Texture_names_are_read_from_a_model()
    {
        var m = new MemoryStream();
        void Str(string s) { m.Write(BitConverter.GetBytes(s.Length)); m.Write(Encoding.ASCII.GetBytes(s)); }
        Str(@"C:\ART\House.max"); Str("House.DDS"); m.Write([1, 2, 3]); Str("House_Bump.dds"); Str("house.dds"); Str(@"C:\ART\Roof.tga");
        m.Write(Encoding.ASCII.GetBytes("....без длины.png"));
        Check(TextureCatalog.TextureNames(m.ToArray()).SequenceEqual(["House", "House_Bump", "Roof"]), string.Join(",", TextureCatalog.TextureNames(m.ToArray())));
        Equal(0, TextureCatalog.TextureNames([]).Count);
    }

    public static void Catalog_joins_base_game_and_expansion()
    {
        using var w = new World();
        void Model(string name, string texture) => w.Put($@"Data\Graphics\Models\{name}.xac", "    " + (char)texture.Length + "\0\0\0" + texture);
        Model("M1", "Wall.dds"); Model("M1_LOD", "Wall_Ems.dds"); Model("M2", "WALL.DDS");
        foreach (var t in new[] { "Wall", "Low_Wall", "Wall_Ems", "Wall_Dark", "P1" }) w.Put($@"Data\Graphics\Textures\Buildings\{t}.png", "");
        w.Put(@"Data\XMLDb\Game\Objects\BUILDINGS\one.xml", "<Building ID='One'><portrait>p1</portrait><Model>M1</Model></Building>");
        w.Put(@"DataXP1\XMLDb\Game\Objects\BUILDINGS\one.xml", "  <?xml version='1.0'?><Building ID='one'><Type>Home</Type></Building>");
        w.Put(@"DataXP1\XMLDb\Game\Objects\BUILDINGS\two.xml", "<Building ID='Two'><Model>m2</Model></Building>");
        w.Put(@"Data\XMLDb\Game\Objects\BUILDINGS\bad.xml", "<Building");
        w.Put(@"Data\XMLDb\Game\Cultural Graphics Effects\d.xml", "<S><GraphicSet name='x'><Building name='Two' texture='Wall_Dark'/></GraphicSet></S>");
        w.Put(@"Localization\Russian\ObjectText\BuildingText.xml", "<T><Building id='One'><Name>Дом</Name></Building></T>");
        var c = TextureCatalog.Load(w.Mods);
        var one = c.Items.Single(b => b.Name == "Дом");
        Check(one.Portrait != null && one.Textures.Select(t => t.Name).SequenceEqual(["Wall", "Wall_Ems"]), "картинки первого");
        Equal(@"Data\Graphics\Textures\Buildings\Low_Wall.png", one.Textures[0].LowPath);
        Check(c.Items.Single(b => b.Id == "Two").Textures.Select(t => t.Name).SequenceEqual(["Wall", "Wall_Dark"]), "картинки второго");
        Equal(2, c.UsersOf(one.Textures[0]).Count);
        Equal(1, c.Problems.Count);
    }

    public static void Pack_round_trip()
    {
        using var w = new World();
        var pack = ScsPack.Open(w.Pack("Мод™", (A, "aaa"), (B, ""), (C, new string('я', 100000))));
        Equal("Мод™", pack.ModName);
        Check(pack.TailMatches, "хвост");
        Equal("aaa", Encoding.UTF8.GetString(pack.Read(pack.Files[0])));
        Equal(0, pack.Read(pack.Files[1]).Length);
        Equal(new string('я', 100000), Encoding.UTF8.GetString(pack.Read(pack.Files[2])));
    }

    public static void Damaged_packs_are_rejected_without_changes()
    {
        using var w = new World();
        var good = File.ReadAllBytes(w.Pack("M", (A, "some text here"), (B, "other")));
        var before = w.Snapshot();
        var bad = Path.Combine(w.Dir, "bad.SCSPack");
        int rejected = 0;
        for (int cut = 0; cut < good.Length - 4; cut += 7)
        {
            File.WriteAllBytes(bad, good[..cut]);
            Throws<ModException>(() => w.Library.Install(bad));
            rejected++;
        }
        foreach (int at in new[] { 0, 4, 8, 12 })
        {
            var b = (byte[])good.Clone();
            b[at] ^= 0x7F;
            File.WriteAllBytes(bad, b);
            Throws<ModException>(() => w.Library.Install(bad));
        }
        // порча сжатых данных последнего файла ловится контрольной суммой
        var c = (byte[])good.Clone();
        c[^6] ^= 0x55;
        File.WriteAllBytes(bad, c);
        Throws<ModException>(() => w.Library.Install(bad));
        Check(rejected > 10, "мало проверок");
        Equal(before, w.Snapshot());
    }

    public static void Pack_made_by_the_game_reads_and_repacks()
    {
        var dir = Path.Combine(Project(), "experiments", "packs");
        var file = Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.SCSPack").FirstOrDefault() : null;
        if (file == null) throw new Skip("нет пакета, собранного игрой");
        var pack = ScsPack.Open(file);
        Check(pack.TailMatches, "формула хвоста не сошлась с пакетом игры");
        using var w = new World();
        var copy = Path.Combine(w.Dir, "copy.SCSPack");
        var map = pack.Files.ToDictionary(f => f.Path);
        ScsPack.Write(copy, pack.ModName, pack.ManifestBytes, p => pack.Read(map[p]));
        var again = ScsPack.Open(copy);
        Check(again.ManifestBytes.SequenceEqual(pack.ManifestBytes), "список");
        Equal(pack.Files.Count, again.Files.Count);
        for (int i = 0; i < pack.Files.Count; i++)
        {
            Equal(pack.Files[i].Path, again.Files[i].Path);
            Check(pack.Read(pack.Files[i]).SequenceEqual(again.Read(again.Files[i])), pack.Files[i].Path);
        }
    }

    public static void Old_community_lists_are_readable()
    {
        var file = Path.Combine(Project(), "SCS-LOST-COMMUNITY-MEDIA.zip");
        if (!File.Exists(file)) throw new Skip("нет архива списков");
        using var zip = ZipFile.OpenRead(file);
        var bad = new List<string>();
        int read = 0;
        foreach (var e in zip.Entries.Where(e => e.Length > 0 && e.Name.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
        {
            var s = new MemoryStream();
            using (var z = e.Open()) z.CopyTo(s);
            try { ModManifest.Parse(s.ToArray()); read++; }
            catch (ModException x) { bad.Add($"{e.Name}: {x.Message}"); }
        }
        Check(bad.Count == 0 && read > 300, $"прочитано {read}, не прочитано {bad.Count}: {string.Join("; ", bad.Take(5))}");
    }

    public static void Install_then_remove_restores_everything()
    {
        using var w = new World();
        w.Put(@"Data\Graphics\чужой.png", "не трогать");
        var before = w.Snapshot();
        var m = w.Library.Install(w.Pack("M", (A, "a"), (B, "b"), (C, "c")));
        Equal(ModState.Enabled, m.State);
        Equal("b", w.Text(B));
        Check(w.Library.FindLooseFiles().SequenceEqual([@"Data\Graphics\чужой.png"]), "чужие файлы");
        w.Library.Remove("M");
        Equal(before, w.Snapshot());
        Equal(0, w.Library.List().Count);
        Equal("M", w.Library.Install(w.Library.PackOf("M")).Name); // копия пакета осталась
    }

    public static void Disable_uses_the_games_layout_and_enable_restores()
    {
        using var w = new World();
        w.Library.Install(w.Pack("M", (A, "a"), (C, "c")));
        var before = w.Snapshot();
        Equal(ModState.Disabled, w.Library.Disable("m").State);
        Check(!w.Has(A) && w.Has(@"Import\Disabled\" + A) && w.Has(@"Import\Disabled\M.xml"), "раскладка");
        Equal("", w.Text(@"Import\M.xml"));
        Throws<ModException>(() => w.Library.Disable("M"));
        Equal(ModState.Enabled, w.Library.Enable("M").State);
        var after = string.Join('\n', w.Snapshot().Split('\n').Where(l => !l.Contains("Disabled")));
        Equal(before, after); // игра тоже оставляет пустые папки Disabled
    }

    public static void Removing_a_disabled_mod_cleans_up()
    {
        using var w = new World();
        var before = w.Snapshot();
        w.Library.Install(w.Pack("M", (A, "a")));
        w.Library.Disable("M");
        w.Library.Remove("M");
        Equal(0, Directory.EnumerateFiles(w.Mods, "*", SearchOption.AllDirectories).Count());
    }

    public static void Different_content_is_a_conflict()
    {
        using var w = new World();
        w.Library.Install(w.Pack("M", (A, "a"), (B, "b")));
        var before = w.Snapshot();
        var e = Throws<ModConflictException>(() => w.Library.Install(w.Pack("N", (C, "c"), (A.ToUpperInvariant().Replace("DATA", "Data"), "другое"))));
        Equal("M", e.Conflicts.Single().Owner);
        Equal(before, w.Snapshot());
    }

    public static void Files_outside_mods_are_never_overwritten()
    {
        using var w = new World();
        w.Put(A, "a");
        var e = Throws<ModConflictException>(() => w.Library.Install(w.Pack("M", (A, "a"))));
        Equal(null, e.Conflicts.Single().Owner);
        Equal("a", w.Text(A));
    }

    public static void Shared_identical_file_survives_until_last_owner_leaves()
    {
        using var w = new World();
        w.Library.Install(w.Pack("M", (A, "общий"), (B, "b")));
        w.Library.Install(w.Pack("N", (A, "общий"), (C, "c")));
        w.Library.Disable("M");
        Check(w.Has(A) && w.Has(@"Import\Disabled\" + A), "файл нужен N");
        w.Library.Disable("N");
        Check(!w.Has(A), "больше не нужен");
        w.Library.Enable("M");
        Check(w.Has(A) && w.Has(@"Import\Disabled\" + A), "копия нужна выключенному N");
        w.Library.Remove("N");
        Check(w.Has(A) && !w.Has(@"Import\Disabled\" + A), "остался только M");
        w.Library.Remove("M");
        Check(!w.Has(A), "ушёл последний");
    }

    public static void Enable_refuses_when_place_is_taken()
    {
        using var w = new World();
        w.Library.Install(w.Pack("M", (A, "a")));
        w.Library.Disable("M");
        w.Library.Install(w.Pack("N", (A, "n")));
        var before = w.Snapshot();
        Throws<ModConflictException>(() => w.Library.Enable("M"));
        Equal(before, w.Snapshot());
    }

    public static void Mod_installed_by_the_game_is_archived_before_removal()
    {
        using var w = new World();
        w.Put(A, "a");
        w.Put(@"Import\G.xml", $"<Package><FileAdd name=\"\\{A}\"/><FileAdd name=\"{B}\"/></Package>"); // B потерян
        Equal(1, w.Library.List().Single().Missing.Count);
        var pack = ScsPack.Open(w.Library.Remove("G"));
        Equal(A, pack.Files.Single().Path);
        Check(!w.Has(A), "удалён");
    }

    public static void Edited_files_are_kept_in_a_second_pack()
    {
        using var w = new World();
        w.Library.Install(w.Pack("M", (A, "a")));
        w.Put(A, "правка");
        var pack = ScsPack.Open(w.Library.Remove("M"));
        Equal("правка", Encoding.UTF8.GetString(pack.Read(pack.Files[0])));
        Equal("a", Encoding.UTF8.GetString(ScsPack.Open(w.Library.PackOf("M")) is var o ? o.Read(o.Files[0]) : []));
    }

    public static void Reinstalling_does_not_multiply_stored_packs()
    {
        using var w = new World();
        w.Library.Install(w.Pack("M", (A, "a")));
        w.Library.Remove("M");
        var second = w.Pack("M", (A, "новая версия"));
        w.Library.Install(second);
        w.Library.Remove("M");
        w.Library.Install(second);
        w.Library.Remove("M");
        Equal(2, w.Library.ListStored().Count);
        w.Library.Install(w.Library.ListStored()[1].File);
        w.Library.Remove("M");
        Equal(2, w.Library.ListStored().Count);
    }

    public static void Failure_in_the_middle_rolls_back()
    {
        using var w = new World();
        w.Library.Install(w.Pack("M", (A, "a"), (B, "b"), (C, "c")));
        var before = w.Snapshot();
        using (File.Open(Path.Combine(w.Mods, C), FileMode.Open, FileAccess.Read, FileShare.Read)) // C нельзя перенести
        {
            Check(Throws<Exception>(() => w.Library.Disable("M")) is IOException, "ошибка диска");
            Equal(before, w.Snapshot());
            Check(Throws<Exception>(() => w.Library.Remove("M")) is IOException, "ошибка диска");
            Equal(before, w.Snapshot());
        }
        Equal(ModState.Disabled, w.Library.Disable("M").State);
    }

    public static void Crash_is_undone_on_next_start()
    {
        using var w = new World();
        w.Put(A, "a");
        w.Put(B, "b");
        var before = w.Snapshot();
        var work = Path.Combine(w.Store, "operation");
        var tx = new FileTransaction(work);
        tx.Delete(Path.Combine(w.Mods, A));
        tx.PruneEmpty(Path.Combine(w.Mods, @"Data\Graphics"), w.Mods);
        tx.Move(Path.Combine(w.Mods, B), Path.Combine(w.Mods, @"Import\Disabled", B));
        tx.Create(Path.Combine(w.Mods, C), [1, 2, 3]);
        // Сбой: журнал остался на диске, Commit и Dispose не вызваны. Копируем его, пока файл занят.
        var journal = Path.Combine(work, "journal.jsonl");
        Check(before != w.Snapshot(), "изменений не было");
        ((FileStream)typeof(FileTransaction).GetField("_journal", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(tx)!).Dispose();
        File.AppendAllText(journal, "[\"create\",\"обор"); // последняя запись оборвана
        Check(FileTransaction.Recover(work), "нечего отменять");
        Equal(before, w.Snapshot());
        Check(!Directory.Exists(work), "рабочая папка осталась");
    }

    public static void Running_game_blocks_changes()
    {
        using var w = new World { Running = true };
        var before = w.Snapshot();
        var pack = w.Pack("M", (A, "a"));
        Throws<ModException>(() => w.Library.Install(pack));
        Equal(before, w.Snapshot());
    }

    public static void Broken_lists_are_shown_not_thrown()
    {
        using var w = new World();
        w.Put(@"Import\Пустой.xml", "");
        w.Put(@"Import\Плохой.xml", @"<Package><FileAdd name=""..\..\x.dll""/></Package>");
        Check(w.Library.List().All(m => m.State == ModState.Broken && m.Problem != null), "должны быть сломаны");
        Throws<ModException>(() => w.Library.Remove("Плохой"));
    }

    public static void Code_files_are_flagged()
    {
        using var w = new World();
        var m = w.Library.Install(w.Pack("M", (@"Data\Scripts\Fire.CS", "class X{}"), (A, "a")));
        Equal(@"Data\Scripts\Fire.CS", m.CodeFiles.Single());
    }

    public static void Game_is_found_in_a_folder_with_cyrillic_and_tm()
    {
        using var w = new World();
        var game = Path.Combine(w.Dir, "SimCity™ Город с характером");
        Directory.CreateDirectory(Path.Combine(game, "Data"));
        Equal(0, GameInstall.FindIn([w.Dir]).Count);
        File.WriteAllText(Path.Combine(game, GameInstall.DestinationsExe), "");
        var found = GameInstall.FindIn([w.Dir, w.Dir, Path.Combine(w.Dir, "нет такой")]).Single();
        Equal(game, found.Root);
        Check(found.HasDestinations, "дополнение");
    }
}
