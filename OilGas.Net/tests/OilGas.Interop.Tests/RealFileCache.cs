using System.Net.Http;
using Xunit.Abstractions;

namespace OilGas.Interop.Tests;

/// <summary>
/// On-demand download of third-party real files that are not committed (GPL-3 or too large), pinned to fixed commit URLs and cached
/// in <c>%TEMP%/oilgas-real-files</c>. Returns null (the test then logs "Skipped" and returns) when offline or when
/// <c>OILGAS_OFFLINE=1</c>. Tests using it carry <c>[Trait("Category","Network")]</c>.
/// </summary>
internal static class RealFileCache
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    public static bool Offline => Environment.GetEnvironmentVariable("OILGAS_OFFLINE") == "1";

    public static string Root => Path.Combine(Path.GetTempPath(), "oilgas-real-files");

    /// <summary>Download (or reuse) each (cache-relative path, URL) pair; returns the cache folder, or null to skip.</summary>
    public static async Task<string?> TryGetAsync(string folder, IEnumerable<(string Rel, string Url)> files, ITestOutputHelper output)
    {
        if (Offline) { output.WriteLine("Skipped: OILGAS_OFFLINE=1"); return null; }
        string dir = Path.Combine(Root, folder);
        try
        {
            foreach (var (rel, url) in files)
            {
                string path = Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar));
                if (File.Exists(path) && new FileInfo(path).Length > 0) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                var bytes = await Http.GetByteArrayAsync(url);
                string tmp = path + ".part";
                await File.WriteAllBytesAsync(tmp, bytes);
                File.Move(tmp, path, true);
            }
            return dir;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            output.WriteLine($"Skipped (offline): {ex.Message}");
            return null;
        }
    }

    /// <summary>Single-file variant; returns the file path or null to skip.</summary>
    public static async Task<string?> TryGetAsync(string folder, string rel, string url, ITestOutputHelper output) =>
        await TryGetAsync(folder, [(rel, url)], output) is { } dir ? Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar)) : null;
}
