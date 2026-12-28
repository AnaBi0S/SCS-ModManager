using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace ScsModManager.Core;

/// <summary>Предел чёткости участка земли. Unknown - незнакомая версия exe, её менять нельзя.</summary>
public enum GroundDetail { Unknown, Game, Full, Extra }

/// <summary>Шесть чисел шейдера земли. Диапазоны проверены в ground_mod.ps1.</summary>
public sealed record ShaderLook(double Sharpen, double Contrast, double Detail, double Relief, double Saturation, double Brightness)
{
    public static readonly ShaderLook Soft = new(0.20, 0.15, 0.50, 0.70, 1.02, 1.02);
    public static readonly ShaderLook Normal = new(0.35, 0.25, 0.80, 0.90, 1.05, 1.03);
    public static readonly ShaderLook Strong = new(0.55, 0.35, 1.10, 1.25, 1.08, 1.03);
}

/// <summary>Состояние правок в папке игры.</summary>
/// <param name="Look">null - шейдеры оригинальные.</param>
/// <param name="Problem">Почему правки недоступны.</param>
public sealed record TweakState(GroundDetail Detail, ShaderLook? Look, string? Problem);

/// <summary>
/// Единственные правки внутри папки игры: чёткость земли в exe и вставка в четыре шейдера.
/// Байты и смещения проверены в игре, таблица в docs/GAME_NOTES.md, соседние байты проверяются до любого изменения.
/// </summary>
public static class GameTweaks
{
    sealed record Site(int At, string Before, string Game, string Full, string After, string? Extra = null);
    sealed record Exe(string Name, long Length, Site[] Sites);

    static readonly Exe[] Exes =
    [
        new(GameInstall.BaseExe, 35456330,
        [
            new(0x2E5051, "9F82DDFF", "85C0", "EB0B", "7D0433C0"),
            new(0x2E505F, "037E05B8", "03", "02", "00000083"),
            new(0x3CE2EB, "95C08D4F", "08", "09", "88865001"),
            new(0x3CD35D, "9F0C00B9", "0B", "0D", "0000002B"),
        ]),
        new(GameInstall.DestinationsExe, 34932258,
        [
            new(0x2F9C91, "3F6CDCFF", "85C0", "EB0B", "7D0433C0"),
            new(0x2F9C9F, "047E05B8", "04", "03", "00000083"),
            new(0x3F6A74, "95C08D4F", "08", "09", "55888650", "0A"),
            new(0x3F6C54, "95C08D4B", "08", "09", "55888650", "0A"),
            new(0x3F5A6D, "B70A00B9", "0B", "0D", "0000002B"),
        ]),
    ];

    // Хеши оригиналов EA: чужие шейдеры не трогаем
    static readonly Dictionary<string, string> Shaders = new()
    {
        ["Terrain.fx"] = "02800BE868426999B4AE6F90028E0430803DD1552705167494C40A40745FDC59",
        ["TerrainA.fx"] = "65C1E94DF962A718B237AD2E6C6BF6B1AAAC21E7E37C14619677C4B5DBB72F17",
        ["BlinnUnderWater.fx"] = "8D4E4C6C8C16B28BA02A51232C45C28700B7C900D2EE01368DA6C6682DC7B530",
        ["BlinnUnderWaterA.fx"] = "334F8843E676A46CD88D2D7C7247A3328E2E5E219A1C740D40575A21249E26D3",
    };
    static readonly string[] Settings = ["HD_SHARPEN", "HD_CONTRAST", "HD_DETAIL", "HD_RELIEF", "HD_SATURATION", "HD_BRIGHTNESS"];
    static readonly Encoding Latin = Encoding.Latin1; // байт в байт, комментарии EA не портятся
    const string Anchor = "// fragment shader\r\nfloat4", Mark = "// HD GROUND settings";

    static string ShaderPath(string root, string name) => Path.Combine(root, "Data", "Graphics", "DXEffects", name);

