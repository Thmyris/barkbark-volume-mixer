// Test probe: owns an audio session without making any sound, so the mixer has an app to show.
//
//   MixerProbe.exe hold <dir> <tag> [name|-] [grouping-guid|-] [seconds] [shared-session-guid|-] [child-tag]
//       Opens a stream on the default output device and never starts it: no audio is ever written,
//       but Windows creates a session for it. Optionally sets the session's name and grouping.
//       With a shared-session GUID, every probe given that GUID joins one cross-process session.
//       Writes <dir>\<tag>.ready (its PID) once the session exists, then waits until <dir>\<tag>.stop
//       exists (or `seconds` pass, default 120). On the way out it sets its session back to 100%
//       and unmuted, because Windows remembers the last level per exe.
//       With a child tag it then starts a child probe ("hold <dir> <child-tag> <name>"), as an app
//       starts a helper process: same name, a grouping of its own.
//   MixerProbe.exe detach <exe> <args...>
//       Starts <exe> without a window and exits at once, so the started process has no living
//       parent. Tools that claim every session started under Claude (claude-chime) then leave it alone.
//   MixerProbe.exe noop
//       Exits at once (a baseline for process start-up time).
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using BetterMixer;

[assembly: AssemblyTitle("Mixer Test Probe")]

static class Probe
{
    [DllImport("ole32.dll")]
    static extern void CoTaskMemFree(IntPtr p);

    static IAudioClient client;   // kept alive: the session lasts as long as the stream

    [MTAThread]
    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "noop") return 0;
        if (args.Length >= 2 && args[0] == "detach")
        {
            string rest = "";
            for (int i = 2; i < args.Length; i++) rest += (rest.Length > 0 ? " " : "") + "\"" + args[i] + "\"";
            ProcessStartInfo psi = new ProcessStartInfo(args[1], rest);
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            Process.Start(psi).Dispose();
            return 0;
        }
        if (args.Length >= 3 && args[0] == "hold")
        {
            string name = args.Length > 3 && args[3] != "-" ? args[3] : null;
            Guid grouping = args.Length > 4 && args[4] != "-" ? new Guid(args[4]) : Guid.Empty;
            int seconds = args.Length > 5 ? int.Parse(args[5], CultureInfo.InvariantCulture) : 120;
            Guid shared = args.Length > 6 && args[6] != "-" ? new Guid(args[6]) : Guid.Empty;
            string child = args.Length > 7 ? args[7] : null;
            return Hold(args[1], args[2], name, grouping, seconds, shared, child);
        }
        return 2;
    }

    static int Hold(string dir, string tag, string name, Guid grouping, int seconds, Guid shared, string childTag)
    {
        string ready = Path.Combine(dir, tag + ".ready"), stop = Path.Combine(dir, tag + ".stop");
        int self = Process.GetCurrentProcess().Id;
        IMMDeviceEnumerator en = CoreAudio.CreateEnumerator();
        IMMDevice dev;
        if (en.GetDefaultAudioEndpoint(CoreAudio.eRender, CoreAudio.eConsole, out dev) != 0) return 3;
        client = CoreAudio.Activate<IAudioClient>(dev);
        if (client == null) return 4;
        IntPtr format;
        if (client.GetMixFormat(out format) != 0) return 5;
        Guid session = shared;
        uint flags = shared != Guid.Empty ? CoreAudio.AUDCLNT_STREAMFLAGS_CROSSPROCESS : 0;
        int hr = client.Initialize(0, flags, 2000000, 0, format, ref session);   // shared mode, 200 ms buffer
        CoTaskMemFree(format);
        if (hr != 0) return 6;

        IAudioSessionControl2 own = null;
        Stopwatch sw = Stopwatch.StartNew();
        while (own == null && sw.ElapsedMilliseconds < 5000)
        {
            own = FindOwn(dev, self, shared);
            if (own == null) Thread.Sleep(5);
        }
        if (own == null) return 7;
        Guid ctx = Guid.Empty;
        if (name != null) own.SetDisplayName(name, ref ctx);
        if (grouping != Guid.Empty) own.SetGroupingParam(ref grouping, ref ctx);

        File.WriteAllText(ready + ".tmp", self.ToString(CultureInfo.InvariantCulture));
        File.Move(ready + ".tmp", ready);
        if (childTag != null)
        {
            ProcessStartInfo psi = new ProcessStartInfo(Process.GetCurrentProcess().MainModule.FileName,
                string.Format("hold \"{0}\" {1} \"{2}\" - {3}", dir, childTag, name ?? "-", seconds));
            psi.UseShellExecute = false;
            psi.CreateNoWindow = true;
            Process.Start(psi).Dispose();
        }

        Stopwatch life = Stopwatch.StartNew();
        while (!File.Exists(stop) && life.Elapsed.TotalSeconds < seconds) Thread.Sleep(10);

        ISimpleAudioVolume v = (ISimpleAudioVolume)own;
        v.SetMasterVolume(1f, ref ctx);
        v.SetMute(false, ref ctx);
        return 0;
    }

    // This process's session. A shared session reports the PID of the process that made it, so it
    // is found by its session GUID, which is part of its instance identifier.
    static IAudioSessionControl2 FindOwn(IMMDevice dev, int self, Guid shared)
    {
        string sharedTag = shared != Guid.Empty ? shared.ToString("B") : null;
        IAudioSessionManager2 mgr = CoreAudio.Activate<IAudioSessionManager2>(dev);
        if (mgr == null) return null;
        IAudioSessionEnumerator se;
        if (mgr.GetSessionEnumerator(out se) != 0) return null;
        int n;
        se.GetCount(out n);
        for (int i = 0; i < n; i++)
        {
            object o;
            if (se.GetSession(i, out o) != 0) continue;
            IAudioSessionControl2 c = (IAudioSessionControl2)o;
            int pid, state;
            string id;
            c.GetProcessId(out pid);
            c.GetState(out state);
            c.GetSessionInstanceIdentifier(out id);
            bool mine = sharedTag != null ? id != null && id.IndexOf(sharedTag, StringComparison.OrdinalIgnoreCase) >= 0 : pid == self;
            if (mine && state != CoreAudio.AudioSessionStateExpired) return c;
            CoreAudio.Release(o);
        }
        return null;
    }
}
