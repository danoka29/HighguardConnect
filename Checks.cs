// What a player's PC needs, checked one by one, with what the app can do about each.
using System.Diagnostics;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace HighguardLauncher;

/// <summary>One line of the checklist: whether it holds, what to show, and the fix (null: the player's to do).
/// A warning is shown prominently in the UI without blocking Play.</summary>
public sealed record Check(bool Ok, string Text, Func<Task>? Fix = null, bool Warning = false, string? FixLabel = null, List<string>? DismissItems = null);

public static class Radmin
{
    static readonly string[] Folders =
    {
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Radmin VPN"),
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Radmin VPN"),
    };

    public static string? App() => Folders.Select(f => Path.Combine(f, "RvRvpnGui.exe")).FirstOrDefault(File.Exists);

    /// <summary>This PC's address in a Radmin VPN network (26.x.x.x on its adapter, which is up only in a network).</summary>
    public static string? Address()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
        {
            if (!nic.Name.Contains("Radmin", StringComparison.OrdinalIgnoreCase) && !nic.Description.Contains("Radmin", StringComparison.OrdinalIgnoreCase)) continue;
            var address = nic.GetIPProperties().UnicastAddresses.FirstOrDefault(a => a.Address.AddressFamily == AddressFamily.InterNetwork)?.Address.ToString();
            if (address != null && !address.StartsWith("169.254.")) return address;
        }
        return null;
    }

    public static void Open() { if (App() is { } app) Process.Start(new ProcessStartInfo(app) { UseShellExecute = true }); }

    public static void Download() => Process.Start(new ProcessStartInfo("https://www.radmin-vpn.com/") { UseShellExecute = true });
}

/// <summary>Tailscale: the network players reach the server through. A PC that is connected has an address in
/// 100.64.0.0/10 on the Tailscale adapter.</summary>
public static class Tailscale
{
    static string Folder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale");

    public static string? App() => File.Exists(Path.Combine(Folder, "tailscale-ipn.exe")) ? Path.Combine(Folder, "tailscale-ipn.exe") : null;

    public static bool InRange(System.Net.IPAddress address)
    {
        var b = address.GetAddressBytes();
        return b.Length == 4 && b[0] == 100 && (b[1] & 0xc0) == 64;   // 100.64.0.0/10
    }

    /// <summary>This PC's Tailscale address (100.x.y.z), when Tailscale is connected.</summary>
    public static string? Address()
    {
        foreach (var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up))
            foreach (var a in nic.GetIPProperties().UnicastAddresses.Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork))
                if (InRange(a.Address) && (nic.Name.Contains("Tailscale", StringComparison.OrdinalIgnoreCase) ||
                                           nic.Description.Contains("Tailscale", StringComparison.OrdinalIgnoreCase)))
                    return a.Address.ToString();
        return null;
    }

    public static void Open() { if (App() is { } app) Process.Start(new ProcessStartInfo(app) { UseShellExecute = true }); }

    public static void Download() => Process.Start(new ProcessStartInfo("https://tailscale.com/download/windows") { UseShellExecute = true });
}

/// <summary>A server found on the network: its address, whose it is, and any active match regions.</summary>
public sealed record FoundHost(string Address, string Host, int Online, List<string>? Regions = null);

