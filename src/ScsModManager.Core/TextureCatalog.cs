using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ScsModManager.Core;

public enum TextureKind { Color, Bump, Specular, Emissive, Ambient, Transparency }

/// <summary>Раздел каталога. Люди в окне не показаны, но нужны, чтобы предупредить об общих картинках.</summary>
public enum GameSection { Buildings, Vehicles, Props, Bridges, Roads, People }

/// <param name="Path">Путь от папки игры, он же путь внутри мода: Data\Graphics\Textures\....png.</param>
/// <param name="LowPath">Уменьшенная копия для дальнего вида, если она есть в игре.</param>
public sealed record GameTexture(string Path, string? LowPath, TextureKind Kind)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    /// <summary>Общее начало имени у всех окрасок одной машины.</summary>
    public string? Family { get; init; }
    /// <summary>Чем эта окраска отличается от других: Green, Green_Dirty.</summary>
    public string? Paint { get; init; }
}

/// <param name="Portrait">Полный путь к значку, если он нашёлся.</param>
/// <param name="ModelPath">Путь модели от папки игры, если она нашлась.</param>
public sealed record GameItem(GameSection Section, string Id, string Name, string? Portrait, IReadOnlyList<GameTexture> Textures, string? ModelPath = null)
{
    /// <summary>Участки, если это дорога.</summary>
    public IReadOnlyList<RoadPart> Road { get; init; } = [];
    /// <summary>Есть ли у дороги приподнятый тротуар. У просёлка его высота 0.</summary>
    public bool HasSidewalk { get; init; }
    /// <summary>Окраска, записанная в самой модели.</summary>
    public GameTexture? Paint { get; init; }

    /// <summary>По одному участку каждого вида для климата. Где своей картинки нет, игра берёт общую.</summary>
    public IEnumerable<RoadPart> RoadIn(string climate) => Road.GroupBy(p => p.Piece)
        .Select(g => g.FirstOrDefault(p => p.Climate == climate) ?? g.FirstOrDefault(p => p.Climate == Roads.AnyClimate)).OfType<RoadPart>();
}

/// <summary>
/// Какие картинки у какого здания. Имя картинки по имени здания угадать нельзя, поэтому цепочка такая:
/// XML здания - модель .xac - имена текстур внутри неё. Машины, пропы и мосты берутся прямо по папкам моделей,
/// дороги по своим XML. Файлы игры только читаются.
/// </summary>
public sealed class TextureCatalog
{
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;
    static readonly string[] Parts = ["Data", "DataXP1"]; // дополнение после основной игры, его данные важнее

    readonly Dictionary<string, List<GameItem>> _users = new(Names);
    readonly IReadOnlyDictionary<string, string> _textures;

    public string GameRoot { get; }
    public IReadOnlyList<GameItem> Items { get; }
    /// <summary>Что не удалось прочитать.</summary>
    public IReadOnlyList<string> Problems { get; }

    TextureCatalog(string root, IReadOnlyList<GameItem> buildings, IReadOnlyDictionary<string, string> textures, IReadOnlyList<string> problems)
    {
        (GameRoot, Items, _textures, Problems) = (root, buildings, textures, problems);
        foreach (var b in buildings)
            foreach (var t in b.Textures)
            {
                if (!_users.TryGetValue(t.Path, out var list)) _users[t.Path] = list = [];
                list.Add(b);
            }
    }

    /// <summary>Все, у кого есть эта картинка.</summary>
    public IReadOnlyList<GameItem> UsersOf(GameTexture texture) => _users.GetValueOrDefault(texture.Path) ?? [];

    /// <summary>Путь любой картинки игры по имени из модели, даже служебной.</summary>
    public string? PathOf(string name) => _textures.GetValueOrDefault(name);

    public string FullPath(string path) => Path.Combine(GameRoot, path);

