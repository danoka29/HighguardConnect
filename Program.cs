// Highguard Connect: joins a private Highguard server.
//
// It gets this PC ready (trusts the server's certificate, points the game's two server names at the server), tells the
// server your Steam name and starts Highguard through Steam. Nothing in the game is changed or added. Voice chat's
// address leads to the server only while the game runs (VoiceAddress.cs).
//
// Command line: whoami | find [ADDRESS] | game [FOLDER] | cpp-files [FOLDER] | check [ADDRESS], and --admin ... for what
// the window asks Windows to run as administrator (Admin below).
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Avalonia;
using Microsoft.Win32;

namespace HighguardLauncher;

public static class Program
{
    public const string SteamAppId = "4128260";
    public const string Marker = "# highguard-connect";
    public static readonly string[] ServiceNames = { "queue.retail.wle-services.net", "bluejay-prod1-b.nakama.wle-services.net" };
    public const int LobbyPort = 17350;

    static readonly string Home = AppContext.BaseDirectory;
    public static string SettingsFile => Path.Combine(Home, "connect.settings.json");

    [STAThread]
    public static int Main(string[] args)
    {
        if (args.Length >= 2 && args[0] == "--admin") return Admin(args[1], args[2..]);
        if (args.Length == 3 && args[0] == "--replace") { Updates.Replace(args[1], int.Parse(args[2])); return 0; }
        if (args.Length >= 1 && args[0] == "whoami")
        {
            Console.WriteLine(Steam.Account() is { } a ? $"Steam on this PC is signed in as {a.Name}" : "no Steam account found on this PC");
            Console.WriteLine($"found: {Steam.Why}");
            return 0;
        }
        if (args.Length >= 1 && args[0] == "find")
        {
            // The servers the window would list (find ADDRESS also asks that address, e.g. this PC's own).
            var found = HostFinder.Find(args.Length > 1 ? args[1] : null, includeSelf: args.Length > 1).Result;
            foreach (var host in found) Console.WriteLine($"{host.Host}'s server ({host.Address}), {host.Online} in the lobby");
            if (found.Count == 0) Console.WriteLine("no server found");
            return found.Count > 0 ? 0 : 1;
        }
        if (args.Length >= 1 && args[0] == "game")
        {
            // Where the app finds Highguard and how Play starts it (game FOLDER: what that folder would give).
            Console.WriteLine($"through Steam: {Game.SteamFolder() ?? "not found"}");
            Console.WriteLine($"the folder chosen: {Game.ChosenFolder() ?? (Settings.Load().GameFolder is { Length: > 0 } f ? $"no Highguard in {f}" : "none")}");
            Console.WriteLine($"Play starts it {(Game.Installed() ? Game.HowItStarts() : "nowhere: not found")}");
            if (args.Length > 1) Console.WriteLine($"{args[1]}: {Game.Usable(args[1]) ?? "no Highguard there"}");
            return Game.Installed() ? 0 : 1;
        }
        if (args.Length >= 1 && args[0] == "cpp-files")
        {
            // Microsoft's C++ files as Windows would load them for the game (cpp-files FOLDER: from that folder).
            var broken = CppFiles.Broken(args.Length > 1 ? args[1] : null);
            Console.WriteLine(broken.Count == 0 ? "all there" : $"missing or broken: {string.Join(", ", broken)}");
            return broken.Count;
        }
        if (args.Length >= 1 && args[0] == "check-files") { var issues = GameIntegrity.FindIssues(args.Length > 1 ? args[1] : (Game.Folder() ?? "")); Console.WriteLine(issues.Count == 0 ? "clean" : "modified: " + string.Join(", ", issues)); return issues.Count; }
        if (args.Length >= 1 && args[0] == "check") return Print(Checklist.ForJoining(args.Length > 1 ? args[1] : null, Settings.Load().Name).Result);
        // A newer version that was downloaded before takes over now (--stay: it just tried and couldn't).
        var stay = args is ["--stay"];
        if (!stay && Updates.HandOver()) return 0;
        App.Stay = stay;
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return 0;
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();

    /// <summary>The checklist the window shows, as text.</summary>
    static int Print(List<Check> checks)
    {
        foreach (var c in checks) Console.WriteLine($"{(c.Ok ? "OK " : c.Warning ? "WRN" : "-- ")} {c.Text}{(c.Ok || c.Fix == null ? "" : "  [the app can fix this]")}");
        return checks.All(c => c.Ok || c.Warning) ? 0 : 1;
    }

    // ------------------------------------------------------------------ run as administrator

    public const int ExitHostsDenied = 10;
    public const int ExitCertStoreDenied = 11;
    public const int ExitCertVerifyFailed = 12;
    public const int ExitBadArgs = 13;

    sealed class AdminStageException(int code, string message, Exception? inner = null) : Exception(message, inner)
    {
        public int Code { get; } = code;
    }

    /// <summary>What needs an administrator: the hosts file and the certificate.</summary>
    static int Admin(string what, string[] more)
    {
        try
        {
            switch (what)
            {
                case "hosts-set":
                    try { Hosts.Set(IPAddress.Parse(more[0]).ToString(), Marker, ServiceNames); }
                    catch (Exception e) when (e is UnauthorizedAccessException or IOException) { throw new AdminStageException(ExitHostsDenied, e.Message, e); }
                    break;
                case "hosts-clear":
                    try { Hosts.Clear(Marker); }
                    catch (Exception e) when (e is UnauthorizedAccessException or IOException) { throw new AdminStageException(ExitHostsDenied, e.Message, e); }
                    break;
                case "prepare": Prepare(more[0], more[1]); break;
                case "keep":
                    // Not on this thread: it has no window, so Windows' notice that it shuts down would never arrive.
                    Task.Run(() => VoiceAddress.Run(more[0], int.Parse(more[1]), more[2], more[3])).GetAwaiter().GetResult();
                    break;
                case "undo":
                    VoiceAddress.TakeBack();
                    try { Hosts.Clear(Marker); }
                    catch (Exception e) when (e is UnauthorizedAccessException or IOException) { throw new AdminStageException(ExitHostsDenied, e.Message, e); }
                    try { Certificate.ForgetForPc(ServiceNames); }
                    catch (Exception e) when (e is CryptographicException or UnauthorizedAccessException) { throw new AdminStageException(ExitCertStoreDenied, e.Message, e); }
                    break;
                default: return 2;
            }
            return 0;
        }
        catch (Exception e)
        {
            try
            {
                var log = Path.Combine(Path.GetTempPath(), $"highguard-connect-admin-{Guid.NewGuid():N}.txt");
                using var f = new FileStream(log, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                using var w = new StreamWriter(f);
                w.Write(e.ToString());
            }
            catch (Exception) { }
            return e is AdminStageException se ? se.Code : 1;
        }
    }

    /// <summary>Trusts the server's certificate on this PC and points the game's two names at the server. A certificate
    /// that covers anything else, or does not match the listed fingerprint for a public server, is refused.</summary>
    public static void Prepare(string address, string certificateFile)
    {
        string ip, pem;
        try
        {
            ip = IPAddress.Parse(address).ToString();
            pem = File.ReadAllText(certificateFile);
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
        {
            throw new AdminStageException(ExitBadArgs, e.Message, e);
        }
        var (ok, reason) = Listed.CheckFit(ip, pem, voice: false).GetAwaiter().GetResult();
        if (!ok) throw new AdminStageException(ExitCertVerifyFailed, reason ?? "the server's certificate could not be verified");
        using var certificate = Certificate.Parse(pem);
        if (!Certificate.IsFor(certificate, ServiceNames)) throw new AdminStageException(ExitCertVerifyFailed, "the server's certificate is for more than the game");
        try { Certificate.TrustForPc(certificate); }
        catch (Exception e) when (e is CryptographicException or UnauthorizedAccessException) { throw new AdminStageException(ExitCertStoreDenied, e.Message, e); }
        try { Hosts.Set(ip, Marker, ServiceNames); }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException) { throw new AdminStageException(ExitHostsDenied, e.Message, e); }
    }

    /// <summary>This program again, as administrator (Windows asks the user first); null when they said no.</summary>
    public static Process? StartAsAdmin(params string[] args)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        info.ArgumentList.Add("--admin");
        foreach (var arg in args) info.ArgumentList.Add(arg);
        try { return Process.Start(info); }
        catch (System.ComponentModel.Win32Exception) { return null; }
    }

    /// <summary>The same, and waits until it is done: 0 on success, -1 if UAC was declined/blocked, else exit code.</summary>
    public static int AsAdminCode(params string[] args)
    {
        using var run = StartAsAdmin(args);
        if (run == null) return -1;
        run.WaitForExit();
        return run.ExitCode;
    }

    /// <summary>The same, and waits until it is done: true when it worked.</summary>
    public static bool AsAdmin(params string[] args) => AsAdminCode(args) == 0;

    /// <summary>Human-readable message for an administrator step failure code.</summary>
    public static string ExplainAdminError(int code) => code switch
    {
        -1 => "Windows permission prompt was declined or blocked. Click Yes when Windows asks, or right-click HighguardConnect.exe and choose Run as administrator.",
        -2 => "Setup timed out waiting for Windows permission. Try clicking Set up again.",
        ExitHostsDenied => @"Couldn't edit the Windows hosts file (blocked by antivirus or set to Read-only). Check C:\Windows\System32\drivers\etc\hosts and pause antivirus briefly during Set up.",
        ExitCertStoreDenied => "Windows blocked trusting the server certificate. Check your antivirus or try Run as administrator.",
        ExitCertVerifyFailed => "Couldn't verify the server certificate against GitHub. Check your internet connection and try again.",
        ExitBadArgs => "Setup couldn't read the temporary certificate file. Check antivirus exclusions and try again.",
        _ => $"Setup failed with Windows error code {code}. Try Run as administrator or check antivirus.",
    };
}

/// <summary>The lines in the Windows hosts file that point names at the server. They are marked, so they can be removed
/// again. Lines someone else made for the same names are commented out and come back on Clear.</summary>
public static class Hosts
{
    static string File_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), @"drivers\etc\hosts");
    static string Before => File_ + ".highguard-connect";

    static string Aside(string mark) => mark + "-aside ";
    static bool Marked(string line, string mark) => line.TrimEnd().EndsWith(mark) && !line.StartsWith(Aside(mark));

    /// <summary>The file as it is without the lines of a mark.</summary>
    static List<string> Without(string mark) =>
        Lines().Where(l => !Marked(l, mark)).Select(l => l.StartsWith(Aside(mark)) ? l[Aside(mark).Length..] : l).ToList();

    public static void Set(string address, string mark, params string[] names)
    {
        bool Named(string line) => !line.TrimStart().StartsWith('#') &&
            names.Any(n => Regex.IsMatch(line, $@"(^|\s){Regex.Escape(n)}(\s|$)", RegexOptions.IgnoreCase));
        Write(Without(mark).Select(l => Named(l) ? Aside(mark) + l : l).Concat(names.Select(n => $"{address} {n} {mark}")).ToList());
    }

    public static void Clear(string mark)
    {
        if (Lines().Any(l => l.StartsWith(Aside(mark)) || Marked(l, mark))) Write(Without(mark));
    }

    /// <summary>The address our lines point the game's names at (null: none of ours).</summary>
    public static string? Ours()
    {
        try { return Lines().FirstOrDefault(l => Marked(l, Program.Marker))?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault(); }
        catch (IOException) { return null; }
    }

    const string Session = @"SYSTEM\CurrentControlSet\Control\Session Manager", Moves = "PendingFileRenameOperations";

    /// <summary>Has Windows put the file back as it is without the lines of a mark when this PC starts the next time,
    /// before anything else runs; null: that is no longer wanted.</summary>
    public static void PutBackAtNextStart(string? mark)
    {
        using var session = Registry.LocalMachine.OpenSubKey(Session, true)!;
        if (session.GetValue(Moves) is string[] all && WithoutMove(all, Before) is var others && others.Length < all.Length)
        {
            if (others.Length == 0) session.DeleteValue(Moves);
            else session.SetValue(Moves, others, RegistryValueKind.MultiString);
        }
        if (mark == null) { if (File.Exists(Before)) { ClearReadOnly(Before); File.Delete(Before); } return; }
        WriteFile(Before, Text(Without(mark)));
        ClearReadOnly(File_);
        if (!MoveFileEx(Before, File_, 1 | 4 /* replace the other, at the next start */)) throw new System.ComponentModel.Win32Exception();
    }

    /// <summary>Windows' list of moves (from, to, from, to, ...) without those of a file.</summary>
    static string[] WithoutMove(string[] all, string file) => all.Length % 2 != 0 ? all
        : all.Chunk(2).Where(move => !move[0].EndsWith(file, StringComparison.OrdinalIgnoreCase)).SelectMany(move => move).ToArray();

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    static extern bool MoveFileEx(string from, string to, uint how);

    static List<string> Lines() => File.Exists(File_) ? File.ReadAllLines(File_).ToList() : new();

    static string Text(List<string> lines)
    {
        while (lines.Count > 0 && lines[^1].Trim().Length == 0) lines.RemoveAt(lines.Count - 1);
        return string.Join("\r\n", lines) + "\r\n";
    }

    /// <summary>Clears the Read-only bit if set (common leftover from antivirus/privacy tools) so elevated edits
    /// to hosts and crash-recovery MoveFileEx succeed instead of throwing UnauthorizedAccessException.</summary>
    public static void ClearReadOnly(string path)
    {
        if (!File.Exists(path)) return;
        var attrs = File.GetAttributes(path);
        if ((attrs & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attrs & ~FileAttributes.ReadOnly);
    }

    public static void WriteFile(string path, string content)
    {
        ClearReadOnly(path);
        File.WriteAllText(path, content, new UTF8Encoding(false));
    }

    static void Write(List<string> lines)
    {
        WriteFile(File_, Text(lines));
        try { Process.Start(new ProcessStartInfo("ipconfig", "/flushdns") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit(5000); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

/// <summary>The server's certificates, trusted by this PC.</summary>
public static class Certificate
{
    public static X509Certificate2 Parse(string pem) => X509Certificate2.CreateFromPem(pem);

    /// <summary>Whether a certificate is for these names only (no CA bit, no IP SANs). Nothing else is ever trusted,
    /// whatever a server sends.</summary>
    public static bool IsFor(X509Certificate2 cert, params string[] names)
    {
        var san = cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().ToList();
        return cert.Extensions.OfType<X509BasicConstraintsExtension>().Any()
            && cert.Extensions.OfType<X509BasicConstraintsExtension>().All(e => !e.CertificateAuthority)
            && san.Count > 0
            && !san.Any(e => e.EnumerateIPAddresses().Any())
            && san.SelectMany(e => e.EnumerateDnsNames()).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(names);
    }

    /// <summary>Adds it to the PC's trusted certificates, which the game reads.</summary>
    public static void TrustForPc(X509Certificate2 cert)
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        store.Add(cert);
    }

    /// <summary>The same, but only until Windows shuts down: its registry key is made first, as one that is never
    /// written to disk.</summary>
    public static void TrustUntilRestart(X509Certificate2 cert)
    {
        Registry.LocalMachine.CreateSubKey(@"SOFTWARE\Microsoft\SystemCertificates\ROOT\Certificates\" + cert.Thumbprint, true, RegistryOptions.Volatile).Dispose();
        TrustForPc(cert);
    }

    /// <summary>Removes the server's certificate for these names again.</summary>
    public static void ForgetForPc(params string[] names)
    {
        using var store = new X509Store(StoreName.Root, StoreLocation.LocalMachine);
        store.Open(OpenFlags.ReadWrite);
        foreach (var c in store.Certificates.Where(c => IsFor(c, names)).ToList()) store.Remove(c);
    }
}

/// <summary>The Steam account signed in on this PC, and starting the game.</summary>
public static class Steam
{
    public static string? Folder() =>
        Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam", "SteamPath", null) as string ?? @"C:\Program Files (x86)\Steam";

    const ulong IndividualBase = 76561197960265728;

    /// <summary>What the last Account() found, step by step: shown when there is no account.</summary>
    public static string Why { get; private set; } = "";

    /// <summary>The account Steam is signed in to now, else the last one it remembers (loginusers.vdf), and its
    /// name.</summary>
    public static (string Id, string Name)? Account()
    {
        // Each source on its own: one that fails must not hide the others.
        var notes = new List<string>();
        ulong? active = null;
        try { active = ActiveAccount(); notes.Add(active is { } a ? $"Steam is signed in as account {a}" : "the running Steam names no account"); }
        catch (Exception e) { notes.Add($"Steam's registry: {e.Message}"); }
        var users = new List<(string Id, string? Name, bool MostRecent, long Timestamp)>();
        try { users = LoginUsers(out var file); notes.Add(file.EndsWith("(missing)") ? $"no {file}" : $"{users.Count} remembered in loginusers.vdf"); }
        catch (Exception e) { notes.Add($"loginusers.vdf: {e.Message}"); }
        Why = string.Join("; ", notes);

        string Named(string id, string? name)
        {
            if (name != null) return name;
            try { return LocalName(ulong.Parse(id) - IndividualBase) ?? "Steam player"; }
            catch (Exception) { return "Steam player"; }
        }
        if (active is { } signedIn)
        {
            var id = (IndividualBase + signedIn).ToString();
            return (id, Named(id, users.FirstOrDefault(u => u.Id == id).Name));
        }
        var ordered = users.Where(u => u.MostRecent).Concat(users.OrderByDescending(u => u.Timestamp)).ToList();
        return ordered.Count == 0 ? null : (ordered[0].Id, Named(ordered[0].Id, ordered[0].Name));
    }

    /// <summary>The 32-bit account Steam is signed in to while it runs (0 or absent: nobody).</summary>
    static ulong? ActiveAccount()
    {
        var value = Microsoft.Win32.Registry.GetValue(@"HKEY_CURRENT_USER\Software\Valve\Steam\ActiveProcess", "ActiveUser", null);
        var account = value switch { int i => unchecked((uint)i), long l => (ulong)l, _ => 0UL };
        return account == 0 ? null : account;
    }

    static List<(string Id, string? Name, bool MostRecent, long Timestamp)> LoginUsers(out string file)
    {
        file = Path.Combine(Folder()!, "config", "loginusers.vdf");
        if (!File.Exists(file)) { file += " (missing)"; return new(); }
        // An account's block, its quoted values read whole (a name may hold { or }).
        return Regex.Matches(File.ReadAllText(file), @"""(\d{17})""\s*\{((?:[^{}""]|""(?:[^""\\]|\\.)*"")*)\}").Select(m =>
        {
            var body = m.Groups[2].Value;
            var timestamp = Regex.Match(body, @"""Timestamp""\s+""(\d+)""");
            return (m.Groups[1].Value, Value(body, "PersonaName"), Regex.IsMatch(body, @"""MostRecent""\s+""1"""),
                    timestamp.Success ? long.Parse(timestamp.Groups[1].Value) : 0L);
        }).ToList();
    }

    /// <summary>The account's name in its own Steam settings (userdata\ID\config\localconfig.vdf).</summary>
    static string? LocalName(ulong account)
    {
        var file = Path.Combine(Folder()!, "userdata", account.ToString(), "config", "localconfig.vdf");
        return File.Exists(file) ? Value(File.ReadAllText(file), "PersonaName") : null;
    }

    /// <summary>A key's text in a Valve key-values file (its \" and \\ undone), or null.</summary>
    static string? Value(string text, string key)
    {
        var m = Regex.Match(text, $@"""{key}""\s+""((?:[^""\\]|\\.)*)""");
        if (!m.Success || m.Groups[1].Value.Length == 0) return null;
        return Regex.Replace(m.Groups[1].Value, @"\\(.)", "$1");
    }

    public static bool Running() => Process.GetProcessesByName("steam").Length > 0;

    public static void StartGame() => Process.Start(new ProcessStartInfo($"steam://rungameid/{Program.SteamAppId}") { UseShellExecute = true });
}

/// <summary>Talking to a lobby.</summary>
/// <summary>The server that is on the internet, as this app's page on GitHub names it (server.json): its address, and the
/// SHA-256 of the two certificates it shows, so that nobody in between can give another.</summary>
public static class Listed
{
    public sealed record Server(string Address, string Lobby, string Voice);

    const string RawUrl = "https://raw.githubusercontent.com/danoka29/HighguardConnect/main/server.json";
    const string ApiUrl = "https://api.github.com/repos/danoka29/HighguardConnect/contents/server.json";

    static Server? _server;
    static DateTime _asked;

    public static bool LastFailed { get; private set; }
    public static string LastError { get; private set; } = "";
    public static Server? Cached => _server ?? Settings.Load().LastServer;

    static Server? Parse(string body)
    {
        var file = JsonNode.Parse(body);
        string Text(string what) => file?[what]?.ToString() ?? "";
        return System.Net.IPAddress.TryParse(Text("address"), out var address)
            ? new Server(address.ToString(), Text("lobby"), Text("voice"))
            : null;
    }

    static void Remember(Server? server) => Settings.Change(settings => settings.LastServer = server);

    /// <summary>Connects IPv4 first so broken ISP IPv6 routes don't stall GitHub requests until timeout.</summary>
    static HttpClient CreateClient(bool useProxy)
    {
        var handler = new SocketsHttpHandler
        {
            UseProxy = useProxy,
            ConnectTimeout = TimeSpan.FromSeconds(5),
            ConnectCallback = async (ctx, ct) =>
            {
                var addresses = await Dns.GetHostAddressesAsync(ctx.DnsEndPoint.Host, ct);
                var ordered = addresses.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).ToArray();
                Exception? last = null;
                foreach (var ip in ordered)
                {
                    var socket = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
                    try
                    {
                        using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        attempt.CancelAfter(TimeSpan.FromSeconds(4));
                        await socket.ConnectAsync(new IPEndPoint(ip, ctx.DnsEndPoint.Port), attempt.Token);
                        return new NetworkStream(socket, ownsSocket: true);
                    }
                    catch (Exception e) { socket.Dispose(); last = e; }
                }
                throw last ?? new SocketException((int)SocketError.HostNotFound);
            },
        };
        var http = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(9) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd("HighguardConnect");
        return http;
    }

    public static async Task<Server?> Find()
    {
        if (_asked != default && DateTime.UtcNow - _asked < TimeSpan.FromMinutes(1)) return _server;
        var attempts = new (string Url, bool Api, bool Proxy)[]
        {
            (RawUrl, false, true),
            (ApiUrl, true, true),
            (RawUrl, false, false),
            (ApiUrl, true, false),
        };
        string lastErr = "no response";
        foreach (var (url, api, proxy) in attempts)
        {
            try
            {
                using var http = CreateClient(proxy);
                if (api) http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github.raw+json");
                _server = Parse(await http.GetStringAsync(url));
                _asked = DateTime.UtcNow;
                LastFailed = false;
                LastError = "";
                Remember(_server);
                return _server;
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.NotFound && !api)
            {
                _server = null;
                _asked = DateTime.UtcNow;
                LastFailed = false;
                LastError = "";
                Remember(null);
                return null;
            }
            catch (HttpRequestException e)
            {
                lastErr = e.StatusCode is { } code ? $"HTTP {(int)code} {code}" : e.Message;
            }
            catch (TaskCanceledException) { lastErr = "timed out"; }
            catch (JsonException) { lastErr = "invalid JSON"; }
        }
        // Transient outage (e.g. CDN 503): do not lock out retries for a minute, and keep the last verified server if any.
        LastFailed = true;
        LastError = lastErr;
        _server ??= Settings.Load().LastServer;
        return _server;
    }

    /// <summary>Whether an address is on the open internet, reached without Tailscale or Radmin VPN.</summary>
    public static bool Public(string? address)
    {
        if (!System.Net.IPAddress.TryParse(address, out var ip) || ip.GetAddressBytes() is not { Length: 4 } b) return false;
        return !(b[0] is 0 or 10 or 26 or 127 or >= 224 || b[0] == 172 && b[1] is >= 16 and < 32 || b[0] == 192 && b[1] == 168
                 || b[0] == 169 && b[1] == 254 || b[0] == 100 && b[1] is >= 64 and < 128);
    }

    /// <summary>Whether a certificate may be trusted: over the internet only the listed one.</summary>
    public static async Task<(bool Ok, string? Reason)> CheckFit(string address, string pem, bool voice)
    {
        if (!Public(address)) return (true, null);   // Tailscale and Radmin VPN see to it themselves
        var server = await Find();
        if (server == null)
            return (false, LastFailed ? $"Couldn't reach GitHub to verify the server ({LastError}). Try again in a moment."
                                      : "No public server is listed on GitHub right now.");
        if (server.Address != address)
            return (false, "Selected server address does not match the listed server.");
        try
        {
            using var certificate = Certificate.Parse(pem);
            var got = Convert.ToHexString(SHA256.HashData(certificate.RawData));
            var expected = voice ? server.Voice : server.Lobby;
            return string.Equals(got, expected, StringComparison.OrdinalIgnoreCase)
                ? (true, null)
                : (false, "The server's certificate did not match GitHub's fingerprint.");
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException) { return (false, "The server returned invalid certificate data."); }
    }

    public static async Task<bool> Fits(string address, string pem, bool voice) => (await CheckFit(address, pem, voice)).Ok;
}

public static class Lobby
{
    static HttpClient Plain(int seconds = 4) => new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(seconds) };

    public static async Task<JsonObject?> Info(string address)
    {
        try { using var http = Plain(); return JsonNode.Parse(await http.GetStringAsync($"http://{address}:{Program.LobbyPort}/lobby-info")) as JsonObject; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }

    /// <summary>All that the server's status page shows: who is on, and the matches.</summary>
    public static async Task<JsonObject?> Status(string address)
    {
        try { using var http = Plain(); return JsonNode.Parse(await http.GetStringAsync($"http://{address}:{Program.LobbyPort}/status.json")) as JsonObject; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }

    public static async Task<(string? Pem, string? Error)> FetchCertificate(string address, string which = "/lobby-cert")
    {
        string pem;
        try
        {
            using var http = Plain(10);
            pem = await http.GetStringAsync($"http://{address}:{Program.LobbyPort}{which}");
        }
        catch (HttpRequestException e)
        {
            var detail = e.StatusCode is { } code ? $"HTTP {(int)code} {code}" : e.Message;
            return (null, $"Couldn't fetch the certificate from the server ({detail}).");
        }
        catch (TaskCanceledException) { return (null, "Fetching the certificate from the server timed out."); }

        var (ok, reason) = await Listed.CheckFit(address, pem, which == "/voice-cert");
        return ok ? (pem, null) : (null, reason ?? "The server's certificate could not be verified.");
    }

    public static async Task<string?> CertificatePem(string address, string which = "/lobby-cert") =>
        (await FetchCertificate(address, which)).Pem;

    public static string LastTellError { get; private set; } = "";
    public static string LastReachError { get; private set; } = "";

    static string ShortHttpError(Exception e)
    {
        if (e is TaskCanceledException) return "timed out";
        for (var cur = e; cur != null; cur = cur.InnerException)
            if (cur is System.Security.Authentication.AuthenticationException)
                return "TLS certificate not trusted (press Set up)";
        return e.InnerException?.Message is { Length: > 0 } inner ? inner : e.Message;
    }

    /// <summary>Tells the server this player's Steam ID and name. Without a Steam account the name is one the player
    /// typed, which the server refuses (409) when someone else has it. Returns the HTTP status, 0 for no answer.</summary>
    public static async Task<int> Tell(string address, string steamId, string name)
    {
        LastTellError = "";
        try
        {
            using var http = Plain();
            var body = new JsonObject { ["steamId"] = steamId, ["name"] = name, ["key"] = Settings.PlayerKey() }.ToJsonString();
            // Where this PC is set up for the server, by the way the game takes: nobody in between reads the key.
            var server = Hosts.Ours() == address ? $"https://{Program.ServiceNames[0]}" : $"http://{address}:{Program.LobbyPort}";
            var code = (int)(await http.PostAsync($"{server}/lobby-name", new StringContent(body, Encoding.UTF8, "application/json"))).StatusCode;
            if (code != 200) LastTellError = $"HTTP {code}";
            return code;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException)
        {
            LastTellError = ShortHttpError(e);
            return 0;
        }
    }

    /// <summary>Whether the game would reach the server: its server name leads there, and the certificate is
    /// trusted.</summary>
    public static async Task<bool> GameReaches()
    {
        LastReachError = "";
        try
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
            var info = JsonNode.Parse(await http.GetStringAsync($"https://{Program.ServiceNames[0]}/lobby-info")) as JsonObject;
            var ok = info?["lobby"]?.ToString() == "highguard-v2";
            if (!ok) LastReachError = "unexpected server response";
            return ok;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException)
        {
            LastReachError = ShortHttpError(e);
            return false;
        }
    }
}

/// <summary>What the window remembers between runs.</summary>
public sealed class Settings
{
    public string HostAddress { get; set; } = "";
    public string Name { get; set; } = "";   // typed when the app finds no Steam account
    public string GameFolder { get; set; } = "";   // chosen when the app can't find Highguard through Steam
    public bool HideJoinGuide3 { get; set; }   // the number goes up when the steps change, so they show again
    public List<string> DismissedExtraFiles { get; set; } = new();   // extra game-folder items the player chose to ignore

    /// <summary>This player's own secret, made once: a server on the internet knows them by it.</summary>
    public string Key { get; set; } = "";

    /// <summary>Last server entry verified from GitHub, kept as a fallback during brief GitHub outages.</summary>
    public Listed.Server? LastServer { get; set; }

    // The key a second time, apart from the app: downloaded again, or opened straight from the zip, the app runs in another
    // folder, and its player would start from nothing there.
    static string KeyFile => Path.Combine(Environment.GetEnvironmentVariable("LOCALAPPDATA") ?? AppContext.BaseDirectory, "HighguardConnect", "player.key");
    static readonly object Gate = new();   // the window and the look for the server's address both save

    public static string PlayerKey()
    {
        lock (Gate)
        {
            var settings = Load();
            if (settings.Key.Length != 64) settings.Key = KeptKey();
            if (settings.Key.Length != 64) settings.Key = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
            settings.Save();
            return settings.Key;
        }
    }

    static string KeptKey()
    {
        try { return File.ReadAllText(KeyFile).Trim() is { Length: 64 } key && key.All(char.IsAsciiHexDigitLower) ? key : ""; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    public static Settings Load()
    {
        lock (Gate)
            for (var tries = 0; ; tries++)
                try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(Program.SettingsFile)) ?? new(); }
                catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException) { return new(); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)   // open in a virus scanner, say
                {
                    if (tries == 10) return new();
                    Thread.Sleep(50);
                }
    }

    /// <summary>Changes the file, whatever the window has not saved yet.</summary>
    public static void Change(Action<Settings> change)
    {
        lock (Gate)
        {
            var settings = Load();
            var before = JsonSerializer.Serialize(settings);
            change(settings);
            if (JsonSerializer.Serialize(settings) != before) settings.Save();
        }
    }

    public void Save()
    {
        lock (Gate)
        {
            if (Key.Length != 64) Key = Load().Key;   // one that was made since these were read stays
            Put(Program.SettingsFile, JsonSerializer.Serialize(this));
            if (Key.Length == 64 && KeptKey() != Key) Put(KeyFile, Key);
        }
    }

    // In one step, so that nothing is lost when it is cut off.
    static void Put(string file, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".new", text);
            File.Move(file + ".new", file, true);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