/// <summary>Finding the server without typing an address: the machines this PC knows on Tailscale (its peers, which
/// include PCs shared with it) and on Radmin VPN (its neighbours on the Radmin adapter), each asked whether it has one.</summary>
public static class HostFinder
{
    static IEnumerable<string> TailscalePeers()
    {
        var cli = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Tailscale", "tailscale.exe");
        if (!File.Exists(cli)) yield break;
        string output;
        try
        {
            using var p = Process.Start(new ProcessStartInfo(cli, "status --json") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(5000);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { yield break; }
        System.Text.Json.Nodes.JsonNode? status = null;
        try { status = System.Text.Json.Nodes.JsonNode.Parse(output); } catch (System.Text.Json.JsonException) { }
        if (status?["Peer"] is not System.Text.Json.Nodes.JsonObject peers) yield break;
        foreach (var (_, peer) in peers)
            if (peer?["TailscaleIPs"] is System.Text.Json.Nodes.JsonArray ips)
                foreach (var ip in ips)
                    if (ip?.ToString() is { } text && System.Net.IPAddress.TryParse(text, out var a) && Tailscale.InRange(a)) yield return text;
    }

    static IEnumerable<string> RadminNeighbours()
    {
        string output;
        try
        {
            using var p = Process.Start(new ProcessStartInfo("powershell", "-NoProfile -Command \"Get-NetNeighbor -AddressFamily IPv4 -ErrorAction SilentlyContinue | Where-Object { $_.IPAddress -like '26.*' -and $_.State -ne 'Unreachable' -and $_.State -ne 'Permanent' } | ForEach-Object { $_.IPAddress }\"")
            { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true })!;
            output = p.StandardOutput.ReadToEnd();
            p.WaitForExit(8000);
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException) { yield break; }
        foreach (var line in output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)) yield return line;
    }

    /// <summary>Every server that answers on the machines this PC knows (and the last one used), best first.</summary>
    public static async Task<List<FoundHost>> Find(string? lastUsed, bool includeSelf = false)
    {
        var mine = new HashSet<string> { Tailscale.Address() ?? "", Radmin.Address() ?? "" };
        var candidates = TailscalePeers().Concat(RadminNeighbours()).Prepend(lastUsed ?? "").Prepend((await Listed.Find())?.Address ?? "")
            .Where(a => a.Length > 0 && (includeSelf && a == lastUsed || !mine.Contains(a)) && !a.EndsWith(".255") && a != "26.0.0.1").Distinct().Take(64).ToList();
        var answers = await Task.WhenAll(candidates.Select(async a => (a, info: await Lobby.Info(a))));
        static List<string> RegionsOf(System.Text.Json.Nodes.JsonNode info)
        {
            var list = new List<string>();
            if (info["region"]?.ToString()?.Trim() is { Length: > 0 } main) list.Add(main);
            if (info["nodes"] is System.Text.Json.Nodes.JsonArray nodes)
            {
                if (list.Count == 0 && nodes.Count > 0) list.Add("EU");
                foreach (var n in nodes.OfType<System.Text.Json.Nodes.JsonObject>())
                    if (n["region"]?.ToString()?.Trim() is { Length: > 0 } r && !list.Contains(r, StringComparer.OrdinalIgnoreCase))
                        list.Add(r);
            }
            return list;
        }
        return answers.Where(x => x.info?["lobby"]?.ToString() == "highguard-v2")
            .Select(x => new FoundHost(x.a, x.info!["host"]?.ToString() is { Length: > 0 } h ? h : "someone", (int?)x.info!["online"] ?? 0, RegionsOf(x.info!)))
            .ToList();
    }
}

public static class Game
{
    /// <summary>Whether voice chat is on in the game's settings: it is, unless None was chosen under "Preferred Voice
    /// Chat". When it is off, nothing is set up for it.</summary>
    public static bool WantsVoice()
    {
        var saved = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Highguard\Saved\SaveGames\SharedGameSettings.sav");
        try { return !File.ReadAllText(saved, Encoding.Latin1).Contains("EVoiceChannelPreference::None"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }   // nothing saved yet: on
    }

    /// <summary>The game's folder as Steam installed it (its app manifest in one of Steam's library folders, and
    /// the game's content in the folder that names), or null.</summary>
    public static string? SteamFolder()
    {
        try
        {
            var steam = Steam.Folder()!;
            var libraries = new List<string> { steam };
            var vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
            if (File.Exists(vdf))
                foreach (Match m in Regex.Matches(File.ReadAllText(vdf), @"""path""\s+""([^""]+)""")) libraries.Add(m.Groups[1].Value.Replace(@"\\", @"\"));
            // A manifest alone is not a game.
            foreach (var library in libraries)
            {
                var acf = Path.Combine(library, "steamapps", $"appmanifest_{Program.SteamAppId}.acf");
                if (!File.Exists(acf)) continue;
                var dir = Regex.Match(File.ReadAllText(acf), @"""installdir""\s+""([^""]+)""").Groups[1].Value;
                if (Usable(Path.Combine(library, "steamapps", "common", dir)) is { } folder && File.Exists(Path.Combine(folder, Launcher))) return folder;
            }
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>The Easy Anti-Cheat launcher, which Steam starts the game with, and the game's program itself.</summary>
    const string Launcher = "start_protected_game.exe", Client = @"Highguard\Binaries\Win64\HighguardClient-Win64-Shipping.exe";

    /// <summary>What starts the game in this folder: its launcher, or the game's own program where there is none.</summary>
    static string? Starter(string folder) => new[] { Launcher, Client }.Select(file => Path.Combine(folder, file)).FirstOrDefault(File.Exists);

    /// <summary>The game's top folder: what starts it, and Highguard\Content\Paks with its .pak files.</summary>
    static bool Holds(DirectoryInfo folder)
    {
        var paks = Path.Combine(folder.FullName, "Highguard", "Content", "Paks");
        return Starter(folder.FullName) != null && Directory.Exists(paks) && Directory.EnumerateFiles(paks, "*.pak").Any();
    }

    /// <summary>The game's top folder at or near the one a player chose: that folder, one above it (Highguard\Binaries\Win64
    /// was picked), or one at most two below it.</summary>
    public static string? Usable(string? chosen)
    {
        if (string.IsNullOrWhiteSpace(chosen)) return null;
        try
        {
            var start = new DirectoryInfo(chosen.Trim().Trim('"'));
            var up = new List<DirectoryInfo> { start };
            while (up[^1].Parent is { } parent && up.Count < 6) up.Add(parent);
            var twoBelow = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1 };
            return (up.FirstOrDefault(Holds) ?? start.EnumerateDirectories("*", twoBelow).FirstOrDefault(Holds))?.FullName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or System.Security.SecurityException) { return null; }
    }

    /// <summary>The folder the player chose with Game folder, when it still holds the game.</summary>
    public static string? ChosenFolder() => Usable(Settings.Load().GameFolder);

    /// <summary>Where the game is: Steam's install first, else the folder the player chose.</summary>
    public static string? Folder() => SteamFolder() ?? ChosenFolder();

    public static bool Installed() => Folder() != null;

    /// <summary>Whether Steam knows this folder as Highguard's install (in a library's steamapps\common, with the
    /// game's app manifest in that library): then the game is started through Steam.</summary>
    static bool SteamKnows(string folder)
    {
        var common = Directory.GetParent(folder);
        var steamapps = common?.Parent;
        return common != null && steamapps != null && common.Name.Equals("common", StringComparison.OrdinalIgnoreCase)
            && File.Exists(Path.Combine(steamapps.FullName, $"appmanifest_{Program.SteamAppId}.acf"));
    }

    /// <summary>How Play starts the game, for the status line.</summary>
    public static string HowItStarts()
    {
        var folder = Folder();
        return folder == null || SteamFolder() != null || SteamKnows(folder) ? "through Steam" : $"from {folder}";
    }

    /// <summary>Starts the game: through Steam when Steam has it installed, else from the chosen folder the way Steam
    /// does it (its launcher, with the game's Steam app ID in the environment). Steam has to run, signed in to an account
    /// that owns the game. Nothing in the folder is changed.</summary>
    public static void Start()
    {
        var folder = Folder();
        if (folder == null || SteamFolder() != null || SteamKnows(folder))
        {
            Steam.StartGame();
            return;
        }
        var start = new ProcessStartInfo(Starter(folder)!) { WorkingDirectory = folder, UseShellExecute = false };
        start.Environment["SteamAppId"] = Program.SteamAppId;
        start.Environment["SteamGameId"] = Program.SteamAppId;
        Process.Start(start);
    }

    public static void Install() => Process.Start(new ProcessStartInfo($"steam://install/{Program.SteamAppId}") { UseShellExecute = true });

    public static void VerifyInSteam() => Process.Start(new ProcessStartInfo($"steam://validate/{Program.SteamAppId}") { UseShellExecute = true });

    public static void OpenFolder(string? subfolder = null)
    {
        if (Folder() is not { } folder) return;
        var target = string.IsNullOrEmpty(subfolder) ? folder : Path.Combine(folder, subfolder);
        if (!Directory.Exists(target)) target = folder;
        if (Directory.Exists(target))
            Process.Start(new ProcessStartInfo("explorer.exe") { ArgumentList = { target }, UseShellExecute = false });
    }
}

/// <summary>Checks whether the Highguard install folder has leftover files from another launcher/mod
/// (extra root/Win64 binaries, foreign Paks, ~mods, or modified core binaries), and separately whether
/// start_protected_game.exe is present alongside a replaced Steamworks DLL. Runs offline (~20 ms).</summary>
public static class GameIntegrity
{
    public sealed record Report(List<string> ExtraFiles, List<string> ModifiedCore, bool HasProtectedLauncher, List<string> SteamApiIssues)
    {
        public bool HasProtectedSteamConflict => HasProtectedLauncher && SteamApiIssues.Count > 0;
        public List<string> AllIssues => ExtraFiles.Concat(ModifiedCore).Concat(HasProtectedSteamConflict ? SteamApiIssues : Array.Empty<string>()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    static readonly HashSet<string> ExpectedRootBinaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "HighguardClient.exe",
        "start_protected_game.exe",
    };

    static readonly HashSet<string> ExpectedWin64Binaries = new(StringComparer.OrdinalIgnoreCase)
    {
        "HighguardClient-Win64-Shipping.exe",
        "preloader.dll",
        "runtime.dll",
        "vivoxsdk.dll",
    };

    static readonly HashSet<string> ExpectedPakFiles = new(StringComparer.OrdinalIgnoreCase)
    {
        "global.ucas",
        "global.utoc",
        "Highguard-WindowsClient.pak",
        "Highguard-WindowsClient.ucas",
        "Highguard-WindowsClient.utoc",
    };

    static readonly string[] SignedCoreFiles =
    {
        "HighguardClient.exe",
        "start_protected_game.exe",
        @"Highguard\Binaries\Win64\HighguardClient-Win64-Shipping.exe",
        @"Highguard\Binaries\Win64\preloader.dll",
        @"Highguard\Binaries\Win64\runtime.dll",
        @"Highguard\Binaries\Win64\vivoxsdk.dll",
    };

    static readonly string[] BinaryExtensions = { ".dll", ".exe", ".asi", ".ancify" };
    static readonly string[] PakExtensions = { ".pak", ".ucas", ".utoc" };
    static readonly string[] SteamExtraExtensions = { ".dll", ".ini", ".txt", ".bak", ".json" };

    public static Report Inspect(string folder)
    {
        var extra = new List<string>();
        var modifiedCore = new List<string>();
        var steamIssues = new List<string>();
        var hasProtected = false;
        try
        {
            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return new(extra, modifiedCore, false, steamIssues);

            hasProtected = File.Exists(Path.Combine(folder, "start_protected_game.exe"));

            void ScanExtra(string relDir, HashSet<string> allowed)
            {
                var dir = string.IsNullOrEmpty(relDir) ? folder : Path.Combine(folder, relDir);
                if (!Directory.Exists(dir)) return;
                foreach (var file in Directory.EnumerateFiles(dir))
                {
                    var ext = Path.GetExtension(file);
                    if (!BinaryExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase))) continue;
                    var name = Path.GetFileName(file);
                    if (!allowed.Contains(name)) extra.Add(string.IsNullOrEmpty(relDir) ? name : Path.Combine(relDir, name));
                }
            }
            ScanExtra("", ExpectedRootBinaries);
            ScanExtra(@"Highguard\Binaries\Win64", ExpectedWin64Binaries);

            if (Directory.Exists(Path.Combine(folder, ".ancify-game-assets")))
                extra.Add(".ancify-game-assets");

            const string paksRel = @"Highguard\Content\Paks";
            var paksDir = Path.Combine(folder, paksRel);
            if (Directory.Exists(paksDir))
            {
                var modsDir = Path.Combine(paksDir, "~mods");
                if (Directory.Exists(modsDir) && Directory.EnumerateFileSystemEntries(modsDir).Any())
                    extra.Add(Path.Combine(paksRel, "~mods"));
                foreach (var file in Directory.EnumerateFiles(paksDir))
                {
                    var name = Path.GetFileName(file);
                    var ext = Path.GetExtension(name);
                    if (PakExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase)) && !ExpectedPakFiles.Contains(name))
                        extra.Add(Path.Combine(paksRel, name));
                    else if (name.EndsWith(".asset-bundle.json", StringComparison.OrdinalIgnoreCase))
                        extra.Add(Path.Combine(paksRel, name));
                }
            }

            foreach (var rel in SignedCoreFiles)
            {
                var full = Path.Combine(folder, rel);
                if (!File.Exists(full)) continue;
                if (!AsSigned(full)) modifiedCore.Add(Path.GetFileName(rel));
            }

            const string steamRel = @"Engine\Binaries\ThirdParty\Steamworks\Steamv157\Win64";
            var steamDir = Path.Combine(folder, steamRel);
            if (Directory.Exists(steamDir))
            {
                var steamApi = Path.Combine(steamDir, "steam_api64.dll");
                if (File.Exists(steamApi) && !AsSigned(steamApi))
                    steamIssues.Add("steam_api64.dll");
                if (Directory.Exists(Path.Combine(steamDir, "steam_settings")))
                    steamIssues.Add("steam_settings");
                foreach (var file in Directory.EnumerateFiles(steamDir))
                {
                    var name = Path.GetFileName(file);
                    if (name.Equals("steam_api64.dll", StringComparison.OrdinalIgnoreCase)) continue;
                    var ext = Path.GetExtension(name);
                    if (SteamExtraExtensions.Any(e => e.Equals(ext, StringComparison.OrdinalIgnoreCase)))
                        steamIssues.Add(name);
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return new(
            extra.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            modifiedCore.Distinct(StringComparer.OrdinalIgnoreCase).ToList(),
            hasProtected,
            steamIssues.Distinct(StringComparer.OrdinalIgnoreCase).ToList());
    }

    public static List<string> FindIssues(string folder) => Inspect(folder).AllIssues;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WinTrustFileInfo
    {
        public uint cbStruct;
        public IntPtr pcwszFilePath;
        public IntPtr hFile;
        public IntPtr pgKnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr pPolicyCallbackData;
        public IntPtr pSIPClientData;
        public uint dwUIChoice;
        public uint fdwRevocationChecks;
        public uint dwUnionChoice;
        public IntPtr pFile;
        public uint dwStateAction;
        public IntPtr hWVTStateData;
        public IntPtr pwszURLReference;
        public uint dwProvFlags;
        public uint dwUIContext;
        public IntPtr pSignatureSettings;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, SetLastError = false, CharSet = CharSet.Unicode)]
    static extern uint WinVerifyTrust(IntPtr hwnd, ref Guid pgActionID, ref WinTrustData pWVTData);

    /// <summary>Whether the file is as its maker signed it. Only a digest that does not match, or no signature at all, says that
    /// it was changed. Whether Windows can follow the certificate up to a root it knows depends on the PC (one it has not
    /// needed yet would have to be fetched): Steam's own vivoxsdk.dll was called modified on those that could not.</summary>
    static bool AsSigned(string path)
    {
        const uint BadDigest = 0x80096010, NoSignature = 0x800B0100, UnknownForm = 0x800B0003, UnknownProvider = 0x800B0001;
        const uint WtdUiNone = 2, WtdRevokeNone = 0, WtdChoiceFile = 1;
        const uint WtdStateActionVerify = 1, WtdStateActionClose = 2;
        const uint WtdRevocationCheckNone = 0x00000080, WtdCacheOnlyUrlRetrieval = 0x00001000;
        var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
        var pathPtr = Marshal.StringToCoTaskMemUni(path);
        var filePtr = IntPtr.Zero;
        var data = new WinTrustData();
        try
        {
            var fileInfo = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), pcwszFilePath = pathPtr };
            filePtr = Marshal.AllocCoTaskMem(Marshal.SizeOf<WinTrustFileInfo>());
            Marshal.StructureToPtr(fileInfo, filePtr, false);
            data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                dwUIChoice = WtdUiNone,
                fdwRevocationChecks = WtdRevokeNone,
                dwUnionChoice = WtdChoiceFile,
                pFile = filePtr,
                dwStateAction = WtdStateActionVerify,
                dwProvFlags = WtdRevocationCheckNone | WtdCacheOnlyUrlRetrieval,
            };
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data) is not (BadDigest or NoSignature or UnknownForm or UnknownProvider);
        }
        catch { return true; }
        finally
        {
            if (data.hWVTStateData != IntPtr.Zero)
            {
                data.dwStateAction = WtdStateActionClose;
                try { WinVerifyTrust(IntPtr.Zero, ref action, ref data); } catch { }
            }
            if (filePtr != IntPtr.Zero) Marshal.FreeCoTaskMem(filePtr);
            Marshal.FreeCoTaskMem(pathPtr);
        }
    }
}

