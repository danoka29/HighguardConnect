// Highguard Connect: join or host a private Highguard server.
//
//   Join  gets this PC ready (trusts the host's certificate, points the game's two server names at the host), tells the
//         host your Steam name and starts Highguard through Steam. Nothing in the game is changed or added.
//         Voice chat's address leads to the host only while the game runs (VoiceAddress.cs).
//   Host  opens a lobby to other players and lets them through Windows' firewall. Needs the hosting part (the host
//         folder).
//
// Command line: whoami | find [ADDRESS] | game [FOLDER] | cpp-files [FOLDER] | check [ADDRESS] | check-host |
// server-copy FOLDER, and --admin ... for what the window asks Windows to run as administrator (Admin below).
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
            // The hosts the Join tab would list (find ADDRESS also asks that address, e.g. this PC's own).
            var found = HostFinder.Find(args.Length > 1 ? args[1] : null, includeSelf: args.Length > 1).Result;
            foreach (var host in found) Console.WriteLine($"{host.Host} is hosting ({host.Address}), {host.Online} in the lobby");
            if (found.Count == 0) Console.WriteLine("no host found");
            return found.Count > 0 ? 0 : 1;
        }
        if (args.Length >= 2 && args[0] == "server-copy")
        {
            // What Choose... on the Host tab does.
            var setup = HostSetup.Find();
            if (setup == null) { Console.WriteLine("this app has no hosting part (host folder beside it)"); return 1; }
            try { Console.WriteLine($"server copy: {setup.WithServerCopy(args[1]).Game}"); return 0; }
            catch (InvalidOperationException e) { Console.WriteLine(e.Message); return 1; }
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
        if (args.Length >= 1 && args[0] is "check" or "check-host")
        {
            // The checklist the window shows, as text.
            var checks = args[0] == "check" ? Checklist.ForJoining(args.Length > 1 ? args[1] : null, Settings.Load().Name).Result : Checklist.ForHosting(HostSetup.Find()).Result;
            foreach (var c in checks) Console.WriteLine($"{(c.Ok ? "OK " : "-- ")} {c.Text}{(c.Ok || c.Fix == null ? "" : "  [the app can fix this]")}");
            return checks.All(c => c.Ok) ? 0 : 1;
        }
        // A newer version that was downloaded before takes over now (--stay: it just tried and couldn't).
        var stay = args is ["--stay"];
        if (!stay && Updates.HandOver()) return 0;
        ApplicationConfiguration.Initialize();
        Application.Run(new MainWindow(stay));
        return 0;
    }

    // ------------------------------------------------------------------ run as administrator

    /// <summary>What needs an administrator: the hosts file and certificate (to join), the firewall rules (to host).</summary>
    static int Admin(string what, string[] more)
    {
        try
        {
            switch (what)
            {
                case "hosts-set": Hosts.Set(IPAddress.Parse(more[0]).ToString(), Marker, ServiceNames); break;
                case "hosts-clear": Hosts.Clear(Marker); break;
                case "firewall": Firewall.Allow(); break;
                case "prepare": Prepare(more[0], more[1]); break;
                case "keep":
                    // Not on this thread: it has no window, so Windows' notice that it shuts down would never arrive.
                    Task.Run(() => VoiceAddress.Run(more[0], int.Parse(more[1]), more[2], more[3], more[4])).GetAwaiter().GetResult();
                    break;
                case "undo":
                    VoiceAddress.TakeBack();
                    Hosts.Clear(Marker);
                    Certificate.ForgetForPc(ServiceNames);
                    break;
                default: return 2;
            }
            return 0;
        }
        catch (Exception e)
        {
            File.WriteAllText(Path.Combine(Path.GetTempPath(), "highguard-connect-admin.txt"), e.ToString());
            return 1;
        }
    }

    /// <summary>Trusts the host's certificate on this PC and points the game's two names at the host. A certificate that
    /// covers anything else is refused.</summary>
    public static void Prepare(string address, string certificateFile)
    {
        using var certificate = Certificate.Parse(File.ReadAllText(certificateFile));
        if (!Certificate.IsFor(certificate, ServiceNames)) throw new InvalidOperationException("the host's certificate is for more than the game");
        Certificate.TrustForPc(certificate);
        Hosts.Set(IPAddress.Parse(address).ToString(), Marker, ServiceNames);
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

    /// <summary>The same, and waits until it is done: true when it worked.</summary>
    public static bool AsAdmin(params string[] args)
    {
        using var run = StartAsAdmin(args);
        run?.WaitForExit();
        return run?.ExitCode == 0;
    }
}