    public static TextureCatalog Load(string gameRoot)
    {
        var problems = new List<string>();
        var textures = new Dictionary<string, string>(Names);
        var models = new Dictionary<string, string>(Names);
        foreach (var part in Parts)
        {
            // В основной игре картинки лежат в Graphics\Textures\Buildings, в дополнении в Graphics\Buildings\Textures
            foreach (var f in FilesIn(Path.Combine(gameRoot, part, "Graphics"), "*.png"))
                textures[Path.GetFileNameWithoutExtension(f)] = Path.GetRelativePath(gameRoot, f);
            foreach (var f in FilesIn(Path.Combine(gameRoot, part, "Graphics"), "*.xac"))
                models[Path.GetFileNameWithoutExtension(f)] = f;
        }

        var raw = new Dictionary<string, (string? Model, string? Portrait)>(Names);
        foreach (var part in Parts)
            foreach (var f in FilesIn(Path.Combine(gameRoot, part, "XMLDb", "Game", "Objects", "BUILDINGS"), "*.xml"))
            {
                if (ReadXml(f, problems) is not { } x || (string?)x.Attribute("ID") is not { Length: > 0 } id) continue;
                // Файл дополнения часто содержит только отличия, остальное берётся из основной игры
                var old = raw.GetValueOrDefault(id);
                raw[id] = (Text(x, "Model") ?? old.Model, Text(x, "portrait") ?? old.Portrait);
            }

        var names = ReadNames(gameRoot, problems);
        var extra = ReadCityLooks(gameRoot, problems);
        var used = raw.Values.Where(r => r.Model != null).SelectMany(r => new[] { r.Model!, r.Model + "_LOD" })
            .Distinct(Names).Where(models.ContainsKey).ToList();
        var inModel = used.AsParallel().Select(m => (m, TextureNames(File.ReadAllBytes(models[m])))).ToDictionary(p => p.m, p => p.Item2, Names);

        var buildings = new List<GameItem>();
        foreach (var (id, r) in raw)
        {
            var found = new[] { r.Model, r.Model + "_LOD" }.SelectMany(m => m != null && inModel.TryGetValue(m, out var t) ? t : [])
                .Concat(extra.GetValueOrDefault(id) ?? [])
                .Distinct(Names).Where(n => textures.TryGetValue(n, out var path) && !IsService(path))
                .Select(n => new GameTexture(textures[n], textures.GetValueOrDefault("Low_" + n), KindOf(n)))
                .OrderBy(t => t.Kind).ThenBy(t => t.Name, Names).ToList();
            if (found.Count == 0) { problems.Add(L.F($"{id}: картинки не нашлись (модель {r.Model ?? L.T("не указана")})")); continue; }
            var portrait = r.Portrait != null && textures.TryGetValue(r.Portrait, out var p) ? Path.Combine(gameRoot, p) : null;
            var model = r.Model != null && models.TryGetValue(r.Model, out var file) ? Path.GetRelativePath(gameRoot, file) : null;
            buildings.Add(new(GameSection.Buildings, id, names.GetValueOrDefault(id) ?? id, portrait, found, model));
        }
        var items = buildings.Concat(ReadModels(gameRoot, models, textures, new(used, Names)))
            .Concat(Roads.Read(Parts.SelectMany(p => FilesIn(Path.Combine(gameRoot, p, "XMLDb", "Roads"), "*.xml")).Select(f => ReadXml(f, problems)).OfType<XElement>(), textures, gameRoot));
        return new(gameRoot, [.. items.OrderBy(b => b.Name, StringComparer.CurrentCultureIgnoreCase).ThenBy(b => b.Id, Names)], textures, problems);
    }