/// <summary>An error whose text is shown to the player as it is.</summary>
public sealed class UserError(string message) : Exception(message);

/// <summary>Microsoft's C++ files, which the game needs. Where one is missing, broken or a 32-bit one, Windows stops the
/// game as it starts ("The application was unable to start correctly (0xc000007b)").</summary>
public static class CppFiles
{
    static readonly string[] Files = { "vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll", "msvcp140_atomic_wait.dll" };

    /// <summary>The ones that can't be loaded from Windows' own folder.</summary>
    public static List<string> Broken(string? folder = null) => Files.Where(file =>
    {
        if (!System.Runtime.InteropServices.NativeLibrary.TryLoad(Path.Combine(folder ?? Environment.SystemDirectory, file), out var loaded)) return true;
        System.Runtime.InteropServices.NativeLibrary.Free(loaded);
        return false;
    }).ToList();

    /// <summary>The installer the game brings along (Windows asks for permission); where that is not enough, Microsoft's own.</summary>
    public static async Task Install()
    {
        var own = Game.Folder() is { } folder ? Path.Combine(folder, @"Engine\Extras\Redist\en-us\UEPrereqSetup_x64.exe") : "";
        foreach (var how in new[] { "/install", "/repair" })
        {
            if (!File.Exists(own)) break;
            try
            {
                using var installer = Process.Start(new ProcessStartInfo(own, $"{how} /passive /norestart") { UseShellExecute = true });
                if (installer != null) await installer.WaitForExitAsync();
            }
            catch (System.ComponentModel.Win32Exception) { break; }   // not allowed
            if (Broken().Count == 0) return;
        }
        Process.Start(new ProcessStartInfo("https://aka.ms/vs/17/release/vc_redist.x64.exe") { UseShellExecute = true });
        throw new UserError("Run the file your browser just got from Microsoft (vc_redist.x64.exe), restart the PC, then press Play again.");
    }
}

