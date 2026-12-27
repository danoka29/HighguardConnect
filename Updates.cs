// Keeps this app up to date by itself. When it opens it asks GitHub for the newest release. A newer one is downloaded to
// the app's folder in %LOCALAPPDATA% and checked against the fingerprint GitHub gives for it. It then takes this exe's
// place: right away while nothing has been pressed yet, else the next time the app opens.
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HighguardLauncher;

/// <summary>A release on GitHub: its version, the address of its exe and that file's SHA-256.</summary>
public sealed record Release(Version Version, string Address, string Sha256);

public static class Updates
{
    const string Page = "https://github.com/danoka29/HighguardConnect/releases/latest";
    const string Newest = "https://api.github.com/repos/danoka29/HighguardConnect/releases/latest";

    static readonly Version Mine = typeof(Updates).Assembly.GetName().Version!;
    static readonly string Exe = Environment.ProcessPath!;
    static readonly string Next = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "HighguardConnect", "HighguardConnect.exe");

    /// <summary>Whether this is a release: a build without a version number stays as it is.</summary>
    static bool Released => Mine is not { Major: 0, Minor: 0 };

    static HttpClient GitHub()
    {
        var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("HighguardConnect");
        return http;
    }

    /// <summary>The newest release if it is newer than this app, else null.</summary>
    public static async Task<Release?> Newer()
    {
        if (!Released) return null;
        try
        {
            using var http = GitHub();
            http.Timeout = TimeSpan.FromSeconds(10);
            var release = JsonNode.Parse(await http.GetStringAsync(Newest));
            var exe = (release?["assets"] as JsonArray)?.FirstOrDefault(a => a?["name"]?.ToString() == "HighguardConnect.exe");
            if (exe == null || !Version.TryParse(release!["tag_name"]?.ToString().TrimStart('v'), out var version) || version <= Mine) return null;
            return new Release(version, exe["browser_download_url"]?.ToString() ?? "", exe["digest"]?.ToString().Replace("sha256:", "") ?? "");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }

    /// <summary>Downloads a release. False when that didn't work, or when the file isn't the one GitHub names.</summary>
    public static async Task<bool> Get(Release release, Action<int> percent)
    {
        var part = Next + ".part";
        try
        {
            if (Newest.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                && !release.Address.StartsWith("https://github.com/danoka29/HighguardConnect/releases/download/", StringComparison.OrdinalIgnoreCase))
                return false;
            if (release.Sha256.Length != 64 || !release.Sha256.All(char.IsAsciiHexDigit)) return false;
            if (!Replaceable()) return false;
            Directory.CreateDirectory(Path.GetDirectoryName(Next)!);
            using var http = GitHub();
            using var limit = new CancellationTokenSource(TimeSpan.FromMinutes(15));
            using var answer = await http.GetAsync(release.Address, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            answer.EnsureSuccessStatusCode();
            var size = answer.Content.Headers.ContentLength ?? 0;
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var from = await answer.Content.ReadAsStreamAsync(limit.Token))
            await using (var to = File.Create(part))
            {
                var buffer = new byte[1 << 17];
                long done = 0;
                for (int read; (read = await from.ReadAsync(buffer, limit.Token)) > 0;)
                {
                    await to.WriteAsync(buffer.AsMemory(0, read), limit.Token);
                    hash.AppendData(buffer, 0, read);
                    done += read;
                    if (size > 0) percent((int)(done * 100 / size));
                }
            }
            if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(release.Sha256, StringComparison.OrdinalIgnoreCase)) { File.Delete(part); return false; }
            File.Move(part, Next, true);
            return true;
        }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or InvalidOperationException or IOException or UnauthorizedAccessException) { return false; }
    }

    static bool IsElevated()
    {
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch { return false; }
    }

    /// <summary>Whether this exe can be replaced: its folder can be written to, and it is not running elevated.</summary>
    static bool Replaceable()
    {
        if (IsElevated()) return false;
        try { using var test = new FileStream(Exe + ".part", FileMode.Create, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Starts a newer version that was downloaded, which takes this one's place: true when this app has to close
    /// for it. Not while this app is open a second time, running elevated, or still has an administrator run for voice chat.</summary>
    public static bool HandOver()
    {
        try
        {
            if (!Released || IsElevated() || !File.Exists(Next)) return false;
            if (!Version.TryParse(FileVersionInfo.GetVersionInfo(Next).FileVersion, out var next) || next <= Mine) { File.Delete(Next); return false; }
            if (Process.GetProcessesByName(Path.GetFileNameWithoutExtension(Exe)).Length > 1 || !Replaceable()) return false;
            AllowSetForegroundWindow(-1);
            Process.Start(new ProcessStartInfo(Next) { UseShellExecute = false, ArgumentList = { "--replace", Exe, Environment.ProcessId.ToString() } });
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception) { return false; }
    }

    /// <summary>Run by the new version from where it was downloaded: waits until the old one has closed, copies itself to
    /// its place and opens there. When that fails the old one opens again, to stay for now.</summary>
    public static void Replace(string old, int process)
    {
        if (string.IsNullOrWhiteSpace(old) || !old.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return;
        try { using var app = Process.GetProcessById(process); app.WaitForExit(20000); }
        catch (ArgumentException) { }   // closed already
        var replaced = false;
        for (var tries = 0; tries < 20 && !replaced; ++tries)
            try
            {
                File.Copy(Exe, old + ".part", true);
                File.Move(old + ".part", old, true);
                replaced = true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Thread.Sleep(500); }
        if (!replaced) try { File.Delete(old + ".part"); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        AllowSetForegroundWindow(-1);
        var start = new ProcessStartInfo(old) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(old)! };
        if (!replaced) start.ArgumentList.Add("--stay");
        Process.Start(start);
    }

    /// <summary>Downloads the newest version in the browser: for when the app can't do it itself.</summary>
    public static void Download() => Process.Start(new ProcessStartInfo($"{Page}/download/HighguardConnect.exe") { UseShellExecute = true });

    [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int process);   // the new window comes to the front
}
