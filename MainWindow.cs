// The window: a Join tab, and a Host tab where the hosting part is there. Each shows a checklist of what the PC needs
// (Checks.cs): the app fixes what it can, and says what the player does themselves.
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HighguardLauncher;

public sealed class MainWindow : Form
{
    readonly Settings _settings = Settings.Load();
    HostSetup? _host = HostSetup.Find();

    // Join
    readonly ComboBox _hostAddress = new() { Width = 320, DropDownStyle = ComboBoxStyle.DropDown };
    readonly TextBox _myName = new() { Width = 200, MaxLength = 32 };
    FlowLayoutPanel? _nameRow;
    readonly ListView _joinChecks = ChecklistView();
    readonly Label _joinStatus = Status();
    readonly Button _joinFix = new() { Text = "Set up", AutoSize = true };
    readonly Button _play = new() { Text = "Play", AutoSize = true };
    readonly Button _undo = new() { Text = "Remove setup", AutoSize = true };
    readonly Button _gameFolder = new() { Text = "Game folder...", AutoSize = true };
    // How the others are doing, from the host's lobby.
    readonly Label _othersNow = new() { AutoSize = true, MaximumSize = new Size(720, 0), Margin = new Padding(3, 0, 3, 3) };
    readonly ListView _others = PeopleView();
    readonly System.Windows.Forms.Timer _othersPoll = new() { Interval = 4000 };

    // Host
    readonly TextBox _myAddress = new() { Width = 200 };
    readonly NumericUpDown _bots = new() { Minimum = 0, Maximum = 9, Width = 60 };
    readonly ListView _hostChecks = ChecklistView();
    readonly Label _hostStatus = Status();
    readonly Button _hostFix = new() { Text = "Set up", AutoSize = true };
    readonly Button _hostAgain = new() { Text = "Refresh", AutoSize = true };
    readonly Button _start = new() { Text = "Start hosting", AutoSize = true };
    readonly Button _stop = new() { Text = "Stop hosting", AutoSize = true, Visible = false };
    // While hosting: everyone in the lobby and in matches, one line each.
    readonly ListView _lobbyPeople = PeopleView();
    readonly Label _lobbyCounter = new() { AutoSize = true, Margin = new Padding(3, 0, 3, 3), Font = new Font("Segoe UI", 11f, FontStyle.Bold) };
    int _polls;
    readonly System.Windows.Forms.Timer _poll = new() { Interval = 3000 };
    Process? _lobby;     // the lobby this app started
    bool _attached;      // a lobby on this PC that was started without this app: shown, and left alone on closing
    bool Hosting => _lobby != null || _attached;

    List<Check> _joinList = new(), _hostList = new();
    readonly TabControl _tabs = new() { Dock = DockStyle.Fill };
    // Only shown while the app updates itself, or when it can't.
    readonly LinkLabel _newer = new() { Dock = DockStyle.Top, Height = 34, Padding = new Padding(14, 0, 0, 0), TextAlign = ContentAlignment.MiddleLeft, BackColor = Color.LemonChiffon, Visible = false };

    public MainWindow(bool stay)
    {
        Text = "Highguard Connect";
        Width = 780;
        Height = 620;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI", 10f);
        _tabs.TabPages.Add(JoinPage());
        if (_host != null)
        {
            _tabs.TabPages.Add(HostPage());
            _tabs.SelectedIndex = 1;
        }
        _tabs.SelectedIndexChanged += async (_, _) => await ShowGuideAndCheck();
        Controls.Add(_tabs);
        Controls.Add(_newer);
        _newer.LinkClicked += (_, _) => Updates.Download();
        FormClosing += (_, _) => { if (!_attached) StopHosting(); };
        _othersPoll.Tick += async (_, _) => { if (_tabs.SelectedIndex == 0 && WindowState != FormWindowState.Minimized) await ShowOthers(); };
        _othersPoll.Start();
        Shown += async (_, _) => await Update(stay);
        Shown += async (_, _) => await ShowGuideAndCheck();
    }