    /// <summary>Модели, которые не описаны как здания: машины, пропы, мосты и люди.</summary>
    static IEnumerable<GameItem> ReadModels(string root, Dictionary<string, string> models, Dictionary<string, string> textures, HashSet<string> buildings)
    {
        var paints = textures.Where(t => InFolder(t.Value, "Vehicles") && KindOf(t.Key) == TextureKind.Color && !t.Key.StartsWith("Low_", StringComparison.OrdinalIgnoreCase))
            .Select(t => t.Key).ToLookup(FamilyOf, Names);
        return models.Where(m => !buildings.Contains(m.Key) && !m.Key.EndsWith("_LOD", StringComparison.OrdinalIgnoreCase)).AsParallel().Select(m =>
        {
            var path = Path.GetRelativePath(root, m.Value);
            if (SectionOf(path) is not { } section) return null;
            var names = new[] { m.Value, models.GetValueOrDefault(m.Key + "_LOD") }.OfType<string>().SelectMany(f => TextureNames(File.ReadAllBytes(f)))
                .Distinct(Names).Where(textures.ContainsKey).ToList();
            // В пропах и машинах тоже есть люди: седоки, водители, толпа
            if (names.Any(n => InFolder(textures[n], "Clothing"))) section = GameSection.People;
            var families = section == GameSection.Vehicles ? names.Where(n => InFolder(textures[n], "Vehicles") && KindOf(n) == TextureKind.Color).Select(FamilyOf).Distinct(Names).ToList() : [];
            var found = names.Concat(families.SelectMany(f => paints[f])).Distinct(Names).Where(n => !IsCommon(n, textures[n]))
                .Where(n => section == GameSection.People || !InFolder(textures[n], "Figures"))
                .Select(n =>
                {
                    var family = KindOf(n) == TextureKind.Color ? families.FirstOrDefault(f => f.Equals(FamilyOf(n), StringComparison.OrdinalIgnoreCase)) : null;
                    return new GameTexture(textures[n], textures.GetValueOrDefault("Low_" + n), KindOf(n)) { Family = family, Paint = family == null ? null : n[family.Length..].TrimStart('_') };
                })
                .OrderBy(t => t.Kind).ThenBy(t => t.Name, Names).ToList();
            return found.Any(t => t.Kind == TextureKind.Color) ? new GameItem(section, m.Key, Readable(m.Key), null, found, path)
                { Paint = found.FirstOrDefault(t => t.Paint != null && names.Contains(t.Name, Names)) } : null;
        }).OfType<GameItem>().ToList();
    }

    static GameSection? SectionOf(string path) =>
        InFolder(path, "Vehicles") ? GameSection.Vehicles
        : InFolder(path, "Figures") ? GameSection.People
        : InFolder(path, "Transportation") ? GameSection.Bridges
        : InFolder(path, "Props") || InFolder(path, "Ambients") || InFolder(path, "Decoration") ? GameSection.Props
        : null;

