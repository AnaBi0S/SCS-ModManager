using System.Diagnostics;
using System.Windows;
using ScsModManager.Core;

namespace ScsModManager.App;

public partial class App : Application
{
    /// <summary>По этому имени установщик узнаёт, что программа открыта.</summary>
    readonly Mutex _running = new(false, "ScsModManager");

    /// <summary>В тестах false: обычный запуск открыл бы настоящие моды и взял язык из настроек пользователя.</summary>
    public bool StartsManager { get; init; } = true;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if (!StartsManager) return;
        Exit += (_, _) => _running.Dispose();
        var store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScsModManager");
        var settings = new Settings(store);
        L.IsEnglish = settings.LoadEnglish() ?? System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ru";
        var model = new MainViewModel(new ModLibrary(GameInstall.ModsRoot, store), settings.LoadGame() ?? GameInstall.Find().FirstOrDefault(),
            GameInstall.IsRunning, g => Process.Start(new ProcessStartInfo(g.Exe) { WorkingDirectory = g.Root, UseShellExecute = true })?.Dispose(),
            file => Process.Start("explorer.exe", $"/select,\"{file}\"")?.Dispose());
        var window = new MainWindow(model, settings);
        window.Show();
        // Выбор приходит из списка в самом окне, поэтому меняем окно, когда список закончит работу
        model.LanguageChosen += english => Dispatcher.BeginInvoke(() =>
        {
            window = window.Reopen(english);
            settings.SaveEnglish(english);
        });
    }
}

/// <summary>Папка игры, выбранная вручную, и язык окна.</summary>
public sealed class Settings(string store)
{
    string FilePath => Path.Combine(store, "game.txt");

    public GameInstall? LoadGame()
    {
        try
        {
            var dir = File.Exists(FilePath) ? File.ReadAllText(FilePath).Trim() : "";
            return dir != "" && GameInstall.IsGameFolder(dir) ? new(dir) : null;
        }
        catch (IOException) { return null; }
    }

    string LanguagePath => Path.Combine(store, "language.txt");

    /// <summary>null, если язык ещё не выбирали.</summary>
    public bool? LoadEnglish()
    {
        try { return File.Exists(LanguagePath) ? File.ReadAllText(LanguagePath).Trim() == "en" : null; }
        catch (IOException) { return null; }
    }

    public void SaveEnglish(bool english)
    {
        Directory.CreateDirectory(store);
        File.WriteAllText(LanguagePath, english ? "en" : "ru");
    }

    public void SaveGame(GameInstall game)
    {
        Directory.CreateDirectory(store);
        File.WriteAllText(FilePath, game.Root);
    }
}