    bool _used;   // something was pressed: the app doesn't restart by itself any more

    /// <summary>Gets a newer version and changes to it. Where the app can't do that itself it shows a link instead.</summary>
    async Task Update(bool stay)
    {
        if (await Updates.Newer() is not { } release) return;
        const string link = "Download it";
        _newer.Text = $"Updating to version {release.Version}...";
        _newer.LinkArea = new LinkArea(0, 0);
        Height += _newer.Height;
        _newer.Visible = true;
        if (!stay && await Updates.Get(release, percent => _newer.Text = $"Updating to version {release.Version}... {percent}%"))
        {
            if (!_used && !Hosting && Updates.HandOver()) Application.Exit();
            else _newer.Text = $"Version {release.Version} opens next time.";
            return;
        }
        _newer.Text = $"Version {release.Version} is out. {link}";
        _newer.LinkArea = new LinkArea(_newer.Text.Length - link.Length, link.Length);
    }

    async Task ShowGuideAndCheck()
    {
        var hosting = _tabs.SelectedIndex == 1;
        if (hosting) await RefreshHost(); else await RefreshJoin();
        // The steps only where something is still to be done.
        if ((hosting ? _hostList : _joinList).All(c => c.Ok)) return;
        if (hosting && _host != null && !_settings.HideHostGuide3) _settings.HideHostGuide3 = Guide.Show(this, HostSteps());
        if (!hosting && !_settings.HideJoinGuide3) _settings.HideJoinGuide3 = Guide.Show(this, Guide.Join);
        _settings.Save();
    }

    Guide.Text HostSteps()
    {
        return Guide.Host;
    }

    static ListView ChecklistView()
    {
        var view = new ListView { View = View.Details, HeaderStyle = ColumnHeaderStyle.None, FullRowSelect = true, Width = 720, MultiSelect = false, Visible = false };
        view.Columns.Add("", 40);
        view.Columns.Add("", 670);
        return view;
    }

    static ListView PeopleView()
    {
        var view = new ListView { View = View.Details, HeaderStyle = ColumnHeaderStyle.Nonclickable, FullRowSelect = true, Width = 720, Height = 170, MultiSelect = false };
        view.Columns.Add("Player", 230);
        view.Columns.Add("Status", 480);
        return view;
    }

    /// <summary>What is still missing, one line each; nothing at all when all is well.</summary>
    static void Fill(ListView view, List<Check> checks)
    {
        var missing = checks.Where(c => !c.Ok).ToList();
        view.BeginUpdate();
        view.Items.Clear();
        foreach (var c in missing) view.Items.Add(new ListViewItem(new[] { "✖", c.Text }) { ForeColor = Color.DarkRed });
        view.EndUpdate();
        view.Visible = missing.Count > 0;
        if (missing.Count > 0) view.Height = view.Items[^1].Bounds.Bottom + 24;
    }

    static string Missing(List<Check> checks) =>
        checks.All(c => c.Ok) ? "Ready." : checks.Any(c => !c.Ok && c.Fix != null) ? "Press Set up." : "Fix the red lines, then press Refresh.";

    static Label Status() => new() { AutoSize = false, Width = 720, Height = 48, ForeColor = Color.FromArgb(40, 40, 40) };

