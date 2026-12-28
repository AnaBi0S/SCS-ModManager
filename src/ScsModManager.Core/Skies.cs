using System.Globalization;
using System.Numerics;
using System.Xml;
using System.Xml.Linq;

namespace ScsModManager.Core;

/// <summary>Небо в один час: заметность облаков и три цвета от горизонта вверх.</summary>
public readonly record struct SkyHour(float Clouds, Vector3 Low, Vector3 Mid, Vector3 High)
{
    public static SkyHour Mix(SkyHour a, SkyHour b, float t) =>
        new(a.Clouds + (b.Clouds - a.Clouds) * t, Vector3.Lerp(a.Low, b.Low, t), Vector3.Lerp(a.Mid, b.Mid, t), Vector3.Lerp(a.High, b.High, t));
}

/// <param name="Day">Путь дневной картинки от папки игры, он же путь внутри мода.</param>
/// <param name="Hours">24 часа освещения, с которым этот набор показывается.</param>
/// <param name="Clouds">Наименьшая и наибольшая заметность облаков в полдень у городов с этим набором.</param>
public sealed record SkySet(string Id, string Name, string Day, string Night, IReadOnlyList<SkyHour> Hours, (float Min, float Max) Clouds)
{
    /// <summary>Час дробный, от 0 до 24. Между часами игра переходит плавно.</summary>
    public SkyHour At(double hour)
    {
        hour = (hour % 24 + 24) % 24;
        int from = (int)hour;
        return SkyHour.Mix(Hours[from], Hours[(from + 1) % 24], (float)(hour - from));
    }
}

/// <summary>Наборы неба. Тип города (Profiles) называет набор (Skies) и освещение (LightingSets). Файлы игры только читаются.</summary>
public sealed class Skies
{
    const string Folder = @"Data\Graphics\Textures\Environment";
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    public string GameRoot { get; }
    public IReadOnlyList<SkySet> Sets { get; }
    /// <summary>Купол, на который игра натягивает картинку.</summary>
    public IReadOnlyList<XacPart> Dome { get; }

    Skies(string root, IReadOnlyList<SkySet> sets, IReadOnlyList<XacPart> dome) => (GameRoot, Sets, Dome) = (root, sets, dome);

    public static bool IsSky(string path) => Path.GetFileName(path).StartsWith("SC5S_", StringComparison.OrdinalIgnoreCase);
    public static bool HasOnlySky(ModInfo mod) => mod.Files.Count > 0 && mod.Files.All(IsSky);

    public static Skies Load(string root)
    {
        try
        {
            var files = Directory.EnumerateFiles(Path.Combine(root, Folder), "SC5S_*.png").GroupBy(f => Path.GetFileNameWithoutExtension(f), Names)
                .ToDictionary(g => g.Key, g => Path.Combine(Folder, Path.GetFileName(g.First())), Names);
            var lights = Read(root, @"Data\XMLDb\Art\LightingSets", "LightingSet").Where(e => e.Attribute("ID") != null)
                .Select(e => (Id: (string)e.Attribute("ID")!, Hours: Hours(e))).Where(l => l.Hours.Count == 24).DistinctBy(l => l.Id, Names).ToDictionary(l => l.Id, l => l.Hours, Names);
            var cities = new[] { @"Data\XMLDb\Game\Profiles", @"DataXP1\XMLDb\Game\Profiles" }.SelectMany(p => Read(root, p, "Profile"))
                .Select(e => (Sky: (string?)e.Attribute("sky") ?? "", Light: (string?)e.Attribute("lighting") ?? "")).Where(c => lights.ContainsKey(c.Light)).ToLookup(c => c.Sky, c => c.Light, Names);
            var sets = new List<SkySet>();
            foreach (var e in Read(root, @"Data\XMLDb\Art\Skies", "SkySet"))
            {
                // Набор, которого нет ни у одного города, в игре не увидеть
                if ((string?)e.Attribute("name") is not { } id || !cities.Contains(id) || e.Element("Sky") is not { } sky) continue;
                if (!files.TryGetValue((string?)sky.Attribute("day") ?? "", out var day) || !files.TryGetValue((string?)sky.Attribute("night") ?? "", out var night)) continue;
                var own = cities[id].OrderByDescending(l => Names.Equals(l, id)).ThenBy(l => l.Length).Select(l => lights[l]).ToList();
                sets.Add(new(id, Title(id) ?? id, day, night, own[0], (own.Min(h => h[12].Clouds), own.Max(h => h[12].Clouds))));
            }
            if (sets.Count == 0) throw new ModException(L.T("В игре не нашлись наборы неба"));
            var dome = XacModel.Parse(File.ReadAllBytes(Path.Combine(root, @"Data\Graphics\Models\SC5_Skybox.xac"))).Parts;
            return new(root, [.. sets.DistinctBy(s => s.Id, Names).OrderByDescending(s => Names.Equals(s.Id, "Default"))], dome);
        }
        catch (Exception e) when (e is XmlException or FormatException or IOException)
        {
            throw new ModException(L.T("Не удалось прочитать небо игры: ") + e.Message, e);
        }
    }