    public static TweakState Read(string root)
    {
        var problems = new List<string>();
        var details = new List<GroundDetail>();
        foreach (var exe in Exes)
        {
            var file = Path.Combine(root, exe.Name);
            if (!File.Exists(file)) continue;
            var state = DetectExe(exe, File.ReadAllBytes(file));
            if (state == GroundDetail.Unknown) problems.Add(L.F($"{exe.Name}: незнакомая версия"));
            else details.Add(state);
        }
        ShaderLook? look = null;
        foreach (var (name, hash) in Shaders)
        {
            var file = ShaderPath(root, name);
            var bytes = File.Exists(file) ? File.ReadAllBytes(file) : [];
            if (Unpatch(name, bytes) == null) problems.Add(L.F($"{name}: незнакомая версия"));
            else if (Hash(bytes) != hash) look = LookOf(bytes);
        }
        var detail = problems.Count > 0 || details.Count == 0 ? GroundDetail.Unknown : details.Max();
        return new(detail, look, problems.Count == 0 ? null : string.Join(". ", problems));
    }

    /// <summary>Новое содержимое файлов, которые надо изменить. Сам ничего не пишет.</summary>
    /// <param name="look">null - оригинальные шейдеры.</param>
    public static IReadOnlyList<GameFileChange> Plan(string root, GroundDetail detail, ShaderLook? look)
    {
        if (detail == GroundDetail.Unknown) throw new ArgumentException(L.T("Не выбрана чёткость"), nameof(detail));
        var changes = new List<GameFileChange>();
        foreach (var exe in Exes)
        {
            var file = Path.Combine(root, exe.Name);
            if (!File.Exists(file)) continue;
            var now = File.ReadAllBytes(file);
            if (DetectExe(exe, now) == GroundDetail.Unknown) throw new ModException(L.F($"{exe.Name}: незнакомая версия файла, ничего не изменено"));
            Add(file, now, SetExe(exe, now, GroundDetail.Game), SetExe(exe, now, detail));
        }
        foreach (var name in Shaders.Keys)
        {
            var file = ShaderPath(root, name);
            var now = File.Exists(file) ? File.ReadAllBytes(file) : [];
            var original = Unpatch(name, now) ?? throw new ModException(L.F($"{name}: незнакомая версия файла, ничего не изменено"));
            Add(file, now, original, look == null ? original : Patch(original, look));
        }
        return changes;

        void Add(string file, byte[] now, byte[] original, byte[] wanted)
        {
            if (!now.AsSpan().SequenceEqual(wanted)) changes.Add(new(file, now, original, wanted));
        }
    }

    static GroundDetail DetectExe(Exe exe, byte[] data)
    {
        if (data.Length != exe.Length) return GroundDetail.Unknown;
        foreach (var level in new[] { GroundDetail.Game, GroundDetail.Full, GroundDetail.Extra })
            if (exe.Sites.All(s => Matches(data, s, Value(s, level)))) return level;
        return GroundDetail.Unknown;
    }

    static string Value(Site s, GroundDetail level) => level switch
    {
        GroundDetail.Game => s.Game,
        GroundDetail.Extra => s.Extra ?? s.Full,
        _ => s.Full,
    };

    static bool Matches(byte[] data, Site s, string value)
    {
        var want = Convert.FromHexString(s.Before + value + s.After);
        return data.AsSpan(s.At - s.Before.Length / 2, want.Length).SequenceEqual(want);
    }

    static byte[] SetExe(Exe exe, byte[] data, GroundDetail level)
    {
        var result = (byte[])data.Clone();
        foreach (var s in exe.Sites) Convert.FromHexString(Value(s, level)).CopyTo(result, s.At);
        return result;
    }

