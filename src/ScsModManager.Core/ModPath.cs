namespace ScsModManager.Core;

/// <summary>Ошибка, текст которой можно показать пользователю как есть.</summary>
public class ModException(string message, Exception? inner = null) : Exception(message, inner);

/// <summary>Пути внутри модов приходят из чужих файлов, поэтому проверяются до любого обращения к диску.</summary>
public static class ModPath
{
    static readonly string[] Known = ["Data", "DataXP1", "Localization"];
    static readonly char[] Forbidden = [.. Path.GetInvalidFileNameChars()];

    /// <summary>
    /// Приводит путь к виду Data\...: без ведущего \, с обратными чертами. Опасные пути отклоняет.
    /// Верхняя папка бывает и другой (старые моды кладут Height Maps и документацию), запрещена только служебная Import.
    /// </summary>
    public static string Normalize(string raw)
    {
        var path = raw.Trim().Replace('/', '\\');
        // Снимается ровно одна черта: \\server\share должен остаться недопустимым
        var parts = (path.StartsWith('\\') ? path[1..] : path).Split('\\');
        if (parts.Length < 2) throw Bad(raw);
        foreach (var p in parts)
            if (!IsSafeName(p)) throw Bad(raw);
        if (parts[0].Equals("Import", StringComparison.OrdinalIgnoreCase)) throw Bad(raw);
        parts[0] = Known.FirstOrDefault(r => r.Equals(parts[0], StringComparison.OrdinalIgnoreCase)) ?? parts[0];
        return string.Join('\\', parts);
    }

    /// <summary>Имя одного файла или папки, без пути. Windows отбрасывает точки и пробелы в конце, поэтому они запрещены.</summary>
    public static bool IsSafeName(string name) =>
        name.Length is > 0 and <= 200
        && name.IndexOfAny(Forbidden) < 0
        && name[^1] is not ('.' or ' ')
        && !IsDevice(name);

    /// <summary>Файлы, которые игра или Windows могут выполнить.</summary>
    public static bool IsCode(string path) =>
        Path.GetExtension(path).ToLowerInvariant() is ".cs" or ".csproj" or ".dll" or ".exe" or ".bat" or ".cmd" or ".ps1" or ".vbs" or ".js";

    static bool IsDevice(string name)
    {
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL"
            || (stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3]));
    }

    static ModException Bad(string raw) => new(L.F($"Недопустимый путь в моде: «{raw}»"));
}