public static class Checklist
{
    public static async Task StartSteam()
    {
        if (Steam.Running()) return;
        var exe = Path.Combine(Steam.Folder()!, "steam.exe");
        if (!File.Exists(exe)) return;
        Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        for (var i = 0; i < 30 && !Steam.Running(); ++i) await Task.Delay(1000);
    }

    static Task Do(Action action) { action(); return Task.CompletedTask; }

    /// <summary>The name a player typed is used when the app finds no Steam account (2 to 32 characters).</summary>
    public static bool UsableName(string? name) => name?.Trim().Length is >= 2 and <= 32;

    /// <summary>What it takes to play: Steam with an account in it, running, and the game.</summary>
    static IEnumerable<Check> Playing(string? typedName)
    {
        var steamInstalled = File.Exists(Path.Combine(Steam.Folder()!, "steam.exe"));
        yield return steamInstalled ? new Check(true, "Steam is installed") : new Check(false, "Steam isn't installed (store.steampowered.com)");
        if (Steam.Account() is { } account) yield return new Check(true, $"Signed in to Steam as {account.Name}");
        else if (UsableName(typedName)) yield return new Check(true, $"Playing as {typedName!.Trim()} (the app can't see your Steam account)");
        else if (typedName == null) yield return new Check(false, $"Sign in to Steam ({Steam.Why})");
        else yield return new Check(false, $"Type your name above (no Steam account seen: {Steam.Why})");
        yield return Steam.Running() ? new Check(true, "Steam is running") : new Check(false, "Steam isn't running", StartSteam);
        // Where Steam keeps it, else the folder the player chose with Game folder.
        if (Game.SteamFolder() != null) yield return new Check(true, "Highguard is installed");
        else if (Game.ChosenFolder() is { } chosen) yield return new Check(true, $"Highguard is installed (the folder you chose: {chosen})");
        else if (Settings.Load().GameFolder is { Length: > 0 } gone)
            yield return new Check(false, $"Highguard isn't in the folder you chose: {gone}");
        else yield return new Check(false, "Highguard isn't installed. Owned it on Steam before shutdown? Press Set up to reinstall (steam://install/4128260). Accounts without a Steam license can't download it there.",
                                    () => Do(Game.Install));
        if (Game.Folder() is { } gameFolder)
        {
            yield return CppFiles.Broken().Count == 0 ? new Check(true, "Windows has the C++ files the game needs")
                                                      : new Check(false, "Windows is missing files the game needs (Microsoft Visual C++)", CppFiles.Install);
            static string FileList(List<string> items) =>
                string.Join(", ", items.Take(12)) + (items.Count > 12 ? $" (+{items.Count - 12} more)" : "");
            var report = GameIntegrity.Inspect(gameFolder);
            var dismissed = new HashSet<string>(Settings.Load().DismissedExtraFiles ?? new(), StringComparer.OrdinalIgnoreCase);
            var activeExtra = report.ExtraFiles.Where(f => !dismissed.Contains(f)).ToList();
            var activeModified = report.ModifiedCore.Where(f => !dismissed.Contains(f)).ToList();
            if (report.HasProtectedSteamConflict)
            {
                const string steamRel = @"Engine\Binaries\ThirdParty\Steamworks\Steamv157\Win64";
                var extraSteam = report.SteamApiIssues.Where(x => !x.Equals("steam_api64.dll", StringComparison.OrdinalIgnoreCase)).ToList();
                var text = extraSteam.Count > 0
                    ? $"start_protected_game.exe conflicts with modified or extra Steam files in {steamRel} ({FileList(report.SteamApiIssues)}). Delete the extra files there, then Verify game files in Steam."
                    : "start_protected_game.exe conflicts with a modified steam_api64.dll. Verify game files in Steam to restore the original file.";
                yield return new Check(
                    false,
                    text,
                    extraSteam.Count > 0 ? () => Do(() => Game.OpenFolder(steamRel)) : () => Do(Game.VerifyInSteam),
                    Warning: true,
                    FixLabel: extraSteam.Count > 0 ? "Open folder" : "Verify in Steam");
            }
            if (activeExtra.Count > 0)
                yield return new Check(
                    false,
                    $"Extra files in your Highguard folder can crash the game (Steam Verify won't remove them). Delete or move these out: {FileList(activeExtra)}.",
                    () => Do(() => Game.OpenFolder()),
                    Warning: true,
                    FixLabel: "Open folder",
                    DismissItems: activeExtra);
            if (activeModified.Count > 0)
                yield return new Check(
                    false,
                    $"Modified game files detected ({FileList(activeModified)}). Another launcher or patch may crash the game. Verify game files in Steam.",
                    () => Do(Game.VerifyInSteam),
                    Warning: true,
                    FixLabel: "Verify in Steam",
                    DismissItems: activeModified);
            if (activeExtra.Count == 0 && activeModified.Count == 0 && !report.HasProtectedSteamConflict)
                yield return new Check(true, report.ExtraFiles.Count > 0 || report.ModifiedCore.Count > 0
                    ? "Highguard game files checked (warning dismissed)"
                    : "Highguard game files are unmodified");
        }
    }