/// <summary>The lines in the Windows hosts file that point names at the host. They are marked, so they can be removed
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
        if (mark == null) { File.Delete(Before); return; }
        File.WriteAllText(Before, Text(Without(mark)), new UTF8Encoding(false));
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

    static void Write(List<string> lines)
    {
        File.WriteAllText(File_, Text(lines), new UTF8Encoding(false));
        try { Process.Start(new ProcessStartInfo("ipconfig", "/flushdns") { CreateNoWindow = true, UseShellExecute = false })?.WaitForExit(5000); }
        catch (System.ComponentModel.Win32Exception) { }
    }
}

/// <summary>The host's firewall rules: the lobby (TCP 17350 and 443) and the match servers (UDP 7777-7787), only
/// from Tailscale (100.64.0.0/10) and Radmin VPN (26.0.0.0/8) addresses and the local network. Their description
/// names the networks: older rules without Tailscale count as missing and are made again.</summary>
public static class Firewall
{
    public static void Allow()
    {
        var script = string.Join("; ",
            "Remove-NetFirewallRule -DisplayName 'Highguard Connect lobby','Highguard Connect matches' -ErrorAction SilentlyContinue",
            "New-NetFirewallRule -DisplayName 'Highguard Connect lobby' -Direction Inbound -Protocol TCP -LocalPort 17350,443 -RemoteAddress 100.64.0.0/10,26.0.0.0/8,LocalSubnet -Description 'tailscale radmin lan' -Action Allow -Profile Any | Out-Null",
            "New-NetFirewallRule -DisplayName 'Highguard Connect matches' -Direction Inbound -Protocol UDP -LocalPort 7777-7787 -RemoteAddress 100.64.0.0/10,26.0.0.0/8,LocalSubnet -Description 'tailscale radmin lan' -Action Allow -Profile Any | Out-Null");
        using var p = Process.Start(new ProcessStartInfo("powershell", $"-NoProfile -Command \"{script}\"") { CreateNoWindow = true, UseShellExecute = false })!;
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException("the firewall rules were not made");
    }

    public static bool Present()
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powershell", "-NoProfile -Command \"(Get-NetFirewallRule -DisplayName 'Highguard Connect lobby','Highguard Connect matches' -ErrorAction SilentlyContinue | Where-Object { $_.Description -like '*tailscale*' } | Measure-Object).Count\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
            var output = p.StandardOutput.ReadToEnd();
            p.WaitForExit();
            return output.Trim() == "2";
        }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }
}

/// <summary>The host's certificates, trusted by this PC.</summary>
public static class Certificate
{
    public static X509Certificate2 Parse(string pem) => X509Certificate2.CreateFromPem(pem);

    /// <summary>Whether a certificate is for these names only, and can't sign others. Nothing else is ever trusted,
    /// whatever a host sends.</summary>
    public static bool IsFor(X509Certificate2 cert, params string[] names) =>
        cert.Extensions.OfType<X509BasicConstraintsExtension>().Any() && cert.Extensions.OfType<X509BasicConstraintsExtension>().All(e => !e.CertificateAuthority) &&
        cert.Extensions.OfType<X509SubjectAlternativeNameExtension>().SelectMany(e => e.EnumerateDnsNames()).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(names);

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

    /// <summary>Removes the host's certificate for these names again.</summary>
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
public static class Lobby
{
    static HttpClient Plain() => new(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(4) };

