// The window: the server, a checklist of what the PC needs to join it (Checks.cs), Play, and how the others are doing. The
// app fixes what it can, and says what the player does themselves.
using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace HighguardLauncher;

public sealed class MainWindow : Form
{
    readonly Settings _settings = Settings.Load();

    readonly ComboBox _hostAddress = new() { Width = 320, DropDownStyle = ComboBoxStyle.DropDown };
    readonly TextBox _myName = new() { Width = 200, MaxLength = 32 };
    FlowLayoutPanel? _nameRow;
    readonly ListView _joinChecks = ChecklistView();
    readonly Label _joinStatus = Status();
    readonly Button _joinFix = new() { Text = "Set up", AutoSize = true };
    readonly Button _play = new() { Text = "Play", AutoSize = true };
    readonly Button _undo = new() { Text = "Remove setup", AutoSize = true };
    readonly Button _gameFolder = new() { Text = "Game folder...", AutoSize = true };
    // How the others are doing, as the server has it.
    readonly Label _othersNow = new() { AutoSize = true, MaximumSize = new Size(720, 0), Margin = new Padding(3, 0, 3, 3) };
    readonly ListView _others = PeopleView();
    readonly System.Windows.Forms.Timer _othersPoll = new() { Interval = 4000 };
    List<Check> _joinList = new();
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
        Control page = JoinPage();
        Controls.Add(page);
        Controls.Add(_newer);
        _newer.LinkClicked += (_, _) => Updates.Download();
        _othersPoll.Tick += async (_, _) =>
        {
            if (WindowState != FormWindowState.Minimized) await ShowOthers();
        };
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
            if (!_used && Updates.HandOver()) Application.Exit();
            else _newer.Text = $"Version {release.Version} opens next time.";
            return;
        }
        _newer.Text = $"Version {release.Version} is out. {link}";
        _newer.LinkArea = new LinkArea(_newer.Text.Length - link.Length, link.Length);
    }

    async Task ShowGuideAndCheck()
    {
        // The steps only where something is still to be done.
        await RefreshJoin();
        if (_joinList.All(c => c.Ok) || _settings.HideJoinGuide3) return;
        _settings.HideJoinGuide3 = Guide.Show(this, Guide.Join);
        _settings.Save();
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

    Control JoinPage()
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
        // Only when the app can't see the Steam account: the player names themselves (a name nobody else has).
        _myName.PlaceholderText = "the name others see";
        _nameRow = Row(Words("Your name", 110), _myName);
        _nameRow.Visible = Steam.Account() == null;
        _others.Visible = false;
        return Column(
            Row(Words("Server", 110), _hostAddress, again),
            _nameRow,
            _joinChecks,
            Row(_play, _joinFix, _gameFolder, _undo),
            _joinStatus,
            _othersNow,
            _others,
            GuideLink(() => Guide.Join, this));
    }

    /// <summary>The chosen server's address: a found one's line names it in brackets; a typed address is used as is.</summary>
    string? TypedHost()
    {
        var match = System.Text.RegularExpressions.Regex.Match(_hostAddress.Text, @"\d{1,3}(\.\d{1,3}){3}");
        return match.Success && System.Net.IPAddress.TryParse(match.Value, out _) ? match.Value : null;
    }

    async Task FindHosts()
    {
        Say(_joinStatus, "Looking for servers...");
        var found = await HostFinder.Find(_settings.HostAddress);
        var typed = TypedHost();
        _hostAddress.BeginUpdate();
        _hostAddress.Items.Clear();
        foreach (var host in found) _hostAddress.Items.Add($"{host.Host}'s server ({host.Address})");
        _hostAddress.EndUpdate();
        // Keep a choice that still answers; else take the first one found.
        if (found.Count > 0 && (typed == null || found.All(h => h.Address != typed))) _hostAddress.SelectedIndex = 0;
        else if (typed != null && found.FirstOrDefault(h => h.Address == typed) is { } same)
            _hostAddress.Text = $"{same.Host}'s server ({same.Address})";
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

    /// <summary>Who is on, what each is doing and how the match stands.</summary>
    async Task ShowOthers()
    {
        var status = TypedHost() is { } address ? await Lobby.Status(address) : null;
        _others.Visible = status != null;
        _othersNow.Text = status == null ? "" : string.Join(". ", new[] { "headline", "detail" }.Select(k => status[k]?.ToString() ?? "").Where(t => t.Length > 0)) + ".";
        if (status != null) ShowPeople(_others, status);
    }

    /// <summary>Everyone the server knows, one line each, as its status page has them.</summary>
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
        _settings.Key = Settings.PlayerKey();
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
        var address = TypedHost() ?? throw new UserError("Pick a server, or type its address.");
        await RefreshJoin(find: false);
        if (_joinList.Any(c => !c.Ok)) await FixJoin();
        if (_joinList.Any(c => !c.Ok)) throw new UserError("Not ready yet: see the red lines.");
        // The Steam account's name, or (the app can't see the account) the name the player typed.
        var (id, name) = Steam.Account() is { } steam ? (steam.Id, steam.Name) : ("", _myName.Text.Trim());
        var answer = await Lobby.Tell(address, id, name);
        if (answer == 409) throw new UserError($"Someone else already has the name {name}. Type another one in Your name.");
        if (answer != 200) throw new UserError("The server didn't answer.");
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

    // ------------------------------------------------------------------ helpers

    static void Say(Label label, string text) => label.Text = text;

    async Task Run(Button button, Label status, Func<Task> work)
    {
        _used = true;
        button.Enabled = false;
        try { await work(); }
        catch (UserError e) { Say(status, e.Message); }
        catch (Exception e) { Say(status, "Something went wrong: " + e.Message); }
        finally { button.Enabled = true; }
    }
}

/// <summary>What a player does themselves (the app cannot): shown until they tick "Don't show again".</summary>
public static class Guide
{
    public sealed record Text(string Title, string Body);

    public static readonly Text Join = new("Before you join",
        "1. Install Steam and Highguard, and sign in to Steam.\r\n" +
        "2. If the list asks for Tailscale: install it (tailscale.com/download), sign in and accept the server's invite link.\r\n" +
        "3. Press Set up, and say Yes when Windows asks.\r\n" +
        "4. Pick the server and press Play. In the game you can invite the others to your party, or just press Play.\r\n" +
        "5. Voice chat is the game's own, push to talk. Windows asks once each time you play to set it up, and it undoes itself when " +
        "you close the game. Don't want it? Set Preferred Voice Chat to None in the game's settings.\r\n\r\n" +
        "Highguard is installed but not found? Press Game folder.\r\n" +
        "Remove setup puts this PC back to normal.");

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
