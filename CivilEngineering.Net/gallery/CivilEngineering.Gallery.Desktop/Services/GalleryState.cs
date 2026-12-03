using System.Text.Json;
using Avalonia;
using Avalonia.Styling;
using CivilEngineering.Gallery.Shared;

namespace CivilEngineering.Gallery.Desktop.Services;

/// <summary>Language and theme of the whole window. Both are remembered between sessions unless the app runs automated.</summary>
public sealed class GalleryState
{
    private static readonly string SettingsFile = Path.Combine(
        System.Environment.GetFolderPath(System.Environment.SpecialFolder.ApplicationData), "CivilEngineering.Net", "gallery-desktop.json");

    public static GalleryState Current { get; } = new();

    private GalleryState() { }

    public GalleryLanguage Language { get; private set; }
    public bool IsDark { get; private set; }

    /// <summary>True while a smoke test or a screenshot runs: nothing is saved, nothing waits for a person.</summary>
    public bool IsAutomated { get; set; }

    /// <summary>Raised after the language or the theme changed.</summary>
    public event Action? Changed;

    public string T(LocalizedText? text) => text?.Get(Language) ?? "";

    public void Load()
    {
        try
        {
            if (!File.Exists(SettingsFile)) return;
            var s = JsonSerializer.Deserialize<Settings>(File.ReadAllText(SettingsFile));
            if (s is null) return;
            Language = s.Indonesian ? GalleryLanguage.Indonesian : GalleryLanguage.English;
            IsDark = s.Dark;
        }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
        {
            // Unreadable settings are replaced on the next save.
        }
    }

    /// <summary>Sets both without saving (command-line options).</summary>
    public void Override(GalleryLanguage language, bool dark) => (Language, IsDark) = (language, dark);

    public void SetLanguage(GalleryLanguage language)
    {
        if (language == Language) return;
        Language = language;
        Save();
        Changed?.Invoke();
    }

    public void SetDark(bool dark)
    {
        IsDark = dark;
        ApplyTheme();
        Save();
        Changed?.Invoke();
    }

    public void ApplyTheme()
    {
        if (Application.Current is { } app) app.RequestedThemeVariant = IsDark ? ThemeVariant.Dark : ThemeVariant.Light;
    }

    private void Save()
    {
        if (IsAutomated) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsFile)!);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(new Settings(Language == GalleryLanguage.Indonesian, IsDark)));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Not being able to remember the choice is not worth interrupting anyone.
        }
    }

    private sealed record Settings(bool Indonesian, bool Dark);
}
