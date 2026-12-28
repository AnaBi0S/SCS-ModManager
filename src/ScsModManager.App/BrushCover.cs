using System.Text;
using System.Xml.Linq;

namespace ScsModManager.App;

/// <summary>Покрытие для кисти: картинка, рельеф, значок, описание и название. Устройство проверено в игре (опыты 2 и 7).</summary>
public static class BrushCover
{
    const string Letters = "абвгдеёжзийклмнопрстуфхцчшщъыьэюя";
    static readonly string[] Latin = ["a", "b", "v", "g", "d", "e", "e", "zh", "z", "i", "y", "k", "l", "m", "n", "o", "p", "r", "s", "t", "u", "f", "h", "c", "ch", "sh", "sch", "", "y", "", "e", "yu", "ya"];

    /// <summary>Имя мода и файлов: латиница, потому что другие имена в игре не проверены.</summary>
    public static string ModName(string title)
    {
        var name = new StringBuilder();
        foreach (var c in title.Trim().ToLowerInvariant())
            if (char.IsAsciiLetterOrDigit(c)) name.Append(c);
            else if (Letters.IndexOf(c) is >= 0 and var i) name.Append(Latin[i]);
            else if (name.Length > 0 && name[^1] != '_') name.Append('_');
        var slug = name.ToString().Trim('_');
        if (slug.Length > 40) slug = slug[..40].Trim('_');
        return "SCSMM_" + (slug == "" ? "cover" : char.ToUpperInvariant(slug[0]) + slug[1..]);
    }

    /// <param name="tileSpan">Размер рисунка на земле. У асфальта игры 4, у проверенной травы 8.</param>
    public static Dictionary<string, byte[]?> Files(string title, string titleEn, Picture color, Picture? normal, int tileSpan)
    {
        string mod = ModName(title), id = mod.Replace('_', ' ');
        int size = 256;
        while (size < NewTexture.MaxSide && Math.Min(color.Width, color.Height) >= size * 2) size *= 2;
        var pixels = Seamless.Channels(color, size);
        var relief = normal != null ? Seamless.Relief(normal, size) : Seamless.NormalFromColor(pixels, size);
        var picture = Seamless.ToPicture(pixels, size);

        var set = new XElement("DecorativeTerrainTables",
            new XElement("BaseTerrainTexturesTable", new XElement("TerrainType",
                new XAttribute("id", mod.ToLowerInvariant()), new XAttribute("texture", mod), new XAttribute("bump", mod + "_bump"),
                new XAttribute("spec", ""), new XAttribute("tileSpan", tileSpan))),
            new XElement("PaintableTerrainSetsTable", new XElement("Set",
                new XAttribute("name", id), new XAttribute("id", id), new XAttribute("costPerTile", 0), new XAttribute("groundTerrain", -1),
                new XAttribute("baseTerrain", mod.ToLowerInvariant()), new XAttribute("portrait", mod + "_icon"), new XAttribute("clearAmbients", "true"))));
        byte[] Text(string name) => Xml(new("StringTable", new XElement("String", new XAttribute("id", id), name.Trim())));
        return new(StringComparer.OrdinalIgnoreCase)
        {
            [$@"Data\Graphics\Textures\Environment\{mod}.png"] = picture.ToPng(false),
            [$@"Data\Graphics\Textures\Environment\{mod}_bump.png"] = Seamless.ToPicture(relief, size).ToPng(false),
            [$@"Data\Graphics\Textures\interface\portraits\{mod}_icon.png"] = picture.Resize(128, 128).ToPng(true),
            [$@"Data\XMLDb\Game\DECORATIVE TERRAIN SETS\{mod}.xml"] = Xml(set),
            [$@"Localization\en_us\{mod}_text.xml"] = Text(titleEn.Trim() == "" ? title : titleEn),
            [$@"Localization\Russian\{mod}_text.xml"] = Text(title),
        };
    }

    static byte[] Xml(XElement root) => new UTF8Encoding(false).GetBytes("<?xml version=\"1.0\" encoding=\"utf-8\"?>\r\n" + root);
}