    static string Insert(string original, ShaderLook look)
    {
        var text = Resource("hd_ground.fxh") + (original.Contains("NormalSampler, fragment.texCoord") ? Resource("hd_normal.fxh") : "");
        double[] values = [look.Sharpen, look.Contrast, look.Detail, look.Relief, look.Saturation, look.Brightness];
        for (int i = 0; i < Settings.Length; i++)
        {
            int from = text.IndexOf($"#define {Settings[i]} ", StringComparison.Ordinal) + Settings[i].Length + 9;
            text = text[..from] + values[i].ToString("0.00", CultureInfo.InvariantCulture) + text[text.IndexOf('\r', from)..];
        }
        return text;
    }

    static string Resource(string name)
    {
        using var s = typeof(GameTweaks).Assembly.GetManifestResourceStream(name)!;
        return new StreamReader(s, Latin).ReadToEnd().ReplaceLineEndings("\r\n").TrimEnd() + "\r\n\r\n";
    }

    static byte[] Patch(byte[] original, ShaderLook look)
    {
        var lines = Latin.GetString(original).Split("\r\n").ToList();
        var normal = lines.FindIndex(l => l.Contains("tex2D( NormalSampler, fragment.texCoord )"));
        if (normal >= 0) lines[normal] = lines[normal][..lines[normal].IndexOf('=')] + "= hdNormal( NormalSampler, fragment.texCoord );";
        var diffuse = lines.FindIndex(l => l.Contains("diffuse = tex2D( DiffuseSampler, "));
        var uv = lines[diffuse].Contains("diffuseTC") ? "diffuseTC" : "texCoord";
        lines.Insert(diffuse + 1, $"\tdiffuse.rgb = hdGround( DiffuseSampler, fragment.{uv} );");
        var text = string.Join("\r\n", lines);
        return Latin.GetBytes(text.Insert(text.IndexOf(Anchor, StringComparison.Ordinal), Insert(Latin.GetString(original), look)));
    }

    /// <summary>Возвращает оригинал EA из нашего файла или null, если файл не наш и не оригинал.</summary>
    static byte[]? Unpatch(string name, byte[] data)
    {
        if (Hash(data) == Shaders[name]) return data;
        var text = Latin.GetString(data);
        int from = text.IndexOf(Mark, StringComparison.Ordinal), to = text.IndexOf(Anchor, StringComparison.Ordinal);
        if (from < 0 || to < from) return null;
        from = text.LastIndexOf("//=", from, StringComparison.Ordinal);
        var lines = text.Remove(from, to - from).Split("\r\n").ToList();
        lines.RemoveAll(l => l.StartsWith("\tdiffuse.rgb = hdGround(", StringComparison.Ordinal));
        // Две формы одной строки в разных шейдерах EA, верную укажет хеш
        foreach (var form in new[] { "2.0 * half3( tex2D( NormalSampler, fragment.texCoord ).agb ) + -1.0;", "2.0 * tex2D( NormalSampler, fragment.texCoord ).agb + -1.0;" })
        {
            var original = Latin.GetBytes(string.Join("\r\n", lines).Replace("hdNormal( NormalSampler, fragment.texCoord );", form));
            if (Hash(original) == Shaders[name]) return original;
        }
        return null;
    }

    static ShaderLook LookOf(byte[] data)
    {
        var text = Latin.GetString(data);
        var v = Settings.Select(s =>
        {
            int from = text.IndexOf($"#define {s} ", StringComparison.Ordinal) + s.Length + 9;
            return double.TryParse(text[from..text.IndexOf('\r', from)], CultureInfo.InvariantCulture, out var n) ? n : 0;
        }).ToArray();
        return new(v[0], v[1], v[2], v[3], v[4], v[5]);
    }

    static string Hash(byte[] data) => Convert.ToHexString(SHA256.HashData(data));
}

/// <param name="Now">Что лежало на диске, когда составляли план.</param>
/// <param name="Original">Оригинал EA, его копия кладётся в хранилище до изменения.</param>
public sealed record GameFileChange(string File, byte[] Now, byte[] Original, byte[] Wanted);
