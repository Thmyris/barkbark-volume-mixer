// Test probe: owns an audio session, so the mixer has an app to show. Silent, except "tone".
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
//   Any of these may carry "--" arguments: "--load=<dll>" loads that DLL; "--window" gives the
//   hold probe a window that can't be seen or activated, "--hidden-window" the same window never
//   shown (an app closed to the tray); the others only show in the command line. They let a probe look like Discord's voice and sounds processes.
//   MixerProbe.exe tone <dir> <tag> <device-id> <amplitude> <seconds>
//       Makes sound: a 440 Hz sine with the given peak (0-1) on that one device, for the meter
//       tests. run_tests.ps1 only ever names a device whose name the user gave (-SoundDevice).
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
using BarkBarkMixer;

[assembly: AssemblyTitle("Mixer Test Probe")]

static class Probe
{
    [DllImport("ole32.dll")]
    static extern void CoTaskMemFree(IntPtr p);

    static IAudioClient client;   // kept alive: the session lasts as long as the stream

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr LoadLibraryW(string path);

    [MTAThread]
    static int Main(string[] args)
    {
        if (args.Length == 1 && args[0] == "noop") return 0;
        // Arguments starting with "--" are not positional. "--load=<dll>" loads that DLL (the voice
        // role test); the others are only there to be seen in the command line (the sounds role).
        if (args.Length > 0 && args[0] != "detach")
        {
            System.Collections.Generic.List<string> rest = new System.Collections.Generic.List<string>();
            foreach (string a in args)
            {
                if (a.StartsWith("--load=", StringComparison.Ordinal)) LoadLibraryW(a.Substring(7));
                else if (a == "--window" || a == "--hidden-window")
                {
                    withWindow = true;
                    windowHidden = a == "--hidden-window";
                }
                else if (!a.StartsWith("--", StringComparison.Ordinal)) rest.Add(a);
            }
            args = rest.ToArray();
        }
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
        if (args.Length >= 6 && args[0] == "tone")
            return Tone(args[1], args[2], args[3], float.Parse(args[4], CultureInfo.InvariantCulture), int.Parse(args[5], CultureInfo.InvariantCulture));
        return 2;
    }

    static readonly Guid FloatSubtype = new Guid("00000003-0000-0010-8000-00aa00389b71");   // KSDATAFORMAT_SUBTYPE_IEEE_FLOAT

    // Plays a 440 Hz sine of the given peak amplitude on one device (never the default one unless
    // asked for by id), named "BVM Tone Probe". Writes <tag>.ready once it plays; stops at <tag>.stop.
    static int Tone(string dir, string tag, string deviceId, float amplitude, int seconds)
    {
        string ready = Path.Combine(dir, tag + ".ready"), stop = Path.Combine(dir, tag + ".stop");
        int self = Process.GetCurrentProcess().Id;
        IMMDeviceEnumerator en = CoreAudio.CreateEnumerator();
        IMMDevice dev;
        if (en.GetDevice(deviceId, out dev) != 0 || dev == null) return 3;
        client = CoreAudio.Activate<IAudioClient>(dev);
        if (client == null) return 4;
        IntPtr format;
        if (client.GetMixFormat(out format) != 0) return 5;
        int formatTag = Marshal.ReadInt16(format, 0) & 0xFFFF, channels = Marshal.ReadInt16(format, 2);
        int rate = Marshal.ReadInt32(format, 4), bits = Marshal.ReadInt16(format, 14);
        bool isFloat = formatTag == 3 || (formatTag == 0xFFFE && ReadGuid(format, 24) == FloatSubtype);
        if (!(isFloat && bits == 32) && !(!isFloat && bits == 16)) { CoTaskMemFree(format); return 8; }
        Guid session = Guid.Empty;
        int hr = client.Initialize(0, 0, 2000000, 0, format, ref session);   // shared mode, 200 ms buffer
        CoTaskMemFree(format);
        if (hr != 0) return 6;
        uint frames;
        client.GetBufferSize(out frames);
        Guid iid = typeof(IAudioRenderClient).GUID;
        object o;
        if (client.GetService(ref iid, out o) != 0) return 9;
        IAudioRenderClient render = (IAudioRenderClient)o;

        IAudioSessionControl2 own = null;
        Stopwatch find = Stopwatch.StartNew();
        while (own == null && find.ElapsedMilliseconds < 5000)
        {
            own = FindOwn(dev, self, Guid.Empty);
            if (own == null) Thread.Sleep(5);
        }
        if (own == null) return 7;
        Guid ctx = Guid.Empty;
        own.SetDisplayName("BVM Tone Probe", ref ctx);

        long written = 0;
        double step = 2 * Math.PI * 440.0 / rate;
        Stopwatch life = Stopwatch.StartNew();
        bool started = false;
        while (!File.Exists(stop) && life.Elapsed.TotalSeconds < seconds)
        {
            uint padding;
            client.GetCurrentPadding(out padding);
            uint n = frames - padding;
            IntPtr data;
            if (n > 0 && render.GetBuffer(n, out data) == 0)
            {
                if (isFloat)
                {
                    float[] buf = new float[n * channels];
                    for (int f = 0; f < n; f++)
                    {
                        float v = (float)(amplitude * Math.Sin(step * (written + f)));
                        for (int c = 0; c < channels; c++) buf[f * channels + c] = v;
                    }
                    Marshal.Copy(buf, 0, data, buf.Length);
                }
                else
                {
                    short[] buf = new short[n * channels];
                    for (int f = 0; f < n; f++)
                    {
                        short v = (short)(32767 * amplitude * Math.Sin(step * (written + f)));
                        for (int c = 0; c < channels; c++) buf[f * channels + c] = v;
                    }
                    Marshal.Copy(buf, 0, data, buf.Length);
                }
                written += n;
                render.ReleaseBuffer(n, 0);
            }
            if (!started)
            {
                client.Start();
                started = true;
                File.WriteAllText(ready + ".tmp", self.ToString(CultureInfo.InvariantCulture));
                File.Move(ready + ".tmp", ready);
            }
            Thread.Sleep(20);
        }
        client.Stop();
        ISimpleAudioVolume vol = (ISimpleAudioVolume)own;
        vol.SetMasterVolume(1f, ref ctx);
        vol.SetMute(false, ref ctx);
        return 0;
    }

