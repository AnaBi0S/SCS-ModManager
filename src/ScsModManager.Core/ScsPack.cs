using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;

namespace ScsModManager.Core;

public sealed record PackEntry(string Path, int Size, int PackedSize, long Offset);

/// <summary>
/// Пакет .SCSPack. Числа int32, младший байт первым:
/// "SCS\0", число файлов; на файл: длина пути в символах, путь UTF-16LE, размер, сжатый размер, поток zlib;
/// в конце 4 байта: 2 * (сумма размеров + сумма сжатых размеров). Формула выведена по одному пакету, собранному игрой.
/// </summary>
public sealed class ScsPack
{
    const int MaxEntries = 100_000, MaxPath = 1024, MaxFile = 512 * 1024 * 1024;

    readonly string _file;
    readonly PackEntry _manifestEntry;

    public string ModName { get; }
    public ModManifest Manifest { get; }
    public byte[] ManifestBytes { get; }
    /// <summary>Файлы мода без самого списка, пути приведены к виду Data\...</summary>
    public IReadOnlyList<PackEntry> Files { get; }
    /// <summary>Сошлись ли последние 4 байта с формулой.</summary>
    public bool TailMatches { get; }

    ScsPack(string file, PackEntry manifestEntry, IReadOnlyList<PackEntry> files, bool tailMatches)
    {
        _file = file;
        _manifestEntry = manifestEntry;
        Files = files;
        TailMatches = tailMatches;
        ModName = manifestEntry.Path;
        ManifestBytes = Read(manifestEntry);
        Manifest = ModManifest.Parse(ManifestBytes);

        var listed = Manifest.Files.ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!listed.SetEquals(files.Select(f => f.Path)))
            throw new ModException(L.F($"В пакете «{ModName}» список файлов не совпадает с содержимым"));
    }

    public static ScsPack Open(string file)
    {
        using var s = File.OpenRead(file);
        using var r = new BinaryReader(s, Encoding.Unicode);
        try
        {
            if (!r.ReadBytes(4).AsSpan().SequenceEqual("SCS\0"u8)) throw new ModException(L.T("Это не пакет .SCSPack"));
            int count = r.ReadInt32();
            if (count is < 1 or > MaxEntries) throw Damaged(L.T("число файлов"));

            PackEntry? manifest = null;
            var files = new List<PackEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            long total = 0;
            for (int i = 0; i < count; i++)
            {
                int length = r.ReadInt32();
                if (length is < 1 or > MaxPath) throw Damaged(L.T("длина пути"));
                var bytes = r.ReadBytes(length * 2);
                if (bytes.Length != length * 2) throw Damaged(L.T("путь"));
                var raw = Encoding.Unicode.GetString(bytes);
                int size = r.ReadInt32(), packed = r.ReadInt32();
                if (size is < 0 or > MaxFile || packed < 1 || packed > s.Length - s.Position) throw Damaged(L.T("размер файла"));

                var name = TryManifestName(raw);
                if (name != null)
                {
                    if (manifest != null) throw new ModException(L.T("В пакете несколько списков файлов"));
                    manifest = new(name, size, packed, s.Position);
                }
                else
                {
                    var path = ModPath.Normalize(raw);
                    if (!seen.Add(path)) throw new ModException(L.F($"Файл повторяется в пакете: {path}"));
                    files.Add(new(path, size, packed, s.Position));
                }
                total += (long)size + packed;
                s.Position += packed;
            }
            if (manifest == null) throw new ModException(L.T("В пакете нет списка файлов Import\\<мод>.xml"));
            var tail = r.ReadBytes(5);
            bool ok = tail.Length == 4 && BinaryPrimitives.ReadUInt32LittleEndian(tail) == Tail(total);
            return new(file, manifest, files, ok);
        }
        catch (EndOfStreamException e)
        {
            throw new ModException(L.T("Пакет обрывается на середине"), e);
        }
    }

    public byte[] Read(PackEntry entry)
    {
        using var s = File.OpenRead(_file);
        s.Position = entry.Offset;
        var packed = new byte[entry.PackedSize];
        s.ReadExactly(packed);
        try
        {
            using var z = new ZLibStream(new MemoryStream(packed), CompressionMode.Decompress);
            var data = new byte[entry.Size];
            // лишний байт означает, что объявленный размер неверен
            if (z.ReadAtLeast(data, data.Length, false) != data.Length || z.ReadByte() != -1) throw Damaged(entry.Path);
            return data;
        }
        catch (InvalidDataException e)
        {
            throw new ModException(L.F($"Пакет повреждён: {entry.Path}"), e);
        }
    }

    /// <summary>Собирает пакет. Пути из списка читаются через open.</summary>
    public static void Write(string file, string modName, byte[] manifestBytes, Func<string, byte[]> open)
    {
        if (!ModPath.IsSafeName(modName)) throw new ModException(L.F($"Недопустимое имя мода: «{modName}»"));
        var files = ModManifest.Parse(manifestBytes).Files;
        using var s = new FileStream(file, FileMode.CreateNew);
        using var w = new BinaryWriter(s);
        w.Write("SCS\0"u8);
        w.Write(files.Count + 1);
        long total = Add($@"Import\{modName}.xml", manifestBytes);
        foreach (var f in files) total += Add(f, open(f));
        w.Write(Tail(total));

        long Add(string path, byte[] data)
        {
            var buffer = new MemoryStream();
            using (var z = new ZLibStream(buffer, CompressionLevel.SmallestSize, true)) z.Write(data);
            if (data.Length == 0) buffer.Write([0x78, 0xDA, 0x03, 0, 0, 0, 0, 1]); // для пустого файла ZLibStream не пишет ничего
            w.Write(path.Length);
            w.Write(Encoding.Unicode.GetBytes(path));
            w.Write(data.Length);
            w.Write((int)buffer.Length);
            w.Write(buffer.GetBuffer(), 0, (int)buffer.Length);
            return data.Length + buffer.Length;
        }
    }

    static uint Tail(long total) => unchecked((uint)(2 * total));

    static string? TryManifestName(string raw)
    {
        var parts = raw.Replace('/', '\\').TrimStart('\\').Split('\\');
        if (parts.Length != 2 || !parts[0].Equals("Import", StringComparison.OrdinalIgnoreCase)
            || !parts[1].EndsWith(".xml", StringComparison.OrdinalIgnoreCase)) return null;
        var name = parts[1][..^4];
        return ModPath.IsSafeName(name) ? name : null;
    }

    static ModException Damaged(string what) => new(L.F($"Пакет повреждён: {what}"));
}
