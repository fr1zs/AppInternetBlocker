using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;

namespace AppInternetBlocker;

public record UpdateCheckResult(
    bool IsUpdateAvailable,
    string CurrentVersion,
    string LatestVersion,
    string? DownloadUrl,
    string? ErrorMessage = null);

public static class UpdateManager
{
    private const string RepoOwner = "fr1zs";
    private const string RepoName = "AppInternetBlocker";

    private static readonly HttpClient Http = CreateHttpClient();

    private static HttpClient CreateHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("AppInternetBlocker");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    public static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version;
            return v is null ? new Version(1, 0, 0) : new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    public static string CurrentVersionString => $"v{CurrentVersion.Major}.{CurrentVersion.Minor}.{CurrentVersion.Build}";

    public static async Task<UpdateCheckResult> CheckForUpdateAsync()
    {
        string url = $"https://api.github.com/repos/{RepoOwner}/{RepoName}/releases/latest";

        try
        {
            using var response = await Http.GetAsync(url);

            if (response.StatusCode == HttpStatusCode.NotFound)
            {
                return new UpdateCheckResult(false, CurrentVersionString, CurrentVersionString, null,
                    "No releases published on GitHub yet.");
            }

            response.EnsureSuccessStatusCode();

            using var stream = await response.Content.ReadAsStreamAsync();
            using var doc = await JsonDocument.ParseAsync(stream);
            var root = doc.RootElement;

            string tag = root.GetProperty("tag_name").GetString() ?? "";
            string cleanTag = tag.Trim().TrimStart('v', 'V');

            if (!Version.TryParse(cleanTag, out var latestParsed))
            {
                return new UpdateCheckResult(false, CurrentVersionString, tag, null,
                    $"Could not parse release tag '{tag}'.");
            }

            var latest = new Version(latestParsed.Major, latestParsed.Minor, Math.Max(0, latestParsed.Build));
            string latestText = $"v{latest.Major}.{latest.Minor}.{latest.Build}";

            string? exeUrl = null;
            if (root.TryGetProperty("assets", out var assets))
            {
                foreach (var asset in assets.EnumerateArray())
                {
                    string name = asset.GetProperty("name").GetString() ?? "";
                    if (name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    {
                        exeUrl = asset.GetProperty("browser_download_url").GetString();
                        if (name.Equals("AppInternetBlocker.exe", StringComparison.OrdinalIgnoreCase))
                            break;
                    }
                }
            }

            bool hasUpdate = latest > CurrentVersion && !string.IsNullOrEmpty(exeUrl);
            string? note = latest > CurrentVersion && string.IsNullOrEmpty(exeUrl)
                ? $"Release {latestText} found, but it has no .exe asset attached."
                : null;

            return new UpdateCheckResult(hasUpdate, CurrentVersionString, latestText, exeUrl, note);
        }
        catch (Exception ex)
        {
            return new UpdateCheckResult(false, CurrentVersionString, CurrentVersionString, null,
                $"Update check failed: {ex.Message}");
        }
    }

    public static async Task DownloadAndInstallAsync(string downloadUrl, IProgress<int>? progress = null)
    {
        string currentExe = Environment.ProcessPath
            ?? throw new InvalidOperationException("Cannot locate running executable.");

        string tempExe = Path.Combine(Path.GetTempPath(), "AppInternetBlocker_update.exe");
        string batPath = Path.Combine(Path.GetTempPath(), "AppInternetBlocker_updater.cmd");

        // Download new .exe with progress reporting
        using (var response = await Http.GetAsync(downloadUrl, HttpCompletionOption.ResponseHeadersRead))
        {
            response.EnsureSuccessStatusCode();
            long? totalBytes = response.Content.Headers.ContentLength;

            await using var contentStream = await response.Content.ReadAsStreamAsync();
            await using var fileStream = new FileStream(tempExe, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true);

            byte[] buffer = new byte[81920];
            long totalRead = 0;
            int bytesRead;

            while ((bytesRead = await contentStream.ReadAsync(buffer)) > 0)
            {
                await fileStream.WriteAsync(buffer.AsMemory(0, bytesRead));
                totalRead += bytesRead;

                if (totalBytes is > 0)
                {
                    progress?.Report((int)(totalRead * 100 / totalBytes.Value));
                }
            }
        }

        // Write self-deleting swap script that waits for this PID to exit, replaces the .exe, and relaunches
        int pid = Environment.ProcessId;
        string script = $"""
            @echo off
            setlocal
            :waitloop
            tasklist /FI "PID eq {pid}" 2>nul | find "{pid}" >nul
            if not errorlevel 1 (
                timeout /t 1 /nobreak >nul
                goto waitloop
            )
            :moveloop
            move /Y "{tempExe}" "{currentExe}" >nul 2>&1
            if errorlevel 1 (
                timeout /t 1 /nobreak >nul
                goto moveloop
            )
            start "" "{currentExe}"
            del "%~f0"
            """;

        await File.WriteAllTextAsync(batPath, script);

        Process.Start(new ProcessStartInfo("cmd.exe", $"/C \"{batPath}\"")
        {
            UseShellExecute = false,
            CreateNoWindow = true
        });
    }
}