    static Guid ReadGuid(IntPtr p, int offset)
    {
        byte[] b = new byte[16];
        Marshal.Copy(new IntPtr(p.ToInt64() + offset), b, 0, 16);
        return new Guid(b);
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

        if (withWindow) OpenWindow(name ?? tag);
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

    // "--window": a top-level window with a title, for the test that a double-click brings an app's
    // window forward. It can never be seen, clicked or activated: fully transparent, click-through,
    // no-activate, a tool window (no taskbar button), and placed beyond the right edge of the screens.
    // "--hidden-window": the same window never shown, as an app closed to the tray keeps it.
    static bool withWindow, windowHidden;

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr CreateWindowExW(int exStyle, string cls, string title, int style, int x, int y, int w, int h,
                                         IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr h, int key, byte alpha, int flags);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern int GetMessageW(out Msg m, IntPtr h, int min, int max);
    [DllImport("user32.dll")] static extern bool TranslateMessage(ref Msg m);
    [DllImport("user32.dll")] static extern IntPtr DispatchMessageW(ref Msg m);

    [StructLayout(LayoutKind.Sequential)]
    struct Msg { public IntPtr Hwnd; public int Message; public IntPtr WParam, LParam; public int Time, X, Y; }

    static void OpenWindow(string title)
    {
        const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
        const int WS_OVERLAPPEDWINDOW = 0x00CF0000, LWA_ALPHA = 2, SW_SHOWNOACTIVATE = 4;
        ManualResetEvent made = new ManualResetEvent(false);
        Thread t = new Thread(delegate()
        {
            int right = GetSystemMetrics(76) + GetSystemMetrics(78);   // the virtual screen's left + width
            IntPtr h = CreateWindowExW(WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_NOACTIVATE, "STATIC", title,
                                       WS_OVERLAPPEDWINDOW, right + 200, 0, 400, 300, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
            SetLayeredWindowAttributes(h, 0, 0, LWA_ALPHA);
            if (!windowHidden) ShowWindow(h, SW_SHOWNOACTIVATE);
            made.Set();
            Msg m;
            while (GetMessageW(out m, IntPtr.Zero, 0, 0) > 0)
            {
                TranslateMessage(ref m);
                DispatchMessageW(ref m);
            }
        });
        t.IsBackground = true;
        t.SetApartmentState(ApartmentState.STA);
        t.Start();
        made.WaitOne(5000);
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
