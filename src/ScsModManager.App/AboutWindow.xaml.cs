using System.Diagnostics;
using System.Windows;
using ScsModManager.Core;

namespace ScsModManager.App;

/// <summary>Кто сделал программу и где её взять.</summary>
public static class About
{
    public const string Author = "AnaBiOS";
    public const string GitHub = "https://github.com/AnaBi0S";

    /// <summary>Страница для донатов. Если null, кнопки в окне нет.</summary>
    public static readonly string? Donate = "https://ko-fi.com/anabios";

    public static string Version => typeof(About).Assembly.GetName().Version!.ToString(3);
}

public partial class AboutWindow : Window
{
    readonly string? _donate;
    readonly Action<string> _open;

    public AboutWindow(string? donate, Action<string>? open = null)
    {
        InitializeComponent();
        _donate = donate;
        _open = open ?? (url => Process.Start(new ProcessStartInfo(url) { UseShellExecute = true })?.Dispose());
        VersionText.Text = L.F($"Версия {About.Version}");
        AuthorName.Text = About.Author;
        GitHubText.Text = About.GitHub.Replace("https://", "");
        DonateButton.Visibility = donate == null ? Visibility.Collapsed : Visibility.Visible;
    }

    void OnGitHub(object sender, RoutedEventArgs e) => _open(About.GitHub);

    void OnDonate(object sender, RoutedEventArgs e) => _open(_donate!);
}
