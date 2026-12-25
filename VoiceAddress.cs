// Voice chat's way to the host, unless the player has it off in the game's settings. The game's voice chat asks
// unity.vivox.com for its settings, and other games use that name too, so it may lead to the host only while Highguard
// runs. An administrator run of this app (Windows asks once each time you play) waits for the game, points the name at
// the host and trusts the host's certificate for it, and takes both back when the game has ended, also when the app was
// closed in the meantime.
//
// Should the PC crash in between, neither is left when Windows starts again: the hosts file without our line is set to be
// moved back at the next start, and the certificate's registry key lives only until Windows shuts down.
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace HighguardLauncher;

public static class VoiceAddress
{
    public const string Name = "unity.vivox.com";
    const string Mark = Program.Marker + "-voice";
    const string GameProgram = "HighguardClient-Win64-Shipping";

    // ------------------------------------------------------------------ the app's side

    static Process? _run;

    /// <summary>Starts the administrator run, unless this app has one already. With a host's address and certificate it
    /// also gets this PC ready to join that host first (one question for both). False: the user said no, or it failed.</summary>
    public static bool Keep(string address = "", string certificate = "")
    {
        if (address.Length == 0 && _run is { HasExited: false }) return true;
        var name = $"HighguardConnect-{Guid.NewGuid():N}";
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, name);
        // A match server on a host's PC has the same program name as the game: the run is told which one it is.
        var run = Program.StartAsAdmin("keep", name, Environment.ProcessId.ToString(), HostSetup.Find()?.Game ?? "", address, certificate);
        if (run == null) return false;
        using var ended = new ManualResetEvent(false) { SafeWaitHandle = new SafeWaitHandle(run.Handle, false) };
        if (WaitHandle.WaitAny(new WaitHandle[] { ready, ended }, 60000) != 0) return false;
        _run = run;
        return true;
    }

    // ------------------------------------------------------------------ the administrator run

    static readonly object Gate = new();
    static bool _in, _over;

    /// <summary>Until the app is closed and the game has ended.</summary>
    public static void Run(string ready, int app, string serverCopy, string address, string certificate)
    {
        using var only = new Mutex(false, @"Local\HighguardConnect.Voice");
        using var end = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\HighguardConnect.Voice.End");
        // An earlier run, for another host, is asked to end; it takes its own changes back first.
        if (!Mine(only, 0)) { end.Set(); Mine(only, 15000); }
        end.Reset();
        if (address.Length > 0) Program.Prepare(address, certificate);
        TakeBack();   // in case an earlier run was killed
        using var window = Process.GetProcessById(app);
        using (var said = EventWaitHandle.OpenExisting(ready)) said.Set();
        SystemEvents.SessionEnding += (_, _) => { lock (Gate) { _over = true; TakeBack(); } };
        DateTime played = DateTime.UtcNow, asked = default;
        try
        {
            do
            {
                var playing = Playing(serverCopy);
                if (playing) played = DateTime.UtcNow;
                if (!playing && _in) TakeBack();
                // Repeated, so that a lobby that was restarted learns that this PC is set up.
                if (playing && DateTime.UtcNow - asked > TimeSpan.FromSeconds(20) && Hosts.Ours() is { } host)
                {
                    asked = DateTime.UtcNow;
                    Put(host);
                }
                // The app may be closed right after Play: the game has three minutes to start.
                if (!playing && window.HasExited && DateTime.UtcNow - played > TimeSpan.FromMinutes(3)) break;
            } while (!end.WaitOne(2000));
        }
        finally { TakeBack(); }
    }

    static bool Mine(Mutex only, int wait)
    {
        try { return only.WaitOne(wait); }
        catch (AbandonedMutexException) { return true; }
    }

    static void Put(string host)
    {
        if (Lobby.CertificatePem(host, "/voice-cert").Result is not { } pem || _in) return;   // no answer, or in already
        using var certificate = Certificate.Parse(pem);
        if (!Certificate.IsFor(certificate, Name)) return;
        lock (Gate)
        {
            if (_over) return;
            _in = true;
            Hosts.PutBackAtNextStart(Mark);
            Hosts.Set(host, Mark, Name);
            Certificate.TrustUntilRestart(certificate);
        }
    }

    public static void TakeBack()
    {
        lock (Gate)
        {
            Hosts.Clear(Mark);
            Hosts.PutBackAtNextStart(null);
            Certificate.ForgetForPc(Certificate.ForVoice);
            _in = false;
        }
    }

    static bool Playing(string serverCopy)
    {
        foreach (var process in Process.GetProcessesByName(GameProgram))
            using (process)
                if (serverCopy.Length == 0 || !serverCopy.Equals(FileOf(process.Id), StringComparison.OrdinalIgnoreCase)) return true;
        return false;
    }

    static string? FileOf(int process)
    {
        using var handle = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, process);
        var path = new StringBuilder(1024);
        var length = path.Capacity;
        return !handle.IsInvalid && QueryFullProcessImageName(handle, 0, path, ref length) ? path.ToString() : null;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int process);
    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(SafeProcessHandle process, uint flags, StringBuilder path, ref int length);
}
