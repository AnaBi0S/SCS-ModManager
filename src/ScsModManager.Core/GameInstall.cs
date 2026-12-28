using System.Diagnostics;
using Microsoft.Win32;

namespace ScsModManager.Core;

/// <summary>Где лежит игра и её папки.</summary>
public sealed record GameInstall(string Root)
{
    public const string BaseExe = "SimCitySocieties.exe", DestinationsExe = "SCSDestinations.exe";

    public bool HasDestinations => File.Exists(Path.Combine(Root, DestinationsExe));

    /// <summary>Что запускать: дополнение, если оно есть.</summary>
    public string Exe => Path.Combine(Root, HasDestinations ? DestinationsExe : BaseExe);

    /// <summary>Папка модов. Файлы отсюда важнее файлов игры.</summary>
    public static string ModsRoot => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SimCity Societies");

    public static bool IsGameFolder(string dir) =>
        Directory.Exists(Path.Combine(dir, "Data"))
        && (File.Exists(Path.Combine(dir, DestinationsExe)) || File.Exists(Path.Combine(dir, BaseExe)));

    /// <summary>Сначала папка, которую записал установщик EA, затем корни дисков и обычные места, на одну папку вглубь.</summary>
    public static IReadOnlyList<GameInstall> Find()
    {
        var places = DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name).ToList();
        foreach (var root in places.ToArray())
            places.AddRange([Path.Combine(root, "Games"), Path.Combine(root, "Program Files (x86)", "Electronic Arts"),
                Path.Combine(root, "Program Files (x86)", "EA Games"), Path.Combine(root, "Program Files", "Electronic Arts"),
                Path.Combine(root, "Program Files", "EA Games"), Path.Combine(root, "Program Files (x86)", "Steam", "steamapps", "common"),
                Path.Combine(root, "SteamLibrary", "steamapps", "common"), Path.Combine(root, "Program Files (x86)", "Origin Games"), Path.Combine(root, "Origin Games")]);
        return [.. Registered().Concat(FindIn(places)).DistinctBy(g => g.Root, StringComparer.OrdinalIgnoreCase)];
    }

    static List<GameInstall> Registered()
    {
        var found = new List<GameInstall>();
        try
        {
            using var hive = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32);
            using var maker = hive.OpenSubKey(@"SOFTWARE\Electronic Arts");
            foreach (var name in maker?.GetSubKeyNames().Where(n => n.StartsWith("SimCity Societies", StringComparison.OrdinalIgnoreCase)) ?? [])
            {
                using var key = maker!.OpenSubKey(name);
                if (key?.GetValue("Install Dir") is string dir && dir.Trim() != "" && Path.TrimEndingDirectorySeparator(dir.Trim()) is var root && IsGameFolder(root)) found.Add(new(root));
            }
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { } // найдём перебором папок
        return found;
    }

    public static IReadOnlyList<GameInstall> FindIn(IEnumerable<string> places)
    {
        var options = new EnumerationOptions { IgnoreInaccessible = true };
        return [.. places.Where(Directory.Exists)
            .SelectMany(p => Directory.EnumerateDirectories(p, "*", options))
            .Where(IsGameFolder)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(p => new GameInstall(p))];
    }

    public static bool IsRunning()
    {
        foreach (var exe in new[] { BaseExe, DestinationsExe })
        {
            var found = Process.GetProcessesByName(Path.GetFileNameWithoutExtension(exe));
            foreach (var p in found) p.Dispose();
            if (found.Length > 0) return true;
        }
        return false;
    }
}