    static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Margin = new Padding(0, 3, 0, 3) };
        row.Controls.AddRange(controls);
        return row;
    }

    static Label Words(string text, int width = 0) => width > 0
        ? new Label { Text = text, Width = width, TextAlign = ContentAlignment.MiddleLeft, Height = 28 }
        : new Label { Text = text, AutoSize = true, MaximumSize = new Size(720, 0), Margin = new Padding(3, 6, 3, 6) };

    static FlowLayoutPanel Column(params Control[] controls)
    {
        var column = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(14) };
        column.Controls.AddRange(controls);
        return column;
    }

    static LinkLabel GuideLink(Func<Guide.Text> which, IWin32Window owner)
    {
        var link = new LinkLabel { Text = "Setup steps", AutoSize = true, Margin = new Padding(3, 6, 3, 3) };
        link.LinkClicked += (_, _) => Guide.Show(owner, which());
        return link;
    }

    // ------------------------------------------------------------------ join

    TabPage JoinPage()
    {
        _hostAddress.Text = _settings.HostAddress;
        _myName.Text = _settings.Name;
        _myName.Leave += async (_, _) => { Remember(); await RefreshJoin(find: false); };
        _hostAddress.Leave += async (_, _) => await RefreshJoin(find: false);
        _hostAddress.SelectedIndexChanged += async (_, _) => await RefreshJoin(find: false);
        _joinFix.Click += async (_, _) => await Run(_joinFix, _joinStatus, FixJoin);
        _play.Click += async (_, _) => await Run(_play, _joinStatus, Play);
        _undo.Click += async (_, _) => await Run(_undo, _joinStatus, Undo);
        _gameFolder.Click += async (_, _) => await Run(_gameFolder, _joinStatus, ChooseGameFolder);
        var again = new Button { Text = "Refresh", AutoSize = true };
        again.Click += async (_, _) => await RefreshJoin(find: true);
        var page = new TabPage("Join");
        // Only when the app can't see the Steam account: the player names themselves (a name nobody else has).
        _myName.PlaceholderText = "the name others see";
        _nameRow = Row(Words("Your name", 110), _myName);
        _nameRow.Visible = Steam.Account() == null;
        page.Controls.Add(Column(
            Row(Words("Host", 110), _hostAddress, again),
            _nameRow,
            _joinChecks,
            Row(_play, _joinFix, _gameFolder, _undo),
            _joinStatus,
            _othersNow,
            _others,
            GuideLink(() => Guide.Join, this)));
        _others.Visible = false;
        return page;
    }

    /// <summary>The chosen host's address: a found host's line names it in brackets; a typed address is used as is.</summary>
    string? TypedHost()
    {
        var match = System.Text.RegularExpressions.Regex.Match(_hostAddress.Text, @"\d{1,3}(\.\d{1,3}){3}");
        return match.Success && System.Net.IPAddress.TryParse(match.Value, out _) ? match.Value : null;
    }

    async Task FindHosts()
    {
        Say(_joinStatus, "Looking for hosts...");
        // While this PC hosts, its own lobby is listed too (the host joins it like any other player).
        var own = Hosting ? _myAddress.Text.Trim() : null;
        var found = await HostFinder.Find(own ?? _settings.HostAddress, includeSelf: own != null);
        var typed = TypedHost();
        _hostAddress.BeginUpdate();
        _hostAddress.Items.Clear();
        foreach (var host in found) _hostAddress.Items.Add($"{host.Host} is hosting ({host.Address})");
        _hostAddress.EndUpdate();
        // Keep a choice that still answers; else take the first host found.
        if (found.Count > 0 && (typed == null || found.All(h => h.Address != typed))) _hostAddress.SelectedIndex = 0;
        else if (typed != null && found.FirstOrDefault(h => h.Address == typed) is { } same)
            _hostAddress.Text = $"{same.Host} is hosting ({same.Address})";
    }

    async Task RefreshJoin(bool find = true)
    {
        if (find) await FindHosts();
        if (_nameRow != null) _nameRow.Visible = Steam.Account() == null;
        _joinList = await Checklist.ForJoining(TypedHost(), _myName.Text);
        Fill(_joinChecks, _joinList);
        _joinFix.Visible = _joinList.Any(c => !c.Ok && c.Fix != null);
        Say(_joinStatus, Missing(_joinList));
        await ShowOthers();
    }

    /// <summary>Who is on, what each is doing and how the match stands: what the host's own list shows.</summary>
    async Task ShowOthers()
    {
        var status = TypedHost() is { } address ? await Lobby.Status(address) : null;
        _others.Visible = status != null;
        _othersNow.Text = status == null ? "" : string.Join(". ", new[] { "headline", "detail" }.Select(k => status[k]?.ToString() ?? "").Where(t => t.Length > 0)) + ".";
        if (status != null) ShowPeople(_others, status);
    }

    /// <summary>Everyone a lobby knows, one line each, as its status page has them.</summary>
    static void ShowPeople(ListView view, JsonObject status)
    {
        static IEnumerable<JsonNode> Each(JsonNode of, string what) => (of[what] as JsonArray ?? new()).OfType<JsonNode>();
        static string Text(JsonNode of, string what) => of[what]?.ToString() ?? "";
        var rows = Each(status, "people").Select(p => (Name: Text(p, "name"), Kind: Text(p, "kind"), Doing: Text(p, "doing")))
            .OrderBy(p => p.Kind == "ready" ? 0 : p.Kind == "idle" ? 1 : 2)
            .Select(p => (p.Name, Doing: p.Doing == "In the lobby" ? "Idle" : p.Doing,
                          Color: p.Kind == "ready" ? Color.DarkGreen : p.Doing == "In the lobby" ? Color.DarkGoldenrod : Color.Gray)).ToList();
        foreach (var match in Each(status, "matches"))
            rows.AddRange(Each(match, "players").OrderBy(p => Text(p, "team")).Select(p => (Text(p, "name"),
                Text(p, "connection") == "left" ? "Left the match" : $"{Text(match, "title")}: {Text(match, "stage")}", Color.SteelBlue)));
        if (rows.Count == 0) rows.Add(("Nobody yet", "", Color.Gray));
        // Drawn anew only when it has changed: it would flicker.
        if (rows.Select(r => (r.Name, r.Doing)).SequenceEqual(view.Items.Cast<ListViewItem>().Select(i => (i.Text, i.SubItems[1].Text)))) return;
        view.BeginUpdate();
        view.Items.Clear();
        foreach (var (name, doing, color) in rows) view.Items.Add(new ListViewItem(new[] { name, doing }) { ForeColor = color });
        view.EndUpdate();
    }

    void Remember()
    {
        _settings.HostAddress = TypedHost() ?? _settings.HostAddress;
        _settings.Name = _myName.Text.Trim();
        _settings.Save();
    }

    async Task FixJoin()
    {
        Remember();
        await FixAll(_joinList, _joinStatus);
        await RefreshJoin(find: false);
    }

    async Task FixAll(List<Check> checks, Label status)
    {
        foreach (var check in checks.Where(c => !c.Ok && c.Fix != null))
        {
            Say(status, "Setting up: " + check.Text);
            await check.Fix!();
        }
    }

    async Task Play()
    {
        Remember();
        var address = TypedHost() ?? throw new UserError("Pick a host, or type their address.");
        await RefreshJoin(find: false);
        if (_joinList.Any(c => !c.Ok)) await FixJoin();
        if (_joinList.Any(c => !c.Ok)) throw new UserError("Not ready yet: see the red lines.");
        // The Steam account's name, or (the app can't see the account) the name the player typed.
        var (id, name) = Steam.Account() is { } steam ? (steam.Id, steam.Name) : ("", _myName.Text.Trim());
        var answer = await Lobby.Tell(address, id, name);
        if (answer == 409) throw new UserError($"Someone else already has the name {name}. Type another one in Your name.");
        if (answer != 200) throw new UserError("The host's lobby didn't answer.");
        var voice = !Game.WantsVoice() || (await Lobby.Info(address))?["voice"]?.GetValue<bool>() != true ? ""
            : VoiceAddress.Keep() ? " Voice chat is on." : " Voice chat is off: Windows wasn't allowed to set it up.";
        var how = Game.HowItStarts();
        Game.Start();
        Say(_joinStatus, $"Starting Highguard {how} as {name}.{voice} In the game you can invite the others to your party, or just press Play.");
    }

    /// <summary>Highguard installed where the app can't find it through Steam: the player shows the app its folder.
    /// The folder is only remembered (Settings.GameFolder); nothing in it is changed.</summary>
    async Task ChooseGameFolder()
    {
        using var pick = new FolderBrowserDialog
        {
            Description = "Choose the folder Highguard is in",
            UseDescriptionForTitle = true,
            ShowNewFolderButton = false,
            InitialDirectory = Game.Folder() ?? (_settings.GameFolder.Length > 0 ? _settings.GameFolder : ""),
        };
        if (pick.ShowDialog(this) != DialogResult.OK) return;
        var folder = Game.Usable(pick.SelectedPath)
                     ?? throw new UserError($"No Highguard in {pick.SelectedPath}. It needs start_protected_game.exe or HighguardClient-Win64-Shipping.exe (in Highguard\\Binaries\\Win64), and the game's files in Highguard\\Content\\Paks.");
        _settings.GameFolder = folder;
        _settings.Save();
        await RefreshJoin(find: false);
        Say(_joinStatus, Game.SteamFolder() != null
            ? $"Remembered {folder}. Steam's own install is found too, so Play starts the game through Steam."
            : $"Using Highguard in {folder}. Play starts it {Game.HowItStarts()} (Steam still has to run).");
    }

    async Task Undo()
    {
        Say(_joinStatus, "Windows will ask for permission once.");
        var done = Program.AsAdmin("undo");
        await RefreshJoin(find: false);
        Say(_joinStatus, done ? "Setup removed. Highguard on this PC is back to normal."
                              : "Nothing was removed (Windows permission was declined).");
    }

    // ------------------------------------------------------------------ host

    TabPage HostPage()
    {
        var page = new TabPage("Host");
        // The server copy is one the player points the app at. To play too they join their own lobby in the Join tab.
        var serverCopy = new Label { AutoSize = false, Width = 420, Height = 28, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true };
        var choose = new Button { Text = "Choose...", AutoSize = true };
        void ShowServerCopy() => serverCopy.Text = _host!.HasGame ? Directory.GetParent(_host.Game)!.Parent!.Parent!.Parent!.FullName : "not chosen yet";
        ShowServerCopy();
        choose.Click += async (_, _) => await Run(choose, _hostStatus, async () =>
        {
            using var pick = new FolderBrowserDialog { Description = "Choose the server copy's folder", UseDescriptionForTitle = true, ShowNewFolderButton = false };
            if (pick.ShowDialog(this) != DialogResult.OK) return;
            try { _host = await Task.Run(() => _host!.WithServerCopy(pick.SelectedPath)); }
            catch (InvalidOperationException e) { throw new UserError(e.Message); }
            ShowServerCopy();
            await RefreshHost();
        });
        _myAddress.Text = Tailscale.Address() ?? Radmin.Address() ?? Address.Mine().Address ?? "";
        _bots.Value = Math.Clamp(_settings.Bots, 0, 9);
        // While hosting, the bots per match go to the lobby as they are changed: the next match takes them.
        _bots.ValueChanged += async (_, _) =>
        {
            if (_showing) return;
            _settings.Bots = (int)_bots.Value;
            _settings.Save();
            if (Hosting) Say(_hostStatus, await Lobby.SetBots(_settings.Bots) ? $"Next match: {_settings.Bots} bots." : "The lobby did not take the change.");
        };
        _hostFix.Click += async (_, _) => await Run(_hostFix, _hostStatus, async () => { await FixAll(_hostList, _hostStatus); await RefreshHost(); });
        _start.Click += async (_, _) => await Run(_start, _hostStatus, StartHosting);
        _stop.Click += (_, _) => { StopHosting(); Say(_hostStatus, "Hosting stopped."); };
        _poll.Tick += async (_, _) => await ShowHostState();
        var copy = new Button { Text = "Copy", AutoSize = true };
        copy.Click += (_, _) => { if (_myAddress.Text.Length > 0) Clipboard.SetText(_myAddress.Text.Trim()); Say(_hostStatus, "Address copied."); };
        _hostAgain.Click += async (_, _) => await RefreshHost();
        var address = Row(Words("Address", 110), _myAddress, copy);
        var bots = Row(Words("Bots", 110), _bots);
        var server = Row(Words("Server copy", 110), serverCopy, choose);
        var buttons = Row(_start, _stop, _hostFix, _hostAgain);
        page.Controls.Add(Column(address, bots, server, _hostChecks, buttons, _hostStatus, _lobbyCounter, _lobbyPeople, GuideLink(HostSteps, this)));
        return page;
    }

    async Task RefreshHost()
    {
        if (_host == null) return;
        // Off the window's thread: the firewall check asks PowerShell, which takes about a second.
        var host = _host;
        _hostList = await Task.Run(() => Checklist.ForHosting(host));
        Fill(_hostChecks, _hostList);
        _hostFix.Visible = _hostList.Any(c => !c.Ok && c.Fix != null);
        _hostAgain.Visible = _hostList.Any(c => !c.Ok);
        // A lobby that already runs here (started without the app) is shown as this app's own would be.
        if (!Hosting && await Lobby.Info("127.0.0.1") is { } running)
        {
            _attached = _showing = true;   // its bots are shown, not saved as this app's own
            _bots.Value = Math.Clamp((int?)running["bots"] ?? 0, 0, 9);
            _showing = false;
            ShowHosting();
        }
        if (!Hosting) Say(_hostStatus, Missing(_hostList));
    }

    async Task StartHosting()
    {
        var host = _host!;
        if (!host.HasGame) throw new UserError("Choose the server copy first.");
        var address = _myAddress.Text.Trim();
        if (!System.Net.IPAddress.TryParse(address, out _)) throw new UserError("Your address isn't a valid address.");
        await RefreshHost();
        if (Hosting) return;   // one runs here already: shown now
        if (Process.GetProcessesByName("HighguardLobby").Length > 0) throw new UserError("A lobby is running that doesn't answer; close it first.");
        if (_hostList.Any(c => !c.Ok && c.Fix != null))
        {
            await FixAll(_hostList, _hostStatus);
            await RefreshHost();   // what Set up fixed shows green (Steam started, ...)
        }
        _settings.Bots = (int)_bots.Value;
        _settings.Save();
        var info = new ProcessStartInfo(host.Lobby) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = host.LobbyRoot };
        // --serve: it starts itself again if it ever ends by itself.
        foreach (var a in new[] { "--serve", "--root", host.LobbyRoot, "--public-host", address }) info.ArgumentList.Add(a);
        if (Steam.Account() is { } me) { info.ArgumentList.Add("--host-name"); info.ArgumentList.Add(me.Name); }   // shown to the others
        info.Environment["HGS_BOTS"] = _bots.Value.ToString();
        File.WriteAllText(Path.Combine(host.LobbyRoot, "guests.seats"), "{}");
        _lobby = Process.Start(info);
        Say(_hostStatus, "Starting the lobby...");
        for (var i = 0; i < 40 && await Lobby.Info("127.0.0.1") == null; ++i) await Task.Delay(1000);
        if (await Lobby.Info("127.0.0.1") == null) { StopHosting(); throw new UserError($"The lobby didn't start (its log: {host.Log})."); }
        ShowHosting();
        await ShowHostState();
    }

    void ShowHosting()
    {
        _start.Visible = false;
        _stop.Visible = true;
        _polls = 0;
        _poll.Start();
    }


    bool _showing;   // the Bots box is being filled from a running lobby, not by the host

    async Task ShowHostState()
    {
        if (!Hosting) return;
        if (_attached && Process.GetProcessesByName("HighguardLobby").Length == 0) { StopHosting(); Say(_hostStatus, "The lobby was closed."); return; }
        if (_lobby is { HasExited: true }) { StopHosting(); Say(_hostStatus, $"The lobby stopped (its log: {_host!.Log})."); return; }
        // The checklist again every 30 s (Steam started, Tailscale dropped, ...).
        if (++_polls % 10 == 0) await RefreshHost();
        var info = await Lobby.Info("127.0.0.1");
        if (info == null)
        {
            Say(_hostStatus, "The lobby is starting again...");
            return;
        }
        // A lobby that started itself again has the bots it was started with: it is told what was picked since.
        if (!_attached && (int?)info["bots"] != _settings.Bots) await Lobby.SetBots(_settings.Bots);
        if (await Lobby.Status("127.0.0.1") is { } status)
        {
            ShowPeople(_lobbyPeople, status);
            _lobbyCounter.Text = status["counter"]?.ToString() ?? "";
        }
        // When the next match starts.
        int Count(string key) => (info[key] as JsonArray)?.Count ?? 0;
        var ready = Count("ready");
        var startsIn = int.TryParse(info["startsIn"]?.ToString(), out var seconds) ? seconds : -1;
        var next = ready == 0 ? ""
            : info["inLine"]?.ToString() is { Length: > 0 } why ? $" In line until a match ends ({why})."
            : startsIn >= 0 ? $" The match starts in {startsIn} s."
            : ready == 1 && Count("notReady") + Count("coming") == 0 ? " Waiting for a second player."
            : " Waiting for the others to press Play.";
        Say(_hostStatus, $"Hosting.{next}");
    }

    void StopHosting()
    {
        _poll.Stop();
        try { if (_lobby is { HasExited: false }) _lobby.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) { }
        if (_attached)
            foreach (var process in Process.GetProcessesByName("HighguardLobby"))
                try { process.Kill(entireProcessTree: true); }
                catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }
        _lobby = null;
        _attached = false;
        _start.Visible = _start.Enabled = true;
        _stop.Visible = false;
        _lobbyPeople.Items.Clear();
        _lobbyCounter.Text = "";
    }

    // ------------------------------------------------------------------ helpers

    static void Say(Label label, string text) => label.Text = text;

    async Task Run(Button button, Label status, Func<Task> work)
    {
        _used = true;
        button.Enabled = false;
        try { await work(); }
        catch (UserError e) { Say(status, e.Message); }
        catch (Exception e) { Say(status, "Something went wrong: " + e.Message); }
        finally { if (button != _start || !Hosting) button.Enabled = true; }
    }
}

