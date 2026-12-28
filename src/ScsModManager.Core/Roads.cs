using System.Globalization;
using System.Xml.Linq;

namespace ScsModManager.Core;

public enum RoadPiece { Straight, TurnLane, Corner, TCross, FourWay, Transition, Curb, Construction }

/// <summary>Участок дороги в одном климате.</summary>
/// <param name="Climate">Климат из XML без приставки ENVIRONMENT_: DEFAULT, ALPINE, DESERT...</param>
/// <param name="Textures">Первая картинка - цвет, дальше рельеф и блеск, если они есть.</param>
public sealed record RoadPart(RoadPiece Piece, string Climate, IReadOnlyList<GameTexture> Textures);

/// <summary>
/// Дороги игры. Модели у них нет: XMLDb\Roads\*.xml называет картинку для каждого участка.
/// Стили с одним покрытием (улица, шоссе, провинция) сведены в одну запись, потому что картинки у них общие.
/// </summary>
public static class Roads
{
    public const string AnyClimate = "DEFAULT";

    public static IEnumerable<GameItem> Read(IEnumerable<XElement> files, IReadOnlyDictionary<string, string> textures, string root)
    {
        var all = files.SelectMany(x => x.DescendantsAndSelf("Road")).ToList();
        var construction = all.Where(r => (string?)r.Attribute("style") == "TemplateStreet").SelectMany(Pieces).Where(p => p.Piece == RoadPiece.Construction).ToList();
        var styles = new Dictionary<string, List<(RoadPiece Piece, string Climate, XElement At)>>(StringComparer.OrdinalIgnoreCase);
        var portraits = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var raised = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var road in all) // дополнение дописывает к тому же стилю свои климаты
        {
            if ((string?)road.Attribute("style") is not { } style) continue;
            if (!styles.TryGetValue(style, out var list)) styles[style] = list = [];
            list.AddRange(Pieces(road));
            if (road.Descendants("Trait").Any(t => (string?)t.Attribute("name") == "Sidewalk"
                && double.TryParse((string?)t.Attribute("height"), NumberStyles.Float, CultureInfo.InvariantCulture, out var high) && high > 0)) raised.Add(style);
            if (road.Descendants("Trait").FirstOrDefault(t => (string?)t.Attribute("name") == "Portrait") is { } p) portraits[style] = (string?)p.Attribute("value") ?? "";
        }

        var surfaces = styles.Select(s => (Style: s.Key, Pieces: s.Value, Main: s.Value.FirstOrDefault(p => p is { Piece: RoadPiece.Straight, Climate: AnyClimate }).At))
            .Where(s => s.Main != null).GroupBy(s => Name(s.Main), StringComparer.OrdinalIgnoreCase);
        foreach (var surface in surfaces)
        {
            var parts = surface.SelectMany(s => s.Pieces).Concat(construction).DistinctBy(p => (p.Piece, p.Climate))
                .Select(p => new RoadPart(p.Piece, p.Climate, Maps(p.At))).Where(p => p.Textures.Count > 0 && p.Textures[0].Kind == TextureKind.Color)
                .OrderBy(p => p.Piece).ToList();
            if (parts.Count == 0) continue;
            var id = surface.Key.Replace(" Straight", "", StringComparison.OrdinalIgnoreCase);
            var portrait = surface.Select(s => portraits.GetValueOrDefault(s.Style)).FirstOrDefault(p => p != null && textures.ContainsKey(p));
            yield return new(GameSection.Roads, id, Title(id) ?? string.Join(", ", surface.Select(s => s.Style)),
                portrait == null ? null : Path.Combine(root, textures[portrait]), [.. parts.SelectMany(p => p.Textures).DistinctBy(t => t.Path, StringComparer.OrdinalIgnoreCase)]) { Road = parts, HasSidewalk = surface.Any(s => raised.Contains(s.Style)) };
        }

        IReadOnlyList<GameTexture> Maps(XElement e)
        {
            var name = Name(e);
            string?[] names = [name, (string?)e.Attribute("bump_map") ?? (string?)e.Attribute("bump") ?? name + "_Bump", (string?)e.Attribute("specular_map") ?? name + "_Spec"];
            return [.. names.OfType<string>().Where(textures.ContainsKey).Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(n => new GameTexture(textures[n], textures.GetValueOrDefault("Low_" + n), TextureCatalog.KindOf(n)))];
        }
    }

    static string Name(XElement e) => (string)e.Attribute("texture")!;

    static IEnumerable<(RoadPiece Piece, string Climate, XElement At)> Pieces(XElement road)
    {
        foreach (var e in road.Descendants().Where(e => !string.IsNullOrEmpty((string?)e.Attribute("texture"))))
        {
            RoadPiece? piece = (e.Name.LocalName, (string?)e.Attribute("name"), e.Parent!.Name.LocalName, (string?)e.Parent.Attribute("name")) switch
            {
                ("Texture", _, "Road", _) => RoadPiece.Straight,
                ("Texture", _, "Intersection", "Corner") => RoadPiece.Corner,
                ("Texture", _, "Intersection", "TCross") => RoadPiece.TCross,
                ("Texture", _, "Intersection", "FourWay") => RoadPiece.FourWay, // тупик в игре рисуется этой же картинкой
                ("TextureTransition", _, _, _) => RoadPiece.Transition,
                ("Sidewalk", _, _, _) => RoadPiece.Curb,
                ("Trait", "TurnLane", _, _) => RoadPiece.TurnLane,
                ("Trait", "Construction_Texture", _, _) => RoadPiece.Construction,
                _ => null,
            };
            if (piece is not { } found) continue;
            var climate = ((string?)e.Attribute("type") ?? AnyClimate).ToUpperInvariant().Replace("ENVIRONMENT_", "").Replace("XP1_", "");
            yield return (found, climate, e);
        }
    }

    static string? Title(string surface) => surface.ToUpperInvariant() switch
    {
        "SC5A_ASPHALT" => L.T("Асфальт: обычный город, провинция, шоссе"),
        "SC5A_ASPHALTCRACKEDWORN" => L.T("Разбитый асфальт: киберпанк"),
        "SC5A_PAVER" => L.T("Плитка: религиозная коммуна"),
        "SC5A_COBBLESTONE" => L.T("Булыжник: город развлечений"),
        "SC5A_COBBLESTONE QUAINT" => L.T("Брусчатка: столица искусств"),
        "SC5A_CONCRETE" => L.T("Бетон: финансовый центр"),
        "SC5A_CONCRETECRACKEDOILY" => L.T("Старый бетон: промышленный и с привидениями"),
        "SC5A_CONCRETE FUTURE" => L.T("Бетон будущего: антиутопия Оруэлла"),
        "SC5A_COUNTRY" => L.T("Просёлок: все города"),
        _ => null,
    };
}