    /// <summary>The network between the players and the server: Tailscale, or Radmin VPN.</summary>
    static IEnumerable<Check> Network()
    {
        if (Tailscale.Address() is { } tailnet) yield return new Check(true, $"Connected through Tailscale ({tailnet})");
        else if (Radmin.Address() is { } radmin) yield return new Check(true, $"Connected through Radmin VPN ({radmin})");
        else if (Tailscale.App() == null) yield return new Check(false, "Tailscale isn't installed", () => Do(Tailscale.Download));
        else yield return new Check(false, "Tailscale isn't connected (sign in to it)", () => Do(Tailscale.Open));
    }

    /// <summary>To join: what it takes to play, then the way to the server.</summary>
    public static async Task<List<Check>> ForJoining(string? hostAddress, string? typedName = null)
    {
        if (string.IsNullOrEmpty(hostAddress)) hostAddress = (await Listed.Find())?.Address;
        var checks = Playing(typedName).ToList();
        if (!string.IsNullOrEmpty(hostAddress) && !Listed.Public(hostAddress)) checks.AddRange(Network());
        if (string.IsNullOrEmpty(hostAddress)) { checks.Add(new Check(false, "No server found (is this PC online?)")); return checks; }
        var lobby = await Lobby.Info(hostAddress) != null;
        checks.Add(lobby ? new Check(true, $"Found the server ({hostAddress})")
                         : new Check(false, $"The server doesn't answer ({hostAddress})"));
        if (!lobby)
        {
            checks.Add(new Check(false, Hosts.Ours() == hostAddress
                ? "Can't verify setup while the server isn't answering (check VPN, firewall, or internet)"
                : "This PC isn't set up yet (waiting until the server answers)"));
        }
        else
        {
            var set = Hosts.Ours() == hostAddress && await Lobby.GameReaches();
            checks.Add(set ? new Check(true, "This PC is set up to join")
                           : new Check(false, "This PC isn't set up yet", () => Prepare(hostAddress)));
        }
        return checks;
    }

    /// <summary>Gets this PC ready to join, in one administrator run. With voice chat on, that run then stays for it
    /// (VoiceAddress.cs).</summary>
    static async Task Prepare(string hostAddress)
    {
        var (pem, error) = await Lobby.FetchCertificate(hostAddress);
        if (pem == null) throw new UserError(error ?? "The server's certificate could not be verified.");
        var file = Path.Combine(Path.GetTempPath(), $"highguard-connect-{Guid.NewGuid():N}.crt");
        try
        {
            await using (var fs = new FileStream(file, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            await using (var sw = new StreamWriter(fs, new UTF8Encoding(false)))
                await sw.WriteAsync(pem);
            var code = Game.WantsVoice() ? VoiceAddress.KeepCode(hostAddress, file) : Program.AsAdminCode("prepare", hostAddress, file);
            if (code != 0)
                throw new UserError(Program.ExplainAdminError(code));
        }
        finally
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

}