/// <summary>What a player does themselves (the app cannot): shown once per tab, with "Don't show again".</summary>
public static class Guide
{
    public sealed record Text(string Title, string Body);

    public static readonly Text Join = new("Before you join",
        "1. Install Steam and Highguard, and sign in to Steam.\r\n" +
        "2. Install Tailscale (tailscale.com/download) and sign in.\r\n" +
        "3. Accept the host's invite link.\r\n" +
        "4. Press Set up, and say Yes when Windows asks.\r\n" +
        "5. Pick the host and press Play. In the game you can invite the others to your party, or just press Play.\r\n" +
        "6. Voice chat is the game's own, push to talk. Windows asks once each time you play to set it up, and it undoes itself when " +
        "you close the game. Don't want it? Set Preferred Voice Chat to None in the game's settings.\r\n\r\n" +
        "Highguard is installed but not found? Press Game folder.\r\n" +
        "Remove setup puts this PC back to normal.");

    public static readonly Text Host = new("Before you host",
        "1. Install Tailscale (tailscale.com/download) and sign in.\r\n" +
        "2. On login.tailscale.com/admin/machines, click ... next to this PC, then Share..., and send each player the link. " +
        "They can reach this PC and nothing else of yours.\r\n" +
        "3. Press Choose... and pick the server copy's folder (it is not part of this app).\r\n" +
        "4. Press Set up, and say Yes when Windows asks.\r\n" +
        "5. Press Start hosting. Matches start by themselves once everyone has pressed Play in the game. To play too, " +
        "join your own lobby in the Join tab.");

