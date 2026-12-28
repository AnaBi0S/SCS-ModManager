using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace ScsModManager.Core;

/// <summary>Список файлов мода: Import\&lt;мод&gt;.xml.</summary>
public sealed record ModManifest(IReadOnlyList<string> Files, string? Description)
{
    public static ModManifest Parse(byte[] xml)
    {
        try
        {
            using var reader = XmlReader.Create(new MemoryStream(xml), new XmlReaderSettings
            {
                DtdProcessing = DtdProcessing.Prohibit,
                XmlResolver = null,
            });
            var root = XDocument.Load(reader).Root!;
            if (!root.Name.LocalName.Equals("Package", StringComparison.OrdinalIgnoreCase))
                throw new ModException(L.T("В списке мода нет корня Package"));
            var files = root.Descendants()
                .Where(e => e.Name.LocalName == "FileAdd")
                .Select(e => ModPath.Normalize((string?)e.Attribute("name") ?? ""))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            var text = root.Elements().FirstOrDefault(e => e.Name.LocalName == "Description")?.Value.Trim();
            return new(files, string.IsNullOrEmpty(text) ? null : text);
        }
        catch (XmlException e)
        {
            throw new ModException(L.T("Список мода повреждён: ") + e.Message, e);
        }
    }

    public byte[] ToBytes()
    {
        var root = new XElement("Package");
        if (Description != null) root.Add(new XElement("Description", Description));
        foreach (var f in Files) root.Add(new XElement("FileAdd", new XAttribute("name", f)));
        var stream = new MemoryStream();
        using (var w = XmlWriter.Create(stream, new XmlWriterSettings { Indent = true, Encoding = new UTF8Encoding(false) }))
            new XDocument(root).Save(w);
        return stream.ToArray();
    }
}