    static bool InFolder(string path, string folder) => path.Contains(Path.DirectorySeparatorChar + folder + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// SC5V_Van_Green и SC5V_Van_Green_Dirty - окраски SC5V_Van. В модели записана только одна из них,
    /// остальные игра находит сама. Правило выведено из имён файлов.
    /// </summary>
    static string FamilyOf(string name)
    {
        if (name.EndsWith("_Dirty", StringComparison.OrdinalIgnoreCase)) name = name[..^6];
        int last = name.LastIndexOf('_');
        return last > name.IndexOf('_') ? name[..last] : name;
    }

    /// <summary>SC5V_1937Truck - 1937Truck. Своих названий у этих моделей в игре нет.</summary>
    static string Readable(string model)
    {
        int start = model.IndexOf('_');
        return (start is > 0 and < 9 && start + 1 < model.Length ? model[(start + 1)..] : model).Replace('_', ' ');
    }

    /// <summary>black, white, вода: общие для всей игры. Картинки мостов и животных лежат в той же папке, но у них есть приставка.</summary>
    static bool IsCommon(string name, string path) => IsService(path)
        && (!name.StartsWith("SC", StringComparison.OrdinalIgnoreCase) || name.Contains("water", StringComparison.OrdinalIgnoreCase) || name.Contains("cubemap", StringComparison.OrdinalIgnoreCase));

    /// <summary>black, white, вода: лежат прямо в Graphics\Textures и служат сотням моделей сразу, менять их ради одного здания нельзя.</summary>
    static bool IsService(string path) => Path.GetFileName(Path.GetDirectoryName(path))!.Equals("Textures", StringComparison.OrdinalIgnoreCase)
        && Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(path)))!.Equals("Graphics", StringComparison.OrdinalIgnoreCase);

    public static TextureKind KindOf(string name) => name[(name.LastIndexOf('_') + 1)..].ToLowerInvariant() switch
    {
        "lod" when name.LastIndexOf('_') > 0 => KindOf(name[..name.LastIndexOf('_')]),
        "bump" => TextureKind.Bump,
        "spec" => TextureKind.Specular,
        "ems" => TextureKind.Emissive,
        "amb" or "am" => TextureKind.Ambient,
        "trans" => TextureKind.Transparency,
        _ => TextureKind.Color,
    };

    /// <summary>Имена картинок внутри .xac: перед каждым стоит его длина int32, расширение там часто .dds, хотя на диске .png.</summary>
    public static IReadOnlyList<string> TextureNames(byte[] model)
    {
        var found = new List<string>();
        for (int dot = 5; dot + 4 <= model.Length; dot++)
        {
            if (model[dot] != '.' || !IsImage(model.AsSpan(dot, 4))) continue;
            int end = dot + 4;
            for (int start = dot - 1; start >= 4 && end - start <= 260 && model[start] is >= 32 and < 127; start--)
            {
                if (BinaryPrimitives.ReadInt32LittleEndian(model.AsSpan(start - 4)) != end - start) continue;
                var name = Encoding.ASCII.GetString(model, start, dot - start);
                found.Add(name[(name.LastIndexOfAny(['\\', '/']) + 1)..]);
                break;
            }
        }
        return [.. found.Distinct(Names)];

        static bool IsImage(ReadOnlySpan<byte> s) => Encoding.ASCII.GetString(s).ToLowerInvariant() is ".dds" or ".png" or ".tga";
    }

    static Dictionary<string, string> ReadNames(string root, List<string> problems)
    {
        var names = new Dictionary<string, string>(Names);
        string[] languages = L.IsEnglish ? ["Russian", "en_us"] : ["en_us", "Russian"];
        foreach (var language in languages) // последний важнее
            foreach (var dir in new[] { root, Path.Combine(root, "DataXP1") })
            {
                var file = Path.Combine(dir, "Localization", language, "ObjectText", "BuildingText.xml");
                if (!File.Exists(file) || ReadXml(file, problems) is not { } x) continue;
                foreach (var b in x.Elements("Building"))
                    if ((string?)b.Attribute("id") is { } id && Text(b, "Name") is { } name) names[id] = name;
            }
        return names;
    }

    /// <summary>Облик города может подменить картинку здания, такие картинки в модели не упомянуты.</summary>
    static Dictionary<string, List<string>> ReadCityLooks(string root, List<string> problems)
    {
        var looks = new Dictionary<string, List<string>>(Names);
        foreach (var part in Parts)
            foreach (var f in FilesIn(Path.Combine(root, part, "XMLDb", "Game", "Cultural Graphics Effects"), "*.xml"))
                foreach (var b in ReadXml(f, problems)?.Descendants("Building") ?? [])
                {
                    if ((string?)b.Attribute("name") is not { } id) continue;
                    if (!looks.TryGetValue(id, out var list)) looks[id] = list = [];
                    list.AddRange(b.DescendantsAndSelf().Attributes()
                        .Where(a => a.Name.LocalName.EndsWith("texture", StringComparison.OrdinalIgnoreCase)).Select(a => a.Value));
                }
        return looks;
    }

    static XElement? ReadXml(string file, List<string> problems)
    {
        try
        {
            // У части файлов игры перед объявлением XML стоят пробелы, игру это не смущает
            using var reader = XmlReader.Create(new StringReader(File.ReadAllText(file).TrimStart()),
                new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
            return XDocument.Load(reader).Root;
        }
        catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException)
        {
            problems.Add($"{Path.GetFileName(file)}: {e.Message}");
            return null;
        }
    }

    static string? Text(XElement e, string name) =>
        e.Elements().FirstOrDefault(c => c.Name.LocalName.Equals(name, StringComparison.OrdinalIgnoreCase))?.Value.Trim() is { Length: > 0 } s ? s : null;

    static IEnumerable<string> FilesIn(string dir, string mask) =>
        Directory.Exists(dir) ? Directory.EnumerateFiles(dir, mask, SearchOption.AllDirectories) : [];
}