    /// <summary>Shows the guide; true when "Don't show again" was ticked.</summary>
    public static bool Show(IWin32Window owner, Text text)
    {
        using var form = new Form
        {
            Text = text.Title, Width = 660, Height = 360, FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
            StartPosition = FormStartPosition.CenterParent, Font = new Font("Segoe UI", 10f),
        };
        var body = new Label { Text = text.Body, Dock = DockStyle.Fill, Padding = new Padding(14) };
        var never = new CheckBox { Text = "Don't show again", AutoSize = true, Margin = new Padding(14, 8, 3, 8) };
        var ok = new Button { Text = "OK", DialogResult = DialogResult.OK, AutoSize = true };
        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 48, FlowDirection = FlowDirection.LeftToRight };
        bottom.Controls.Add(never);
        bottom.Controls.Add(ok);
        form.Controls.Add(body);
        form.Controls.Add(bottom);
        form.AcceptButton = ok;
        form.ShowDialog(owner);
        return never.Checked;
    }
}

/// <summary>The hosting part on this PC: the host folder beside the app, with the lobby program, the server library and
/// their data. The server copy is one the player has and points the app at.</summary>
public sealed record HostSetup(string Lobby, string LobbyRoot, string Game)
{
    const string ServerExe = "HighguardClient-Win64-Shipping.exe";