    public static async Task<JsonObject?> Info(string address)
    {
        try { using var http = Plain(); return JsonNode.Parse(await http.GetStringAsync($"http://{address}:{Program.LobbyPort}/lobby-info")) as JsonObject; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }

    /// <summary>All that the host's status page shows: who is on, and the matches.</summary>
    public static async Task<JsonObject?> Status(string address)
    {
        try { using var http = Plain(); return JsonNode.Parse(await http.GetStringAsync($"http://{address}:{Program.LobbyPort}/status.json")) as JsonObject; }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return null; }
    }

    public static async Task<string?> CertificatePem(string address, string which = "/lobby-cert")
    {
        try { using var http = Plain(); return await http.GetStringAsync($"http://{address}:{Program.LobbyPort}{which}"); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return null; }
    }

    /// <summary>Sets the bots per match in the lobby on this PC, from the next match on.</summary>
    public static Task<bool> SetBots(int bots) => Post("/lobby-settings", new JsonObject { ["bots"] = bots });

    static async Task<bool> Post(string path, JsonObject body)
    {
        try
        {
            using var http = Plain();
            var answer = await http.PostAsync($"http://127.0.0.1:{Program.LobbyPort}{path}", new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json"));
            return answer.IsSuccessStatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return false; }
    }

    /// <summary>Tells the host's lobby this player's Steam ID and name. Without a Steam account the name is one the
    /// player typed, which the lobby refuses (409) when someone else has it. Returns the HTTP status, 0 for no
    /// answer.</summary>
    public static async Task<int> Tell(string address, string steamId, string name)
    {
        try
        {
            using var http = Plain();
            var body = new JsonObject { ["steamId"] = steamId, ["name"] = name }.ToJsonString();
            return (int)(await http.PostAsync($"http://{address}:{Program.LobbyPort}/lobby-name", new StringContent(body, Encoding.UTF8, "application/json"))).StatusCode;
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { return 0; }
    }

    /// <summary>Whether the game would reach the host: its server name leads to the host's lobby, and the certificate
    /// is trusted.</summary>
    public static async Task<bool> GameReaches()
    {
        try
        {
            using var http = new HttpClient(new HttpClientHandler { UseProxy = false }) { Timeout = TimeSpan.FromSeconds(5) };
            var info = JsonNode.Parse(await http.GetStringAsync($"https://{Program.ServiceNames[0]}/lobby-info")) as JsonObject;
            return info?["lobby"]?.ToString() == "highguard-v2";
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or JsonException) { return false; }
    }
}

/// <summary>This PC's address for other players: its Tailscale one, else its Radmin VPN one, else its LAN one.</summary>
public static class Address
{
    public static (string? Address, string Kind) Mine()
    {
        if (Tailscale.Address() is { } tailnet) return (tailnet, "Tailscale");
        string? lan = null;
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            foreach (var a in nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
            {
                var text = a.Address.ToString();
                if (text.StartsWith("127.") || text.StartsWith("169.254.")) continue;
                if (nic.Name.Contains("Radmin", StringComparison.OrdinalIgnoreCase) || nic.Description.Contains("Radmin", StringComparison.OrdinalIgnoreCase)) return (text, "Radmin VPN");
                lan ??= text;
            }
        return (lan, "local network");
    }
}

/// <summary>What the window remembers between runs.</summary>
public sealed class Settings
{
    public string HostAddress { get; set; } = "";
    public string Name { get; set; } = "";   // typed when the app finds no Steam account
    public int Bots { get; set; }
    public string GameFolder { get; set; } = "";   // chosen when the app can't find Highguard through Steam
    public bool HideJoinGuide3 { get; set; }   // the number goes up when the steps change, so they show again
    public bool HideHostGuide3 { get; set; }

    public static Settings Load()
    {
        try { return JsonSerializer.Deserialize<Settings>(File.ReadAllText(Program.SettingsFile)) ?? new(); }
        catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException) { return new(); }
    }

    public void Save()
    {
        try { File.WriteAllText(Program.SettingsFile, JsonSerializer.Serialize(this)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