    /// <summary>Какую картинку куда класть. Если один файл в разных наборах и день, и ночь, он считается дневным.</summary>
    public static IReadOnlyDictionary<string, bool> Targets(IEnumerable<SkySet> sets, bool day, bool night)
    {
        var all = sets.ToList();
        var result = new Dictionary<string, bool>(Names); // значение: ночная ли
        if (night) foreach (var s in all) result[s.Night] = true;
        foreach (var s in all)
            if (day) result[s.Day] = false;
            else result.Remove(s.Day);
        return result;
    }

    /// <summary>Другие наборы, которые изменятся вместе с этим из-за общих картинок.</summary>
    public IEnumerable<SkySet> SharedWith(SkySet set, bool day, bool night)
    {
        var files = Targets([set], day, night);
        return Sets.Where(s => s != set && (files.ContainsKey(s.Day) || files.ContainsKey(s.Night)));
    }

    static IEnumerable<XElement> Read(string root, string folder, string element)
    {
        var dir = Path.Combine(root, folder);
        return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.xml").Order(Names).SelectMany(f => XDocument.Load(f).Descendants(element)).ToList() : [];
    }

    static IReadOnlyList<SkyHour> Hours(XElement set)
    {
        var known = set.Elements("Color").Select(c => (Time: (int)Number(c, "time"), Hour: new SkyHour(Number(c, "cloudAlpha"), Color(c, "SkyLow"), Color(c, "SkyMid"), Color(c, "SkyHigh"))))
            .OrderBy(c => c.Time).ToList();
        if (known.Count == 0) return [];
        return [.. Enumerable.Range(0, 24).Select(h => known.LastOrDefault(k => k.Time <= h, known[^1]).Hour)];
    }

    static Vector3 Color(XElement hour, string name) => hour.Element(name) is { } c ? new(Number(c, "r"), Number(c, "g"), Number(c, "b")) : default;
    static float Number(XElement e, string name) => float.Parse((string?)e.Attribute(name) ?? "0", NumberStyles.Float, CultureInfo.InvariantCulture);

    static string? Title(string id) => id.ToUpperInvariant() switch
    {
        "DEFAULT" => L.T("Обычный город и начало большинства других"),
        "FUN CITY" => L.T("Город развлечений"),
        "HAUNTED TOWN 01" => L.T("С привидениями, средний"),
        "HAUNTED TOWN" => L.T("С привидениями, расцвет"),
        "ORWELLIAN 01" => L.T("Антиутопия Оруэлла, средний"),
        "ORWELLIAN" => L.T("Антиутопия Оруэлла, расцвет"),
        "MATERIALISTIC" => L.T("Финансовый центр"),
        "ROMANCE 01" => L.T("Столица искусств, средний"),
        "ROMANCE" => L.T("Столица искусств, расцвет"),
        "RURAL CONTEMPLATIVE" => L.T("Религиозная коммуна"),
        "ROBBER BARON 01" => L.T("Промышленный, средний"),
        "ROBBER BARON" => L.T("Промышленный, расцвет"),
        "CYBERPUNK 01" => L.T("Киберпанк, средний"),
        "CYBERPUNK DYSTOPIA" => L.T("Киберпанк, расцвет"),
        "SMALL TOWN" => L.T("Провинция"),
        _ => null,
    };
}