    public string Log => Path.Combine(LobbyRoot, "logs", "lobby.log");

    public bool HasGame => Game.Length > 0 && File.Exists(Game);

    internal static JsonNode? ReadConfig(string path)
    {
        try { return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) : null; }
        catch (Exception e) when (e is IOException or JsonException) { return null; }
    }

    public static HostSetup? Find()
    {
        // The lobby keeps its own folder in host\lobby.
        var host = Path.Combine(AppContext.BaseDirectory, "host");
        var lobby = Path.Combine(host, "HighguardLobby.exe");
        var root = Path.Combine(host, "lobby");
        return File.Exists(lobby) ? new HostSetup(lobby, root, ReadConfig(Path.Combine(root, "lobby.config.json"))?["ServerGame"]?.ToString() ?? "") : null;
    }

    /// <summary>Points the lobby at the server copy a player chose (its folder, or one inside it). Returns the setup with
    /// it; throws with a reason the player can read.</summary>
    public HostSetup WithServerCopy(string chosen)
    {
        var start = new DirectoryInfo(chosen);
        var candidates = new List<string> { Path.Combine(start.FullName, ServerExe), Path.Combine(start.FullName, @"Highguard\Binaries\Win64", ServerExe) };
        for (var up = start.Parent; up != null && candidates.Count < 8; up = up.Parent) candidates.Add(Path.Combine(up.FullName, ServerExe));
        var exe = candidates.FirstOrDefault(File.Exists)
                  ?? throw new InvalidOperationException($"No {ServerExe} in {chosen} (choose the server copy's folder).");
        // The server library works with one build only: the hosting part says which.
        var hosting = Path.GetDirectoryName(Lobby)!;
        var wanted = Path.Combine(hosting, "server-build.sha256");
        if (File.Exists(wanted))
        {
            using var stream = File.OpenRead(exe);
            if (!Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream)).Equals(File.ReadAllText(wanted).Trim(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("That is not the server build the host uses (the server library works with that one build only).");
        }
        var build = Directory.GetParent(exe)!.Parent!.Parent!.Parent!.FullName;   // ...\Highguard\Binaries\Win64\x.exe
        var paks = Path.Combine(build, @"Highguard\Content\Paks");
        if (!Directory.Exists(paks) || !Directory.EnumerateFiles(paks, "*.utoc").Any())
            throw new InvalidOperationException($"The server copy has no game content ({paks} is empty or missing).");
        Directory.CreateDirectory(LobbyRoot);
        var config = new JsonObject
        {
            ["Bind"] = "127.0.0.1", ["Port"] = 17350, ["PublicHost"] = "127.0.0.1",
            ["DataDir"] = Path.Combine(hosting, "data"),
            ["ServerGame"] = exe,
            ["ServerLibrary"] = Path.Combine(hosting, "hgserver.dll"),
            ["GuestsFile"] = Path.Combine(LobbyRoot, "guests.seats"),
        };
        File.WriteAllText(Path.Combine(LobbyRoot, "lobby.config.json"), config.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        return this with { Game = exe };
    }
}
