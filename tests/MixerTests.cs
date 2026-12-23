// End-to-end tests of the mixer window against the real Windows audio stack.
//
//   MixerTests.exe <out dir>
//
// The window runs in this process, invisible and unable to take the foreground (QuietWindows,
// MixerForm.TestMode). Apps are played by MixerProbe.exe, which owns a session but never makes a
// sound. Real apps' levels are only read, never changed. The device level is changed by one step
// and put back at once. Results go to <out dir>\results.txt; the exit code is the failure count.
using System;
using BarkBark;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using BarkBarkMixer;
using Microsoft.Win32;

static class MixerTests
{
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern IntPtr GetDesktopWindow();

    const int WM_MOUSEMOVE = 0x200, WM_LBUTTONDOWN = 0x201, WM_LBUTTONUP = 0x202, WM_MOUSEWHEEL = 0x20A, WM_KEYDOWN = 0x100;
    const int WM_SYSCOMMAND = 0x112, SC_CLOSE = 0xF060, WM_CLOSE = 0x0010;
    const int MK_LBUTTON = 1, VK_UP = 0x26, VK_NEXT = 0x22, VK_M = 0x4D, VK_ESCAPE = 0x1B;

    // Budgets. Reaction: from a change to the result being visible (UI -> audio, audio -> UI).
    const int ReactionBudgetMs = 100;
    const int AppearBudgetMs = 600;      // a new app's channel (the app list is polled ~4 times a second)
    const int StartupBudgetMs = 1000;

    static MixerForm form;
    static string outDir, binDir;
    static readonly StringBuilder report = new StringBuilder();
    static int failures;
    static readonly Stopwatch clock = Stopwatch.StartNew();
    static double ctorMs = -1, shownMs = -1, firstPaintMs = -1;
    static readonly List<string> probeTags = new List<string>();
    static readonly Dictionary<string, int> probePids = new Dictionary<string, int>();
    static volatile bool exitClicked, exitDeclinedKept, closedByExit;
    // "Start with Windows" writes here in tests, never to the real Run key.
    const string ScratchKey = @"Software\BarkBarkVolumeMixerTest";
    static string realStartupBefore;
    static readonly List<string> defaultRequests = new List<string>();   // devices a tile click asked to make the default
    // Part of the name of the one output device the meter test may play sound on; null = no sound.
    static string soundDevice;

    [STAThread]
    static int Main(string[] args)
    {
        outDir = Path.GetFullPath(args.Length > 0 ? args[0] : "out");
        soundDevice = args.Length > 1 && args[1].Length > 0 ? args[1] : null;
        binDir = AppDomain.CurrentDomain.BaseDirectory;
        Directory.CreateDirectory(outDir);

        SetProcessDPIAware();   // as the real program does, so the layout is tested at the screen's real DPI
        QuietWindows.Install();
        MixerForm.TestMode = true;
        MixerForm.DataDir = Path.Combine(outDir, "data");
        realStartupBefore = RealStartup();
        // A tile click would make its device the Windows default; the tests record it instead.
        MixerForm.SetDefaultDevice = delegate(string id) { lock (defaultRequests) defaultRequests.Add(id); return true; };
        Startup.RunKey = ScratchKey + @"\Run";
        Startup.ApprovedKey = ScratchKey + @"\Approved";
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        double t0 = clock.Elapsed.TotalMilliseconds;
        form = new MixerForm();
        ctorMs = clock.Elapsed.TotalMilliseconds - t0;
        form.Opacity = 0;
        form.ShowInTaskbar = false;
        form.DeviceStrip.Paint += delegate { if (firstPaintMs < 0) firstPaintMs = clock.Elapsed.TotalMilliseconds - t0; };
        form.Shown += delegate
        {
            shownMs = clock.Elapsed.TotalMilliseconds - t0;
            Thread worker = new Thread(RunAll);
            worker.IsBackground = true;
            worker.Start();
        };
        Application.Run(form);
        Check("tray", "Exit in the tray menu asks to confirm (No keeps it running, Yes ends it)", exitDeclinedKept && closedByExit,
            exitClicked ? "declinedKept=" + exitDeclinedKept + ", closed=" + closedByExit : "never clicked");
        Line(string.Format("SUMMARY failures={0}", failures));
        File.WriteAllText(Path.Combine(outDir, "results.txt"), report.ToString());
        return failures;
    }

    static void RunAll()
    {
        Dictionary<string, string> realBefore = null;
        try
        {
            realBefore = Independent.AllSessions();
            Step("startup", TestStartup);
            Step("device", TestDevice);
            Step("system sounds", TestSystemSounds);
            Step("helpers", TestHelpers);
            Step("apps appear", TestAppsAppear);
            Step("helper process", TestHelperProcess);
            Step("names", TestRoleNames);
            Step("set level from the mixer", TestSetFromUi);
            Step("mouse", TestMouse);
            Step("keyboard", TestKeyboard);
            Step("changes made elsewhere", TestExternalChanges);
            Step("app exits", TestRemoval);
            Step("shared session", TestSharedSession);
            Step("device level", TestDeviceLevel);
            Step("device switch", TestDeviceSwitch);
            Step("device gain", TestDeviceGain);
            Step("second copy", TestShowMessage);
            Step("window size", TestWindowFits);
            Step("scrolling", TestScrolling);
            Step("rows look", TestRowsLook);
            Step("scroll bar", TestBarMovesNothing);
            Step("latency", TestLatency);
            Step("meter", TestMeter);
            Step("sound", TestSound);
            Step("menus", TestMenus);
            Step("hide device", TestHideDevice);
            Step("hide app", TestHideApp);
            Step("reorder", TestReorder);
            Step("grouping", TestGroupingSettles);
            Step("rows stay", TestRowsStay);
            Step("levels", TestAppLevels);
            Step("open app", TestOpenApp);
            Step("rename", TestRename);
            Step("original names", TestOriginalNames);
            Step("device tiles", TestDeviceTiles);
            Step("updates", TestUpdates);
            Step("snapshot", TestSnapshot);
            Step("tray", TestTray);
            Step("start with windows", TestStartWithWindows);
            Step("leak", TestLeak);
        }
        catch (Exception ex) { Fail("harness", ex.ToString()); }
        finally
        {
            try { StopProbes(); } catch (Exception ex) { Fail("stopping probes", ex.ToString()); }
            if (realBefore != null)
                Step("real apps", delegate
                {
                    Dictionary<string, string> realAfter = Independent.AllSessions();
                    List<string> changed = new List<string>();
                    foreach (KeyValuePair<string, string> kv in realBefore)
                    {
                        string now;
                        if (realAfter.TryGetValue(kv.Key, out now) && now != kv.Value) changed.Add(kv.Value + " -> " + now);
                    }
                    Check("real apps", "levels and mutes of the apps that were running are untouched (" + realBefore.Count + " sessions)",
                        changed.Count == 0, string.Join("; ", changed.ToArray()));
                    Info("real sessions at the start: " + string.Join("; ", new List<string>(realBefore.Values).ToArray()));
                });
            string realStartupAfter = RealStartup();
            Check("start with windows", "your real startup entry is untouched", realStartupAfter == realStartupBefore,
                realStartupBefore + " -> " + realStartupAfter);
            Check("focus", "no window of the test took the foreground (" + QuietWindows.ForegroundHits + " hits, " +
                QuietWindows.RefusedActivations + " activations refused)",
                QuietWindows.ForegroundHits == 0 && !QuietWindows.ForegroundIsSelf(),
                string.Join("; ", QuietWindows.ForegroundLog.ToArray()));
            // Ends the run the way a user ends the program; Main checks it asked to confirm and worked.
            Func<string, bool> confirmExitBefore = MixerForm.ConfirmExit;
            try
            {
                bool allowExit = false;
                int prompts = 0;
                MixerForm.ConfirmExit = delegate(string text) { prompts++; return allowExit; };
                form.Invoke((MethodInvoker)delegate { exitClicked = true; MenuItem("Exit").PerformClick(); });
                exitDeclinedKept = prompts == 1 && !form.IsDisposed;
                allowExit = true;
                form.Invoke((MethodInvoker)delegate { MenuItem("Exit").PerformClick(); });
            }
            catch { }
            finally { MixerForm.ConfirmExit = confirmExitBefore; }
            long ms;
            closedByExit = WaitUntil(delegate { return form.IsDisposed; }, 3000, out ms);
            if (!closedByExit) try { form.Invoke((MethodInvoker)delegate { form.Close(); }); } catch { }
        }
    }

    // ---- tests ----

    static void TestStartup()
    {
        Info("window constructed in " + F(ctorMs) + " ms, shown at " + F(shownMs) + " ms, first paint " +
             (firstPaintMs < 0 ? "not yet" : F(firstPaintMs) + " ms"));
        Check("startup", "window built and shown within " + StartupBudgetMs + " ms", shownMs >= 0 && shownMs < StartupBudgetMs, F(shownMs) + " ms");
    }

    static void TestDevice()
    {
        string def = Independent.DefaultId();
        string shown = Ui(delegate { return form.Mixer.Device != null ? form.Mixer.Device.Id : ""; });
        Check("device", "shows the default output device", shown == def && def.Length > 0, shown + " vs " + def);
        float master; bool mute;
        Independent.Master(out master, out mute);
        int pct = Ui(delegate { return form.DeviceStrip.Percent; });
        bool m = Ui(delegate { return form.DeviceStrip.Muted; });
        Check("device", "device channel shows the device level and mute", pct == (int)Math.Round(master * 100) && m == mute,
            pct + "/" + m + " vs " + master + "/" + mute);
        string title = Ui(delegate { return form.Text; });
        string name = Ui(delegate { return form.Mixer.Device.Name; });
        Check("device", "window title names the device", title == App.Name + " - " + name, title);
        int items = Ui(delegate { return form.DeviceTiles.Count; });
        int devices = Independent.DeviceCount();
        Check("device", "there is a device tile for every active output device", items == devices, items + " vs " + devices);
        string marks = Ui(delegate
        {
            List<string> selected = new List<string>(), defaults = new List<string>();
            foreach (DeviceTile t in form.DeviceTiles)
            {
                if (t.Selected) selected.Add(t.DeviceId);
                if (t.IsDefault) defaults.Add(t.DeviceId);
            }
            return (selected.Count == 1 && selected[0] == form.Mixer.Device.Id) + " " + (defaults.Count == 1 && defaults[0] == form.Mixer.DefaultId);
        });
        Check("device", "the shown device's tile is marked, and the default device's tile says Default", marks == "True True", marks);
    }

    static void TestSystemSounds()
    {
        string first = Ui(delegate { return form.Mixer.Groups.Count > 0 && form.Mixer.Groups[0].IsSystem ? form.Mixer.Groups[0].Key : ""; });
        Check("system sounds", "System Sounds is the first app channel", first == Mixer.SystemKey, first);
        string title = Ui(delegate { ChannelStrip s = form.StripFor(Mixer.SystemKey); return s != null ? s.Title : ""; });
        string expected = Names.Resolve(@"@%SystemRoot%\System32\AudioSrv.Dll,-202");
        Check("system sounds", "named as Windows names it", title == expected && title.Length > 0, "'" + title + "' vs '" + expected + "'");
    }

    static void TestHelpers()
    {
        using (ProcInfo me = new ProcInfo(Process.GetCurrentProcess().Id))
            Check("helpers", "own process is alive and has its exe path", me.Alive &&
                string.Equals(me.ExePath, Process.GetCurrentProcess().MainModule.FileName, StringComparison.OrdinalIgnoreCase), me.ExePath);
        int unused = 4;
        for (int pid = 0x3FFFFFF0; pid > 0x3FFF0000; pid -= 4)
        {
            try { Process.GetProcessById(pid).Dispose(); }
            catch (ArgumentException) { unused = pid; break; }
        }
        using (ProcInfo none = new ProcInfo(unused))
            Check("helpers", "a PID with no process counts as exited", !none.Alive, "pid " + unused);

        using (IconCache ic = new IconCache())
        {
            string generic = Hash(ic.Get("exe:", 32));
            Check("helpers", "System Sounds icon loads from its resource id",
                Hash(ic.Get(@"@%SystemRoot%\System32\AudioSrv.Dll,-203", 32)) != generic, "");
            Check("helpers", "device icon loads from its resource id",
                Hash(ic.Get(@"%windir%\system32\mmres.dll,-3010", 32)) != generic, "");
            Check("helpers", "exe icon loads", Hash(ic.Get("exe:" + Path.Combine(Environment.SystemDirectory, "notepad.exe"), 32)) != generic, "");
            string ico = Path.Combine(outDir, "frames.ico");
            WriteTestIco(ico);
            Color mid;
            using (Bitmap fromIco = (Bitmap)ic.Get(ico, 32).Clone()) mid = fromIco.GetPixel(16, 16);
            Check("helpers", "an .ico file an app names is drawn from its largest frame (a PNG frame), not a wrong small one",
                mid.G > 200 && mid.R < 60, "middle pixel " + mid);
            string store = Ui(delegate
            {
                foreach (AppGroup g in form.Mixer.Groups)
                    foreach (Session s in g.Sessions)
                        if (s.Proc != null && s.Proc.ExePath.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0)
                            return s.Proc.ExePath;
                return "";
            });
            if (store.Length > 0)
            {
                Check("helpers", "a Store app gets its exe icon or its package logo (" + Path.GetFileName(store) + ")",
                    Hash(ic.Get("exe:" + store, 32)) != generic, store);
                string root = Package.Root(store);
                string want = root != null ? Package.DisplayName(root) : null;
                string got = Ui(delegate
                {
                    foreach (AppGroup g in form.Mixer.Groups)
                        foreach (Session s in g.Sessions)
                            if (s.Proc != null && s.Proc.ExePath == store) return s.Proc.Description;
                    return "";
                });
                Check("helpers", "a Store app is named after its package", want != null && got == want, "'" + got + "' vs '" + want + "'");
            }
            else Info("no Store app has a session now; package logo and name checks skipped");

            // nvcontainer.exe keeps its description in a language block .NET does not read.
            string nv = Ui(delegate
            {
                foreach (AppGroup g in form.Mixer.Groups)
                    foreach (Session s in g.Sessions)
                        if (s.Proc != null && s.Proc.ExePath.EndsWith(@"\nvcontainer.exe", StringComparison.OrdinalIgnoreCase)) return s.Proc.Description;
                return null;
            });
            if (nv == null) Info("no NVIDIA Container session now; the version-info name check is skipped");
            else Check("helpers", "an exe's description is found in any language block (nvcontainer.exe is 'NVIDIA Container', as Windows names it)", nv == "NVIDIA Container", nv);

            // Every app that has a session now gets a channel. The one exception: Windows playing an
            // input device ("Listen to this device", a hands-free call) shows only while it plays.
            Dictionary<string, string> live = Independent.AllSessions();
            int shownSessions = Ui(delegate { form.PollNow(); int n = 0; foreach (AppGroup g in form.Mixer.Groups) n += g.Sessions.Count; return n; });
            int liveHere = Independent.LiveSessionCount();
            Check("helpers", "every live session on the device is shown, except idle input playback", shownSessions == liveHere,
                shownSessions + " shown, " + liveHere + " live (" + live.Count + " on all devices)");

            Dictionary<string, string> inputs = Independent.InputSessions();
            if (inputs.Count == 0) Info("no session plays an input device now; the input playback check is skipped");
            else
            {
                List<string> wrong = new List<string>();
                Ui(delegate
                {
                    HashSet<string> shown = new HashSet<string>();
                    foreach (AppGroup g in form.Mixer.Groups) foreach (Session s in g.Sessions) shown.Add(s.InstanceId);
                    foreach (KeyValuePair<string, string> kv in inputs)
                        if (shown.Contains(kv.Key) != (kv.Value == "active")) wrong.Add(kv.Value + " " + kv.Key);
                    return 0;
                });
                Check("helpers", "Windows playing a microphone shows only while it plays (" + string.Join(", ", new List<string>(inputs.Values).ToArray()) + ")",
                    wrong.Count == 0, string.Join("; ", wrong.ToArray()));
            }
        }
    }

    // An app's helper process with the same name joins the app's channel (WhatsApp.Root.exe and the
    // WebView2 helper it starts). Two unrelated apps with one name stay apart (TestAppsAppear).
    static void TestHelperProcess()
    {
        int parent = StartProbe("H", "BVM Family Probe", Guid.Empty, Guid.Empty, "HC");
        probeTags.Add("HC");
        int child = WaitReady("HC");
        long ms;
        bool one = WaitUntil(delegate
        {
            ChannelStrip a = StripOf(parent), b = StripOf(child);
            return a != null && b != null && ReferenceEquals(a, b);
        }, 2000, out ms);
        string names = Ui(delegate
        {
            List<string> n = new List<string>();
            foreach (AppGroup g in form.Mixer.Groups) if (g.Name.StartsWith("BVM Family")) n.Add(g.Name + " (" + g.Sessions.Count + " sessions)");
            return string.Join(", ", n.ToArray());
        });
        Check("helper process", "a helper process with the app's name shares the app's channel", one, names + ", " + ms + " ms");
        string probe = Path.Combine(binDir, "MixerProbe.exe");
        string tip = Ui(delegate { AppGroup g = GroupOf(child); return g != null ? g.Detail : ""; });
        Check("helper process", "the tooltip shows what a process runs and what started it",
            tip.Contains("    Runs: hold ") && tip.Contains(" HC \"BVM Family Probe\"") &&
            tip.Contains("    Started by: " + probe + "  (PID " + parent + ")"), tip);
        StopProbe("HC");
        StopProbe("H");
    }

    // Same-named channels of unrelated processes are named by what they play: one probe looks like
    // a Chromium audio service, one has a module with "voice" in its name, one is plain.
    static void TestRoleNames()
    {
        string dll = Path.Combine(outDir, "probes", "bvm_voice_test.dll");
        Directory.CreateDirectory(Path.GetDirectoryName(dll));
        File.Copy(Path.Combine(Environment.SystemDirectory, "version.dll"), dll, true);
        Ui(delegate { Settings.Remove("voice.BVM Role Probe"); return 0; });
        int sounds = StartProbe("RS", "BVM Role Probe", Guid.Empty, Guid.Empty, null, "--utility-sub-type=audio.mojom.AudioService");
        int voice = StartProbe("RV", "BVM Role Probe", Guid.Empty, Guid.Empty, null, "\"--load=" + dll + "\"");
        int plain = StartProbe("RP", "BVM Role Probe", Guid.Empty, Guid.Empty);
        int other = StartProbe("RO", "BVM Sounds Only", Guid.Empty, Guid.Empty, null, "--utility-sub-type=audio.mojom.AudioService");
        long ms;
        WaitUntil(delegate { return StripOf(sounds) != null && StripOf(voice) != null && StripOf(plain) != null && StripOf(other) != null; }, 3000, out ms);
        string names = Ui(delegate
        {
            List<string> n = new List<string>();
            foreach (int pid in new int[] { sounds, voice, plain }) { ChannelStrip s = StripOf(pid); n.Add(s != null ? s.Title : "(none)"); }
            return string.Join(" | ", n.ToArray());
        });
        Check("names", "same-named channels are named by what they play (Discord's notifications & media, and voice); others keep the name",
            names == "BVM Role Probe (notifications & media) | BVM Role Probe (voice) | BVM Role Probe", names);
        string remembered = Ui(delegate { return Settings.Get("voice.BVM Role Probe") ?? "(none)"; });
        Check("names", "an app seen with a voice process is remembered", remembered == "1", "voice.BVM Role Probe=" + remembered);

        // Out of a call only the app's sounds are left: the channel keeps its "(notifications & media)" name.
        StopProbe("RV");
        StopProbe("RP");
        WaitUntil(delegate { return StripOf(voice) == null && StripOf(plain) == null; }, 3000, out ms);
        string lone = Ui(delegate { ChannelStrip s = StripOf(sounds); return s != null ? s.Title : "(none)"; });
        Check("names", "alone, the sounds of an app with voice are still named \"(notifications & media)\"",
            lone == "BVM Role Probe (notifications & media)", lone);
        string order = Ui(delegate { AppGroup g = GroupOf(sounds); return g != null ? Mixer.OrderKey(g) : "(none)"; });
        Check("names", "and keep that channel's place in the order", order == "BVM Role Probe (notifications & media)", order);
        string plainSounds = Ui(delegate { ChannelStrip s = StripOf(other); return s != null ? s.Title : "(none)"; });
        Check("names", "an app's sounds alone, never seen with voice, keep the app's name", plainSounds == "BVM Sounds Only", plainSounds);
        StopProbe("RS");
        StopProbe("RO");
        Ui(delegate { Settings.Remove("voice.BVM Role Probe"); return 0; });

        // Discord is built in as an app with voice: its sounds are named by role before any call
        // was seen (as on a new PC). "Discord Canary" stands in, so your running Discord, whose
        // voice the test copy may see, can't be what names it.
        Ui(delegate { Settings.Remove("voice.Discord Canary"); return 0; });
        int canary = StartProbe("RC", "Discord Canary", Guid.Empty, Guid.Empty, null, "--utility-sub-type=audio.mojom.AudioService");
        WaitUntil(delegate { return StripOf(canary) != null; }, 3000, out ms);
        string builtIn = Ui(delegate { ChannelStrip s = StripOf(canary); return s != null ? s.Title : "(none)"; });
        Check("names", "Discord's sounds are named \"(notifications & media)\" without a call seen first", builtIn == "Discord Canary (notifications & media)", builtIn);
        StopProbe("RC");
        WaitUntil(delegate { return StripOf(canary) == null; }, 3000, out ms);
        Check("names", "and no channel stays once it is gone", Ui(delegate { return StripOf(canary) == null; }), "");

        TestRolesTogether(dll);

        // A saved place under the old name moves to the new one.
        string before = Settings.Get("order");
        try
        {
            Settings.Set("order", "BVM Old\tSomeApp (notifications)\tSomeApp (voice)");
            string moved = string.Join(",", Mixer.SavedOrder().ToArray()) + " / " + Settings.Get("order").Replace('\t', ',');
            Check("names", "a saved place under \"(notifications)\" moves to \"(notifications & media)\", and is saved so",
                moved == "BVM Old,SomeApp (notifications & media),SomeApp (voice) / BVM Old,SomeApp (notifications & media),SomeApp (voice)", moved);
        }
        finally
        {
            if (before == null) Settings.Remove("order"); else Settings.Set("order", before);
        }
    }

    // An app's sounds and voice channels show together, sounds first, when they first appear,
    // even with other apps started in between; once one is dragged, the saved order decides.
    static void TestRolesTogether(string voiceDll)
    {
        string before = Settings.Get("order");
        long ms;
        try
        {
            Ui(delegate { Settings.Remove("order"); Settings.Remove("voice.BVM Pair"); return 0; });
            int sounds = StartProbe("PS", "BVM Pair", Guid.Empty, Guid.Empty, null, "--utility-sub-type=audio.mojom.AudioService");
            WaitUntil(delegate { return StripOf(sounds) != null; }, 3000, out ms);
            int between = StartProbe("PB", "BVM Pair Between", Guid.Empty);
            WaitUntil(delegate { return StripOf(between) != null; }, 3000, out ms);
            int voice = StartProbe("PV", "BVM Pair", Guid.Empty, Guid.Empty, null, "\"--load=" + voiceDll + "\"");
            Func<int, int> at = delegate(int pid) { return Ui(delegate { return form.Strips.IndexOf(StripOf(pid)); }); };
            WaitUntil(delegate { return Ui(delegate { ChannelStrip s = StripOf(voice); return s != null && s.Title == "BVM Pair (voice)"; }); }, 8000, out ms);
            // New while the window is open, it is at the end; its place is taken when the window opens again.
            Ui(delegate { form.ArrangeRows(); return 0; });
            int s0 = at(sounds), v0 = at(voice), b0 = at(between);
            Check("names", "an app's voice channel shows right under its notifications & media channel, ahead of apps started in between (window opened again)",
                s0 >= 0 && v0 == s0 + 1 && b0 > v0, "sounds " + s0 + ", voice " + v0 + ", app between " + b0);

            // Dragged to the end, then started again: it takes its saved place, not the one next to sounds.
            Ui(delegate { form.MoveChannel(StripOf(voice), form.Strips.Count - 1); return 0; });
            StopProbe("PV");
            WaitUntil(delegate { return StripOf(voice) == null; }, 3000, out ms);
            voice = StartProbe("PV2", "BVM Pair", Guid.Empty, Guid.Empty, null, "\"--load=" + voiceDll + "\"");
            WaitUntil(delegate { return Ui(delegate { ChannelStrip s = StripOf(voice); return s != null && s.Title == "BVM Pair (voice)"; }); }, 8000, out ms);
            Ui(delegate { form.ArrangeRows(); return 0; });
            int s1 = at(sounds), v1 = at(voice), n = Ui(delegate { return form.Strips.Count; });
            Check("names", "once dragged, it keeps the place you gave it", v1 == n - 1 && v1 != s1 + 1, "sounds " + s1 + ", voice " + v1 + " of " + n);
        }
        finally
        {
            StopProbe("PS");
            StopProbe("PB");
            StopProbe("PV");
            StopProbe("PV2");
            Ui(delegate { if (before == null) Settings.Remove("order"); else Settings.Set("order", before); Settings.Remove("voice.BVM Pair"); return 0; });
        }
    }

    static void TestAppsAppear()
    {
        Guid grouping = Guid.NewGuid();
        Stopwatch sw = Stopwatch.StartNew();
        int a = StartProbe("A", null, Guid.Empty);
        long readyA = sw.ElapsedMilliseconds;
        long ms;
        bool seen = WaitUntil(delegate { return StripOf(a) != null; }, 3000, out ms);
        Check("apps appear", "a new app gets a channel within " + AppearBudgetMs + " ms", seen && ms <= AppearBudgetMs,
            seen ? ms + " ms after its session existed (probe ready at " + readyA + " ms)" : "never");
        string title = Ui(delegate { ChannelStrip s = StripOf(a); return s != null ? s.Title : ""; });
        Check("apps appear", "an app without a session name is named after its exe description", title == "Mixer Test Probe", title);

        int b = StartProbe("B", "BVM Named Probe", Guid.Empty);
        WaitUntil(delegate { return StripOf(b) != null; }, 3000, out ms);
        title = Ui(delegate { ChannelStrip s = StripOf(b); return s != null ? s.Title : ""; });
        Check("apps appear", "an app's own session name wins", title == "BVM Named Probe", title);

        int c1 = StartProbe("C1", "BVM Group", grouping);
        int c2 = StartProbe("C2", "BVM Group", grouping);
        WaitUntil(delegate { AppGroup g = GroupOf(c1); return g != null && g.Sessions.Count == 2; }, 3000, out ms);
        string detail = Ui(delegate
        {
            AppGroup g1 = GroupOf(c1), g2 = GroupOf(c2);
            int strips = 0;
            foreach (ChannelStrip s in form.Strips) if (s.Title == "BVM Group") strips++;
            return (g1 != null && ReferenceEquals(g1, g2)) + " " + (g1 != null ? g1.Sessions.Count : 0) + " " + strips;
        });
        Check("apps appear", "sessions that share a grouping GUID share one channel", detail == "True 2 1", detail);

        int d = StartProbe("D", null, Guid.Empty);
        WaitUntil(delegate { return StripOf(d) != null; }, 3000, out ms);
        title = Ui(delegate { ChannelStrip s = StripOf(d); return s != null ? s.Title : ""; });
        Check("apps appear", "a second app with the same name is numbered", title == "Mixer Test Probe (2)", title);

        string order = Ui(delegate
        {
            List<string> keys = new List<string>();
            foreach (ChannelStrip s in form.Strips) keys.Add(s.Title);
            return string.Join(" | ", keys.ToArray());
        });
        int ia = order.IndexOf("Mixer Test Probe |"), ib = order.IndexOf("BVM Named Probe"), ic = order.IndexOf("BVM Group"), id = order.IndexOf("Mixer Test Probe (2)");
        Check("apps appear", "channels keep the order apps appeared in", ia >= 0 && ia < ib && ib < ic && ic < id, order);
    }

    static void TestSetFromUi()
    {
        int c1 = probePids["C1"], c2 = probePids["C2"];
        Stopwatch sw = Stopwatch.StartNew();
        Ui(delegate { StripOf(c1).UserSetPercent(37); return 0; });
        long ms;
        bool ok = WaitUntil(delegate { return Near(Independent.Volume(c1), 0.37f) && Near(Independent.Volume(c2), 0.37f); }, 1000, out ms);
        Check("set level", "moving a group's channel sets every session in it, within " + ReactionBudgetMs + " ms", ok && ms <= ReactionBudgetMs,
            Independent.Volume(c1) + " " + Independent.Volume(c2) + " after " + ms + " ms");
        Ui(delegate { StripOf(c1).UserToggleMute(); return 0; });
        ok = WaitUntil(delegate { return Independent.Mute(c1) && Independent.Mute(c2); }, 1000, out ms);
        Check("set level", "muting a group's channel mutes every session in it", ok && ms <= ReactionBudgetMs, ms + " ms");
        Ui(delegate { StripOf(c1).UserToggleMute(); return 0; });
        ok = WaitUntil(delegate { return !Independent.Mute(c1) && !Independent.Mute(c2); }, 1000, out ms);
        Check("set level", "and unmutes them", ok, ms + " ms");
    }

    static void TestMouse()
    {
        int a = probePids["A"];
        IntPtr h = Ui(delegate { return StripOf(a).Handle; });
        Point p80 = Ui(delegate { return StripOf(a).SliderPoint(80); });
        Point p20 = Ui(delegate { return StripOf(a).SliderPoint(20); });
        PostMessage(h, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), LParam(p80));
        long ms;
        bool ok = WaitUntil(delegate { return Near(Independent.Volume(a), 0.80f); }, 1000, out ms);
        Check("mouse", "clicking the slider sets that level", ok, Independent.Volume(a).ToString(CultureInfo.InvariantCulture));
        PostMessage(h, WM_MOUSEMOVE, new IntPtr(MK_LBUTTON), LParam(p20));
        PostMessage(h, WM_LBUTTONUP, IntPtr.Zero, LParam(p20));
        ok = WaitUntil(delegate { return Near(Independent.Volume(a), 0.20f); }, 1000, out ms);
        Check("mouse", "dragging the slider follows the pointer", ok, Independent.Volume(a).ToString(CultureInfo.InvariantCulture));
        bool dragging = Ui(delegate { return StripOf(a).Dragging; });
        Check("mouse", "releasing the button ends the drag", !dragging, "");

        Point mute = Ui(delegate { return StripOf(a).MuteButtonCenter(); });
        PostMessage(h, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), LParam(mute));
        PostMessage(h, WM_LBUTTONUP, IntPtr.Zero, LParam(mute));
        ok = WaitUntil(delegate { return Independent.Mute(a); }, 1000, out ms);
        Check("mouse", "the mute button mutes", ok, "");
        PostMessage(h, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), LParam(mute));
        PostMessage(h, WM_LBUTTONUP, IntPtr.Zero, LParam(mute));
        ok = WaitUntil(delegate { return !Independent.Mute(a); }, 1000, out ms);
        Check("mouse", "and unmutes", ok, "");

        // The wheel never sets a level: not over the channel, not on its slider, not on the device's.
        Point[] wheelAt = Ui(delegate
        {
            ChannelStrip s = StripOf(a), d = form.DeviceStrip;
            return new Point[] { s.PointToScreen(new Point(s.Width / 2, s.Height / 2)), s.PointToScreen(s.SliderPoint(20)), d.PointToScreen(d.SliderPoint(50)) };
        });
        for (int i = 0; i < 2; i++)
            for (int n = 0; n < 3; n++)
                PostMessage(h, WM_MOUSEWHEEL, new IntPtr(n == 1 ? unchecked((int)0xFF880000) : 120 << 16), LParam(wheelAt[i]));
        // The device is a real one: one notch toward the side with room (at 100 an up notch could not
        // show), read, one notch back, so even a failure leaves it as it was.
        IntPtr dh = Ui(delegate { return form.DeviceStrip.Handle; });
        int devBefore = Ui(delegate { return form.DeviceStrip.Percent; });
        IntPtr up = new IntPtr(120 << 16), down = new IntPtr(unchecked((int)0xFF880000));
        PostMessage(dh, WM_MOUSEWHEEL, devBefore >= 50 ? down : up, LParam(wheelAt[2]));
        int devAfter = Ui(delegate { return form.DeviceStrip.Percent; });   // read after the wheel message: it was posted first
        PostMessage(dh, WM_MOUSEWHEEL, devBefore >= 50 ? up : down, LParam(wheelAt[2]));
        float appAfter = Independent.Volume(a);
        Check("mouse", "the wheel leaves the app's and the device's levels alone", Near(appAfter, 0.20f) && devAfter == devBefore,
            "app " + appAfter.ToString(CultureInfo.InvariantCulture) + ", device " + devBefore + " -> " + devAfter);
    }

    static void TestKeyboard()
    {
        int a = probePids["A"];
        IntPtr h = Ui(delegate { return StripOf(a).Handle; });
        PostKey(h, VK_UP);
        long ms;
        bool ok = WaitUntil(delegate { return Near(Independent.Volume(a), 0.21f); }, 1000, out ms);
        Check("keyboard", "Up adds 1", ok, Independent.Volume(a).ToString(CultureInfo.InvariantCulture));
        PostKey(h, VK_NEXT);
        ok = WaitUntil(delegate { return Near(Independent.Volume(a), 0.11f); }, 1000, out ms);
        Check("keyboard", "Page Down takes 10", ok, Independent.Volume(a).ToString(CultureInfo.InvariantCulture));
        PostKey(h, VK_M);
        ok = WaitUntil(delegate { return Independent.Mute(a); }, 1000, out ms);
        PostKey(h, VK_M);
        bool ok2 = WaitUntil(delegate { return !Independent.Mute(a); }, 1000, out ms);
        Check("keyboard", "M mutes and unmutes", ok && ok2, "");
    }

    static void TestExternalChanges()
    {
        int a = probePids["A"];
        Independent.SetVolume(a, 0.61f);
        long ms;
        bool ok = WaitUntil(delegate { return Ui(delegate { return StripOf(a).Percent; }) == 61; }, 1000, out ms);
        Check("elsewhere", "a level set by another program shows within " + ReactionBudgetMs + " ms", ok && ms <= ReactionBudgetMs, ms + " ms");
        Independent.SetMute(a, true);
        ok = WaitUntil(delegate { return Ui(delegate { return StripOf(a).Muted; }); }, 1000, out ms);
        Check("elsewhere", "mute set by another program shows within " + ReactionBudgetMs + " ms", ok && ms <= ReactionBudgetMs, ms + " ms");
        Independent.SetMute(a, false);
        WaitUntil(delegate { return !Ui(delegate { return StripOf(a).Muted; }); }, 1000, out ms);

        // A session that cannot be read (as when its app is closing) keeps its last level on screen.
        string kept = Ui(delegate
        {
            AppGroup g = GroupOf(a);
            ChannelStrip s = StripOf(a);
            int shown = s.Percent;
            foreach (Session x in g.Sessions) x.Detach();
            form.UpdateLevels();
            string r = shown + " " + s.Percent;
            form.PollNow();   // takes the sessions back
            return r;
        });
        string[] kp = kept.Split(' ');
        Check("elsewhere", "a level that cannot be read keeps the last value on screen", kp[0] == kp[1] && kp[0] != "0", kept);

        int b = probePids["B"];
        Independent.SetName(b, "BVM Renamed Probe");
        ok = WaitUntil(delegate { ChannelStrip s = Ui(delegate { return StripOf(b); }); return s != null && Ui(delegate { return s.Title; }) == "BVM Renamed Probe"; }, 2000, out ms);
        Check("elsewhere", "a new session name shows", ok, ms + " ms");
    }

    static void TestRemoval()
    {
        int a = probePids["A"];
        StopProbe("A");
        long ms;
        bool gone = WaitUntil(delegate { return StripOf(a) == null; }, 4000, out ms);
        Check("app exits", "its channel goes away within 1000 ms", gone && ms <= 1000, gone ? ms + " ms" : "still there");
        string d = Ui(delegate { ChannelStrip s = StripOf(probePids["D"]); return s != null ? s.Title : ""; });
        Info("after the first probe left, the second one's channel is named '" + d + "'");
    }

    // One session used by two processes (as WhatsApp Desktop's is): Windows reports it with
    // AUDCLNT_S_NO_SINGLE_PROCESS and the PID of the process that made it.
    static void TestSharedSession()
    {
        const string name = "BVM Shared Session";
        Guid shared = Guid.NewGuid();
        int x1 = StartProbe("X1", name, Guid.Empty, shared);
        int x2 = StartProbe("X2", null, Guid.Empty, shared);
        long ms;
        bool shown = WaitUntil(delegate { return Ui(delegate { return StripTitled(name) != null; }); }, 3000, out ms);
        string multi = Ui(delegate { AppGroup g = GroupOf(x1); return g != null ? g.Sessions.Count + " " + g.Sessions[0].MultiProcess : "none"; });
        Check("shared session", "a session shared by two processes gets one channel", shown && multi == "1 True", multi);

        StopProbe("X1");
        try { using (Process p = Process.GetProcessById(x1)) p.WaitForExit(5000); } catch (ArgumentException) { }
        Thread.Sleep(800);   // a few app list polls
        bool stays = Ui(delegate { return StripTitled(name) != null; });
        Check("shared session", "it stays while another process still uses it, after the one that made it exits", stays, "");

        StopProbe("X2");
        bool gone = WaitUntil(delegate { return Ui(delegate { return StripTitled(name) == null; }); }, 3000, out ms);
        Check("shared session", "it goes when the last process leaves", gone, gone ? ms + " ms" : "still there");
    }

    static ChannelStrip StripTitled(string title)
    {
        foreach (ChannelStrip s in form.Strips) if (s.Title == title && !form.Ended(s)) return s;   // not a greyed row
        return null;
    }

    static void TestDeviceLevel()
    {
        string def = Ui(delegate { return form.Mixer.DefaultId; });
        float min, max;
        Independent.Range(def, out min, out max);
        // Never moved here: on a locked default device that would turn down the device being
        // listened on (the mixer's own volume). TestDeviceGain tests that on another device.
        bool defLocked = Ui(delegate { return form.Mixer.MasterLocked; });
        Check("device level", "a device whose level Windows cannot change is recognised, and its slider stays usable (default: " + min + " to " + max + " dB)",
            defLocked == (max - min < 0.01f) && !Ui(delegate { return form.DeviceStrip.LevelLocked; }), defLocked.ToString());

        // The write path, on a device whose level can change. A device other than the default is
        // preferred, so the one being listened on is left alone.
        string target = "";
        List<string> ids = Ui(delegate { List<string> l = new List<string>(); foreach (DeviceInfo d in form.Mixer.Devices) l.Add(d.Id); return l; });
        ids.Remove(def);
        ids.Add(def);
        foreach (string id in ids)
        {
            Independent.Range(id, out min, out max);
            if (max - min >= 0.01f) { target = id; break; }
        }
        if (target.Length == 0) { Info("no device with a changeable level; device level write skipped"); return; }
        Ui(delegate { form.PickDevice(target); return 0; });
        float before; bool muteBefore;
        Independent.Master(target, out before, out muteBefore);
        try
        {
            int pct = (int)Math.Round(before * 100);
            int want = pct >= 50 ? pct - 10 : pct + 10;
            Ui(delegate { form.DeviceStrip.UserSetPercent(want); return 0; });
            long ms;
            bool ok = WaitUntil(delegate { float v; bool m; Independent.Master(target, out v, out m); return Near(v, want / 100f); }, 1000, out ms);
            Check("device level", "the device channel sets the device level, within " + ReactionBudgetMs + " ms (" + Name(target) + ", put back after)",
                ok && ms <= ReactionBudgetMs, ms + " ms");
            Ui(delegate { form.DeviceStrip.UserToggleMute(); return 0; });
            ok = WaitUntil(delegate { float v; bool m; Independent.Master(target, out v, out m); return m != muteBefore; }, 1000, out ms);
            Check("device level", "the device mute button toggles the device mute (put back after)", ok, ms + " ms");
        }
        finally
        {
            Independent.SetMaster(target, before, muteBefore);
            Ui(delegate { form.PickDevice(def); return 0; });
        }
        float after; bool muteAfter;
        Independent.Master(target, out after, out muteAfter);
        Check("device level", "that device's level and mute are back as they were", Math.Abs(after - before) < 0.0001f && muteAfter == muteBefore,
            before + "/" + muteBefore + " -> " + after + "/" + muteAfter);
    }

    static string Name(string id)
    {
        return Ui(delegate { DeviceInfo d = form.Mixer.Find(id); return d != null ? d.Name : id; });
    }

    static void TestDeviceSwitch()
    {
        string def = Ui(delegate { return form.Mixer.DefaultId; });
        string other = Ui(delegate
        {
            foreach (DeviceInfo d in form.Mixer.Devices) if (d.Id != def) return d.Id;
            return "";
        });
        if (other.Length == 0) { Info("only one output device; device switch skipped"); return; }
        int b = probePids["B"];
        string orderBefore = Ui(delegate { return Titles(); });
        Point locBefore = Ui(delegate { return form.Location; });
        Point moved = new Point(locBefore.X + 40, locBefore.Y + 30);
        Ui(delegate { form.Location = moved; return 0; });
        // As a click on its tile does. The click asks Windows to make it the default; the test only
        // records that (MixerForm.SetDefaultDevice), so the real default stays and the device is
        // shown as a picked, non-default one.
        lock (defaultRequests) defaultRequests.Clear();
        Ui(delegate { foreach (DeviceTile t in form.DeviceTiles) if (t.DeviceId == other) t.Pick(); return 0; });
        Point locOther = Ui(delegate { return form.Location; });
        Check("device switch", "switching output device keeps the window where the user moved it", locOther == moved, moved + " -> " + locOther);
        string asked = string.Join(", ", defaultRequests.ToArray());
        Check("device switch", "clicking a device's tile asks Windows to make it the default", asked == other, asked);
        IPolicyConfig pc = CoreAudio.PolicyConfig();
        Check("device switch", "Windows hands out the interface the Sound control panel sets the default with", pc != null, "");
        CoreAudio.Release(pc);
        Ui(delegate { foreach (DeviceTile t in form.DeviceTiles) if (t.DeviceId == def) t.Pick(); return 0; });
        Check("device switch", "clicking the default device's tile asks for nothing", defaultRequests.Count == 1, string.Join(", ", defaultRequests.ToArray()));
        Ui(delegate { foreach (DeviceTile t in form.DeviceTiles) if (t.DeviceId == other) t.Pick(); return 0; });
        string state = Ui(delegate
        {
            return (form.Mixer.Device.Id == other && form.DeviceTiles.Exists(delegate(DeviceTile t) { return t.Selected && t.DeviceId == other; })) + " " + form.Mixer.FollowDefault + " " + (StripOf(b) == null) + " " +
                form.Text.EndsWith(form.Mixer.Device.Name);
        });
        Check("device switch", "picking another device shows that device and its apps only", state == "True False True True", state);
        Thread.Sleep(1200);   // a device poll must not jump back to the default
        string still = Ui(delegate { return form.Mixer.Device.Id; });
        Check("device switch", "a picked device stays picked", still == other, still);
        Ui(delegate { form.PickDevice(def); return 0; });
        Point locBack = Ui(delegate { return form.Location; });
        Check("device switch", "switching back to the default device keeps the window in place", locBack == moved, moved + " -> " + locBack);
        Ui(delegate { form.Location = locBefore; return 0; });
        state = Ui(delegate { return (form.Mixer.Device.Id == def) + " " + form.Mixer.FollowDefault + " " + (StripOf(b) != null); });
        Check("device switch", "picking the default again follows the default and shows its apps", state == "True True True", state);
        string orderAfter = Ui(delegate { return Titles(); });
        Check("device switch", "the apps keep their order after switching away and back", orderAfter == orderBefore, orderBefore + "  ->  " + orderAfter);
    }

    static string Titles()
    {
        List<string> t = new List<string>();
        foreach (ChannelStrip s in form.Strips) t.Add(s.Title);
        return string.Join(" | ", t.ToArray());
    }

    static void TestShowMessage()
    {
        IntPtr h = Ui(delegate { return form.Handle; });
        int before = Ui(delegate { return form.ShowRequests; });
        PostMessage(h, MixerForm.ShowMessage, IntPtr.Zero, IntPtr.Zero);
        long ms;
        bool ok = WaitUntil(delegate { return Ui(delegate { return form.ShowRequests; }) == before + 1; }, 1000, out ms);
        Check("second copy", "the window answers a second copy's show request", ok && ShowMessageValid(), ms + " ms");
    }

    static bool ShowMessageValid() { return MixerForm.ShowMessage >= 0xC000; }

    // The tray icon itself is never shown in tests (it would appear on the user's taskbar), so
    // its clicks are made by calling what they call.
    static void TestTray()
    {
        IntPtr h = Ui(delegate { return form.Handle; });
        string setup = Ui(delegate
        {
            List<string> items = new List<string>();
            foreach (ToolStripItem i in form.TrayMenu.Items) items.Add(i is ToolStripSeparator ? "-" : i.Text);
            return form.Tray.Text + " | " + string.Join(", ", items.ToArray()) + " | icon " +
                (form.Tray.Icon != null ? form.Tray.Icon.Width + "px" : "none") + " | on the taskbar " + form.Tray.Visible;
        });
        string want = App.Name + " | Open Volume Mixer, Start with Windows, Check for updates, -, Exit | icon " + SystemInformation.SmallIconSize.Width + "px | on the taskbar False";
        Check("tray", "tray icon and its menu are ready (the test's own icon stays off your taskbar)", setup == want, setup);

        long ms;
        PostMessage(h, WM_SYSCOMMAND, new IntPtr(SC_CLOSE), IntPtr.Zero);
        bool hidden = WaitUntil(delegate { return !Ui(delegate { return form.Visible; }); }, 1000, out ms);
        string state = Ui(delegate { return form.IsDisposed + " " + form.Polling; });
        Check("tray", "the X button hides the window to the tray, and polling stops", hidden && state == "False False", ms + " ms, disposed/polling " + state);

        int t0 = Ui(delegate { return form.Ticks; });
        Thread.Sleep(300);
        int t1 = Ui(delegate { return form.Ticks; });
        Check("tray", "no polling at all while hidden", t1 == t0, (t1 - t0) + " ticks in 300 ms");

        int p = StartProbe("T", "BVM Tray Probe", Guid.Empty);
        bool absent = StripOf(p) == null;
        Stopwatch sw = Stopwatch.StartNew();
        Ui(delegate { form.TrayClicked(false); return 0; });
        long openMs = sw.ElapsedMilliseconds;
        string shown = Ui(delegate { return form.Visible + " " + form.Polling + " " + (StripOf(p) != null); });
        Check("tray", "clicking the tray icon opens it, already showing an app that started while it was hidden (within " + ReactionBudgetMs + " ms)",
            absent && shown == "True True True" && openMs <= ReactionBudgetMs, "absent while hidden " + absent + ", visible/polling/channel " + shown + ", " + openMs + " ms");
        StopProbe("T");

        Ui(delegate { form.TrayClicked(true); return 0; });
        bool hid = !Ui(delegate { return form.Visible; });
        PostMessage(h, MixerForm.ShowMessage, IntPtr.Zero, IntPtr.Zero);
        bool back = WaitUntil(delegate { return Ui(delegate { return form.Visible && form.Polling; }); }, 1000, out ms);
        Check("tray", "clicking it while the mixer is in front hides it; starting the program again brings it back", hid && back, ms + " ms");

        // External WM_CLOSE (e.g. taskbar "Close window" or a window-closing tool) hides to tray instead of killing it.
        PostMessage(h, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        bool wmHid = WaitUntil(delegate { return !Ui(delegate { return form.Visible; }); }, 1000, out ms);
        string wmState = Ui(delegate { return form.IsDisposed + " " + form.Polling; });
        Check("tray", "a direct WM_CLOSE hides to the tray instead of exiting the program", wmHid && wmState == "False False", ms + " ms, disposed/polling " + wmState);
        PostMessage(h, MixerForm.ShowMessage, IntPtr.Zero, IntPtr.Zero);
        WaitUntil(delegate { return Ui(delegate { return form.Visible; }); }, 1000, out ms);

        PostKey(h, VK_ESCAPE);
        bool escHid = WaitUntil(delegate { return !Ui(delegate { return form.Visible; }); }, 1000, out ms);
        Ui(delegate { MenuItem("Open Volume Mixer").PerformClick(); return 0; });
        bool reopened = Ui(delegate { return form.Visible && form.Polling; });
        Check("tray", "Esc hides it too, and Open Volume Mixer in the tray menu brings it back", escHid && reopened, ms + " ms");

        // Auto-hide. The test window never takes the focus, so losing it is played by calling the
        // check with the window now in front: the desktop's (another process) or the mixer's own.
        IntPtr other = GetDesktopWindow();
        string off = Ui(delegate { form.AutoHideCheck(other); return form.AutoHide + " " + form.Visible + " " + form.AutoHideButton.Visible; });
        Check("auto-hide", "the auto-hide button is there and off at first; with it off, clicking away keeps the window", off == "False True True", "on/visible/button " + off);
        // A picture of the button off, then on, side by side (snapshot-autohide.png).
        Bitmap pair = Ui(delegate
        {
            AutoHideButton btn = form.AutoHideButton;
            Bitmap both = new Bitmap(btn.Width * 2, btn.Height);
            using (Bitmap one = new Bitmap(btn.Width, btn.Height))
            using (Graphics g = Graphics.FromImage(both))
            {
                btn.DrawToBitmap(one, new Rectangle(0, 0, one.Width, one.Height));
                g.DrawImage(one, 0, 0);
                btn.PerformClick();
                btn.DrawToBitmap(one, new Rectangle(0, 0, one.Width, one.Height));
                g.DrawImage(one, btn.Width, 0);
            }
            return both;
        });
        pair.Save(Path.Combine(outDir, "snapshot-autohide.png"));
        bool differ = false;
        for (int y = 0; y < pair.Height && !differ; y++)
            for (int x = 0; x < pair.Width / 2 && !differ; x++)
                if (pair.GetPixel(x, y).ToArgb() != pair.GetPixel(x + pair.Width / 2, y).ToArgb()) differ = true;
        pair.Dispose();
        Check("auto-hide", "its button looks different when on (see snapshot-autohide.png)", differ, "");
        string on =Ui(delegate { return form.AutoHide + " " + form.AutoHideButton.On + " " + Settings.Get("autohide"); });
        Check("auto-hide", "its button turns it on and it is remembered", on == "True True on", on);
        bool kept = Ui(delegate { form.AutoHideCheck(h); return form.Visible; });
        Check("auto-hide", "the mixer's own windows in front (menus, messages) keep it open", kept, "visible " + kept);
        sw = Stopwatch.StartNew();
        string gone = Ui(delegate { form.AutoHideCheck(other); return form.Visible + " " + form.Polling; });
        long hideMs = sw.ElapsedMilliseconds;
        Check("auto-hide", "another program's window in front hides it to the tray (within " + ReactionBudgetMs + " ms)",
            gone == "False False" && hideMs <= ReactionBudgetMs, "visible/polling " + gone + ", " + hideMs + " ms");
        bool clickHides = Ui(delegate { return form.InFrontAtTrayClick(); });
        Check("auto-hide", "the tray click that made it hide does not open it again", clickHides, "counts as in front " + clickHides);
        Thread.Sleep(600);
        Ui(delegate { form.TrayClicked(form.InFrontAtTrayClick()); return 0; });
        bool reopen = Ui(delegate { return form.Visible && form.Polling; });
        Check("auto-hide", "a later tray click opens it again", reopen, "visible " + reopen);
        Ui(delegate { form.SetAutoHide(false); return 0; });

        EventWaitHandle request;
        bool listening =EventWaitHandle.TryOpenExisting(MixerForm.ExitEventName(Process.GetCurrentProcess().Id), out request);
        if (listening) request.Dispose();
        Check("tray", "it listens for the exit request the install scripts send", listening, MixerForm.ExitEventName(Process.GetCurrentProcess().Id));
    }

    // Against scratch keys: Main points Startup.RunKey and ApprovedKey there before the window exists.
    static void TestStartWithWindows()
    {
        string want = "\"" + Application.ExecutablePath + "\" /tray";
        try
        {
            Registry.CurrentUser.DeleteSubKeyTree(ScratchKey, false);
            string before = Ticked();
            Click("Start with Windows");
            Check("start with windows", "ticking it adds a startup entry that starts this exe hidden in the tray",
                before == "False" && Ticked() == "True" && ScratchValue(Startup.RunKey) as string == want,
                before + " -> " + Ticked() + ", " + ScratchValue(Startup.RunKey));

            SetScratchValue(Startup.ApprovedKey, new byte[] { 3, 0, 0, 0, 1, 2, 3, 4, 5, 6, 7, 8 }, RegistryValueKind.Binary);
            string switchedOff = Ticked();
            Click("Start with Windows");
            Check("start with windows", "switched off in Task Manager shows unticked; ticking it clears that switch",
                switchedOff == "False" && Ticked() == "True" && ScratchValue(Startup.ApprovedKey) == null && ScratchValue(Startup.RunKey) as string == want,
                switchedOff + " -> " + Ticked());

            SetScratchValue(Startup.RunKey, "\"C:\\Other\\BarkBarkVolumeMixer.exe\" /tray", RegistryValueKind.String);
            string other = Ticked();
            Click("Start with Windows");
            Check("start with windows", "an entry that starts another copy shows unticked; ticking it points the entry here",
                other == "False" && Ticked() == "True" && ScratchValue(Startup.RunKey) as string == want, other + " -> " + Ticked());

            SaveMenuSnapshot("snapshot-tray-menu.png");
            Click("Start with Windows");
            Check("start with windows", "unticking it removes the entry", Ticked() == "False" && ScratchValue(Startup.RunKey) == null, Ticked());
        }
        finally { Registry.CurrentUser.DeleteSubKeyTree(ScratchKey, false); }
    }

    static string Ticked()
    {
        return Ui(delegate { form.UpdateTrayMenu(); return ((ToolStripMenuItem)MenuItem("Start with Windows")).Checked.ToString(); });
    }

    static void Click(string item) { Ui(delegate { MenuItem(item).PerformClick(); return 0; }); }

    static object ScratchValue(string key)
    {
        using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key)) return k != null ? k.GetValue(Startup.ValueName) : null;
    }

    static void SetScratchValue(string key, object value, RegistryValueKind kind)
    {
        using (RegistryKey k = Registry.CurrentUser.CreateSubKey(key)) k.SetValue(Startup.ValueName, value, kind);
    }

    // The real entry and Task Manager's switch for it, to check the tests leave them as they were.
    static string RealStartup()
    {
        string s = "";
        foreach (string key in new string[] { @"Software\Microsoft\Windows\CurrentVersion\Run", @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" })
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(key))
            {
                object v = k != null ? k.GetValue(Startup.ValueName) : null;
                s += (v is byte[] ? BitConverter.ToString((byte[])v) : v == null ? "(none)" : v.ToString()) + "; ";
            }
        return s;
    }

    // The tray menu as it would open (never shown in tests), for a look at its colors and check mark.
    static void SaveMenuSnapshot(string name)
    {
        Ui(delegate
        {
            form.UpdateTrayMenu();
            ContextMenuStrip m = form.TrayMenu;
            Size size = m.GetPreferredSize(Size.Empty);
            m.Size = size;
            using (Bitmap b = new Bitmap(size.Width, size.Height))
            {
                m.DrawToBitmap(b, new Rectangle(Point.Empty, size));
                b.Save(Path.Combine(outDir, name), ImageFormat.Png);
            }
            return 0;
        });
    }

    static ToolStripItem MenuItem(string text)
    {
        foreach (ToolStripItem i in form.TrayMenu.Items) if (i.Text == text) return i;
        throw new Exception("no tray menu item '" + text + "'");
    }

    // The device's slider and the apps' sliders start and end at the same height (in the window's
    // coordinates), with or without the sideways scroll bar.
    static string SliderEnds()
    {
        return Ui(delegate
        {
            List<string> parts = new List<string>();
            ChannelStrip first = form.Strips.Count > 0 ? form.Strips[0] : null;
            foreach (ChannelStrip s in new ChannelStrip[] { form.DeviceStrip, first })
            {
                if (s == null) continue;
                Point top = form.PointToClient(s.PointToScreen(s.SliderPoint(100)));
                Point bottom = form.PointToClient(s.PointToScreen(s.SliderPoint(0)));
                parts.Add(top.Y + "-" + bottom.Y);
            }
            return string.Join(" ", parts.ToArray()) + " bar " + form.ScrollBar.Visible + " | heights device " + form.DeviceStrip.Height +
                " app " + (first != null ? first.Height : 0) + " viewport " + form.Viewport.ClientSize.Height + " appsTop " +
                form.PointToClient(form.Viewport.PointToScreen(Point.Empty)).Y + " deviceTop " + form.PointToClient(form.DeviceStrip.PointToScreen(Point.Empty)).Y;
        });
    }

    static bool SlidersLevel(string ends)
    {
        string[] p = ends.Split(' ');
        return p.Length >= 4 && p[0] == p[1];
    }

    // A new app widens the window by one channel and its leaving narrows it back, around the
    // window's centre.
    static void TestWindowFits()
    {
        // The apps already playing are hidden first, so the window starts below the limit whatever is running.
        List<string> hidden = HideRunningApps();
        try { FitAcrossTheLimit(); }
        finally { ShowAgain(hidden); }
        Info("window size: hid " + hidden.Count + " running apps for the test, then showed them again");
    }

    // Hides every app playing on this PC (in the test copy's settings), so a test knows which
    // channels there are. Returns the keys for ShowAgain.
    static List<string> HideRunningApps()
    {
        return Ui(delegate
        {
            List<string> keys = new List<string>();
            foreach (AppGroup g in form.Mixer.Groups)
            {
                string key = Mixer.HideKey(g);
                if (g.IsSystem || g.Hidden || Settings.Get(key) != null || keys.Contains(key)) continue;
                Settings.Set(key, "1");
                keys.Add(key);
            }
            form.PollNow();
            form.ArrangeRows();   // as hiding from the menu does
            return keys;
        });
    }

    static void ShowAgain(List<string> keys)
    {
        Ui(delegate
        {
            foreach (string key in keys) Settings.Remove(key);
            form.PollNow();
            form.ArrangeRows();
            return 0;
        });
    }

    // The room for the scroll bar is kept whether it shows or not, so in either look nothing
    // moves when the bar comes or goes: the window is made big enough for every channel, then
    // small enough for one, and the sliders' ends must be where they were.
    static void TestBarMovesNothing()
    {
        List<string> hidden = HideRunningApps();
        Size before = Ui(delegate { return form.Size; });
        long ms;
        try
        {
            int a = StartProbe("B1", "BVM Bar Probe 1", Guid.Empty), b = StartProbe("B2", "BVM Bar Probe 2", Guid.Empty);
            WaitUntil(delegate { return StripOf(a) != null && StripOf(b) != null; }, 2000, out ms);
            foreach (bool rows in new bool[] { false, true })
            {
                string r = Ui(delegate
                {
                    form.SetLook(rows);
                    ScrollBar bar = rows ? (ScrollBar)form.RowScrollBar : form.ScrollBar;
                    int n = form.Strips.Count;
                    if (rows) form.Height = form.MinimumSize.Height + n * ChannelStrip.RowHeight();
                    else form.Width = form.MinimumSize.Width + n * form.Strips[0].Width;
                    string without = SliderPoints();
                    bool shownBefore = bar.Visible;
                    if (rows) form.Height = form.MinimumSize.Height;
                    else form.Width = form.MinimumSize.Width;
                    return shownBefore + " " + bar.Visible + " | " + without + " | " + SliderPoints();
                });
                string[] p = r.Split('|');
                Check("scroll bar", "in the " + (rows ? "rows" : "columns") + " look, no slider moves when the scroll bar shows",
                    p[0].Trim() == "False True" && p[1].Trim() == p[2].Trim(), "bar before, after | device and first app's slider ends without | with: " + r);
            }
        }
        finally
        {
            Ui(delegate { form.SetLook(false); form.Size = before; return 0; });
            StopProbe("B1");
            StopProbe("B2");
            ShowAgain(hidden);
        }
    }

    // Both ends of the device's slider and the first app's, in the window. Call on the UI thread.
    static string SliderPoints()
    {
        List<string> parts = new List<string>();
        foreach (ChannelStrip s in new ChannelStrip[] { form.DeviceStrip, form.Strips[0] })
            foreach (int pct in new int[] { 0, 100 })
            {
                Point pt = form.PointToClient(s.PointToScreen(s.SliderPoint(pct)));
                parts.Add(pt.X + "," + pt.Y);
            }
        return string.Join(" ", parts.ToArray());
    }

    static void FitAcrossTheLimit()
    {
        Ui(delegate { form.Refit(); return 0; });
        Rectangle before = Ui(delegate { return form.Bounds; });
        int sw = Ui(delegate { return form.Strips.Count > 0 ? form.Strips[0].Width : 0; });
        int stripH = Ui(delegate { return form.Strips.Count > 0 ? form.Strips[0].Height : 0; });
        int max = MixerForm.FittedChannels;
        // Probes are added one by one until there is one channel more than the window fits. Each
        // one below the limit widens the window by a channel; past it, the width stays and a scroll
        // bar shows in the room kept for it, so the channels keep their height.
        List<string> tags = new List<string>();
        Rectangle last = before;
        string widen = "", past = "";
        long ms;
        try
        {
            for (int i = 1; i == 1 || (Ui(delegate { return form.Strips.Count; }) <= max && i <= max + 2); i++)
            {
                int n = Ui(delegate { return form.Strips.Count; });
                string tag = "F" + i;
                int pid = StartProbe(tag, "BVM Fit Probe " + i, Guid.Empty);
                tags.Add(tag);
                WaitUntil(delegate { return StripOf(pid) != null; }, 2000, out ms);
                Rectangle now = Ui(delegate { return form.Bounds; });
                // While the window is open it grows from its left edge, so no channel moves. The
                // device tiles above can set the width while there are few channels, so a step
                // may add less than a channel, or nothing.
                int d = now.Width - last.Width;
                bool ok = n < max ? d >= 0 && d <= sw && now.Left == last.Left : d == 0;
                if (!ok) widen += " " + (n + 1) + " channels: " + last.Width + " -> " + now.Width;
                last = now;
            }
            past = Ui(delegate
            {
                bool heights = true;
                foreach (ChannelStrip c in form.Strips) heights &= c.Height == stripH;
                return form.Strips.Count + " " + form.ScrollBar.Visible + " " + heights;
            });
            SaveSnapshot("snapshot-scroll.png");
        }
        finally
        {
            foreach (string t in tags) StopProbe(t);
        }
        // The apps' rows stay, greyed, while the window is open; opened again, it fits.
        foreach (string t in tags) WaitUntil(delegate { return Ui(delegate { return GroupOf(probePids[t]) == null; }); }, 3000, out ms);
        Rectangle back = Ui(delegate { form.CloseToTray(); form.TrayClicked(false); return form.Bounds; });
        Check("window size", "each new app widens the window by up to one channel, keeping its left edge, up to " + max + " channels",
            widen == "", widen == "" ? "channel " + sw : widen);
        Check("window size", "past " + max + " the width stays, a scroll bar shows, and the channels keep their height",
            past.EndsWith(" True True") && int.Parse(past.Split(' ')[0]) > max, past + " (count, bar, heights " + stripH + ")");
        Check("window size", "it goes back to its size when the apps have left and it opens again", back.Size == before.Size, before.Size + " -> " + back.Size);
    }

    // The row look: switched by its button, every channel a row, the device's slider in line with
    // the apps', mouse and keys along the row, scrolling down, the choice saved; then back.
    static void TestRowsLook()
    {
        int pid = StartProbe("R", "BVM Row Probe", Guid.Empty);
        int longPid = StartProbe("RL", "BVM Row Probe (notifications & media)", Guid.Empty);
        long ms;
        WaitUntil(delegate { return StripOf(pid) != null && StripOf(longPid) != null; }, 2000, out ms);
        Point centre = Ui(delegate { return new Point(form.Left + form.Width / 2, form.Top + form.Height / 2); });
        Ui(delegate { form.LookSwitch.PerformClick(); return 0; });
        try
        {
            string rows = Ui(delegate
            {
                int rh = ChannelStrip.RowHeight();
                bool all = form.DeviceStrip.Rows, stacked = true;
                List<ChannelStrip> s = form.Strips;
                for (int i = 0; i < s.Count; i++)
                {
                    all &= s[i].Rows;
                    stacked &= s[i].Height == rh && s[i].Top == s[0].Top + i * rh && s[i].Width == form.Viewport.ClientSize.Width;
                }
                Point c = new Point(form.Left + form.Width / 2, form.Top + form.Height / 2);
                return form.RowsLook + " " + all + " " + stacked + " " + (Math.Abs(c.X - centre.X) <= 1 && Math.Abs(c.Y - centre.Y) <= 1);
            });
            Check("rows look", "the look button turns every channel into a row, one under the other, keeping the window's centre", rows == "True True True True", rows);

            string ends = Ui(delegate
            {
                List<string> parts = new List<string>();
                foreach (ChannelStrip s in new ChannelStrip[] { form.DeviceStrip, StripOf(pid) })
                {
                    Point a = form.PointToClient(s.PointToScreen(s.SliderPoint(0))), b = form.PointToClient(s.PointToScreen(s.SliderPoint(100)));
                    parts.Add(a.X + "-" + b.X);
                }
                return string.Join(" ", parts.ToArray());
            });
            string[] e = ends.Split(' ');
            Check("rows look", "the device's slider and the apps' sliders line up", e[0] == e[1], "device, app: " + ends);

            string names = Ui(delegate
            {
                ChannelStrip l = StripOf(longPid), s = StripOf(pid);
                int sliderL = form.PointToClient(l.PointToScreen(l.SliderPoint(0))).X, sliderS = form.PointToClient(s.PointToScreen(s.SliderPoint(0))).X;
                return l.TitleBounds.Width + ">=" + l.TitleTextWidth() + " same " + (s.TitleBounds.Width == l.TitleBounds.Width) + " aligned " + (sliderL == sliderS);
            });
            string[] n = names.Split(' ');
            string[] wv = n[0].Split(new[] { ">=" }, StringSplitOptions.None);
            Check("rows look", "a long name is shown whole, and the sliders still line up",
                int.Parse(wv[0]) >= int.Parse(wv[1]) && n[2] == "True" && n[4] == "True", names);

            IntPtr h = Ui(delegate { return StripOf(pid).Handle; });
            Point p70 = Ui(delegate { return StripOf(pid).SliderPoint(70); });
            PostMessage(h, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), LParam(p70));
            PostMessage(h, WM_LBUTTONUP, IntPtr.Zero, LParam(p70));
            bool clicked = WaitUntil(delegate { return Near(Independent.Volume(pid), 0.70f); }, 1000, out ms);
            PostKey(h, 0x27);   // VK_RIGHT
            bool right = WaitUntil(delegate { return Near(Independent.Volume(pid), 0.71f); }, 1000, out ms);
            Check("rows look", "clicking a row's slider sets that level, and Right adds 1", clicked && right, Independent.Volume(pid).ToString(CultureInfo.InvariantCulture));

            string saved = Settings.Get("look") == "rows" && File.ReadAllText(Path.Combine(MixerForm.DataDir, "settings.txt")).Contains("look=rows") ? "look=rows" : File.ReadAllText(Path.Combine(MixerForm.DataDir, "settings.txt"));
            Check("rows look", "the choice is saved", saved == "look=rows", saved);

            Size before = Ui(delegate { return form.Size; });
            string scroll = Ui(delegate
            {
                form.Height = form.MinimumSize.Height;
                bool bar = form.RowScrollBar.Visible;
                form.RowScrollBar.Value = form.RowScrollBar.Maximum - form.RowScrollBar.LargeChange + 1;
                List<ChannelStrip> s = form.Strips;
                ChannelStrip last = s[s.Count - 1];
                return bar + " " + (last.Bottom <= form.Viewport.ClientSize.Height + 1 && last.Top >= 0);
            });
            Check("rows look", "a short window scrolls down, and the last row can be reached", scroll == "True True", scroll);

            // The wheel over a row's name (its left side) scrolls the list, and so does the wheel on its slider.
            Ui(delegate { form.RowScrollBar.Value = 0; StripOf(pid).UserSetPercent(50); return 0; });
            WaitUntil(delegate { return Near(Independent.Volume(pid), 0.5f); }, 1000, out ms);
            IntPtr rowHwnd = Ui(delegate { return StripOf(pid).Handle; });
            Point left = Ui(delegate { ChannelStrip s = StripOf(pid); Rectangle t = s.TitleBounds; return s.PointToScreen(new Point(t.Left + 4, s.Height / 2)); });
            PostMessage(rowHwnd, WM_MOUSEWHEEL, new IntPtr(unchecked((int)0xFF880000)), LParam(left));   // one notch down
            int rv = Ui(delegate { return form.RowScrollBar.Value; });
            float rl = Independent.Volume(pid);
            Check("rows look", "the wheel over a row's name scrolls the list down a row and leaves its level",
                rv == ChannelStrip.RowHeight() && Near(rl, 0.5f), "scroll value " + rv + " (row " + ChannelStrip.RowHeight() + "), level " + rl.ToString(CultureInfo.InvariantCulture));
            Point onSlider = Ui(delegate { form.RowScrollBar.Value = 0; ChannelStrip s = StripOf(pid); return s.PointToScreen(s.SliderPoint(50)); });
            PostMessage(rowHwnd, WM_MOUSEWHEEL, new IntPtr(unchecked((int)0xFF880000)), LParam(onSlider));
            int rv2 = Ui(delegate { return form.RowScrollBar.Value; });
            float rl2 = Independent.Volume(pid);
            Check("rows look", "the wheel on a row's slider scrolls the list too and leaves its level", rv2 == rv && Near(rl2, 0.5f),
                "scroll value " + rv2 + ", level " + rl2.ToString(CultureInfo.InvariantCulture));
            Ui(delegate { form.RowScrollBar.Value = 0; form.Size = before; return 0; });
            SaveSnapshot("snapshot-rows.png");
        }
        finally
        {
            Ui(delegate { form.SetLook(false); return 0; });
            StopProbe("R");
            StopProbe("RL");
        }
        string back = Ui(delegate
        {
            bool cols = !form.DeviceStrip.Rows;
            foreach (ChannelStrip s in form.Strips) cols &= !s.Rows;
            return form.RowsLook + " " + cols;
        });
        string savedBack = File.ReadAllText(Path.Combine(MixerForm.DataDir, "settings.txt")).Contains("look=columns") ? "look=columns" : File.ReadAllText(Path.Combine(MixerForm.DataDir, "settings.txt"));
        Check("rows look", "switching back gives columns again, and saves that", back == "False True" && savedBack == "look=columns", back + ", " + savedBack);
    }

    static void TestScrolling()
    {
        string wide = SliderEnds();
        Check("layout", "the device's slider and the apps' sliders line up", SlidersLevel(wide), "device, first app: " + wide);
        Size before = Ui(delegate { return form.Size; });
        try
        {
            string r = Ui(delegate
            {
                form.Width = form.MinimumSize.Width;
                List<ChannelStrip> s = form.Strips;
                bool bar = form.ScrollBar.Visible;
                int h = form.Viewport.ClientSize.Height;
                bool heights = true;
                foreach (ChannelStrip c in s) heights &= c.Height == h;
                form.ScrollBar.Value = form.ScrollBar.Maximum - form.ScrollBar.LargeChange + 1;
                ChannelStrip last = s[s.Count - 1];
                bool lastVisible = last.Right <= form.Viewport.ClientSize.Width + 1 && last.Left >= 0;
                return bar + " " + heights + " " + lastVisible;
            });
            Check("scrolling", "a narrow window scrolls sideways, channels fill the height, the last one can be reached", r == "True True True", r);
            string narrow = SliderEnds();
            Check("layout", "they still line up while the scroll bar shows", SlidersLevel(narrow), "device, first app: " + narrow);
            SaveSnapshot("snapshot-narrow.png");

            // The wheel over the scroll bar, and over the app row's background, scrolls it.
            foreach (string where in new string[] { "bar", "row" })
            {
                IntPtr target = Ui(delegate { form.ScrollBar.Value = 0; return where == "bar" ? form.ScrollBar.Handle : form.Viewport.Handle; });
                Point at = Ui(delegate { Control c = where == "bar" ? (Control)form.ScrollBar : form.Viewport; return c.PointToScreen(new Point(c.Width / 2, c.Height / 2)); });
                PostMessage(target, WM_MOUSEWHEEL, new IntPtr(unchecked((int)0xFF880000)), LParam(at));   // one notch down
                int v = Ui(delegate { return form.ScrollBar.Value; });
                Check("scrolling", "one wheel notch down over the " + (where == "bar" ? "scroll bar" : "app row") + " scrolls one channel right",
                    v > 0 && v == OneChannelScroll(), "scroll value " + v + " of " + OneChannelScroll());
            }

            // Over a channel while the row scrolls: its name and its slider both scroll the row.
            int pid = StartProbe("SW", "BVM Wheel Probe", Guid.Empty);
            long ms;
            try
            {
                WaitUntil(delegate { return StripOf(pid) != null; }, 2000, out ms);
                Ui(delegate { StripOf(pid).UserSetPercent(50); form.ScrollBar.Value = 0; return 0; });
                WaitUntil(delegate { return Near(Independent.Volume(pid), 0.5f); }, 1000, out ms);
                IntPtr h = Ui(delegate { return StripOf(pid).Handle; });
                Point name = Ui(delegate { ChannelStrip s = StripOf(pid); Rectangle t = s.TitleBounds; return s.PointToScreen(new Point(t.Left + t.Width / 2, t.Top + t.Height / 2)); });
                PostMessage(h, WM_MOUSEWHEEL, new IntPtr(unchecked((int)0xFF880000)), LParam(name));
                int v = Ui(delegate { return form.ScrollBar.Value; });
                float level = Independent.Volume(pid);
                Check("scrolling", "the wheel over a channel's name scrolls the row and leaves its level",
                    v > 0 && v == OneChannelScroll() && Near(level, 0.5f), "scroll value " + v + " of " + OneChannelScroll() + ", level " + level.ToString(CultureInfo.InvariantCulture));

                Point slider = Ui(delegate { form.ScrollBar.Value = 0; ChannelStrip s = StripOf(pid); return s.PointToScreen(s.SliderPoint(50)); });
                PostMessage(h, WM_MOUSEWHEEL, new IntPtr(unchecked((int)0xFF880000)), LParam(slider));
                int v2 = Ui(delegate { return form.ScrollBar.Value; });
                float level2 = Independent.Volume(pid);
                Check("scrolling", "the wheel on its slider scrolls the row too and leaves its level",
                    v2 == v && Near(level2, 0.5f), "scroll value " + v2 + ", level " + level2.ToString(CultureInfo.InvariantCulture));
            }
            finally { StopProbe("SW"); }
        }
        finally
        {
            Ui(delegate { form.Size = before; form.ScrollBar.Value = 0; return 0; });
        }
    }

    static void TestLatency()
    {
        double[] levels = TimeOnUi(300, delegate { form.UpdateLevels(); });
        double[] sessions = TimeOnUi(100, delegate { form.Mixer.PollSessions(); });
        double[] devices = TimeOnUi(30, delegate { form.Mixer.PollDevices(); });
        double[] full = TimeOnUi(30, delegate { form.PollNow(); });
        Info("per call, avg/max ms: levels " + F(levels[0]) + "/" + F(levels[1]) + ", app list " + F(sessions[0]) + "/" + F(sessions[1]) +
             ", device list " + F(devices[0]) + "/" + F(devices[1]) + ", full refresh " + F(full[0]) + "/" + F(full[1]));
        Check("latency", "level and meter update (30 times a second) stays under 5 ms", levels[0] < 5 && levels[1] < 16, F(levels[0]) + "/" + F(levels[1]));
        Check("latency", "app list poll stays under 16 ms", sessions[0] < 16 && sessions[1] < 50, F(sessions[0]) + "/" + F(sessions[1]));
        Check("latency", "device list poll stays under 30 ms", devices[0] < 30 && devices[1] < 80, F(devices[0]) + "/" + F(devices[1]));
    }

    // The meter must not look like a second slider: it is drawn as separate segments, lit ones in
    // the meter color, unlit ones in a color of their own (not the slider track's).
    static void TestMeter()
    {
        string r = Ui(delegate
        {
            ChannelStrip s = form.DeviceStrip;
            Theme t = Theme.Current();
            s.ClearPeak();
            s.SetPeak(0.5f);   // -6 dB: 90% of the meter's -60..0 dB scale
            Rectangle m = s.MeterRect();
            int lit = 0, unlit = 0, caps = 0, capFrom = -1, litEnd = -1;
            Color litColor = s.Muted ? t.SubText : t.Meter, capColor = s.Muted ? t.Text : t.MeterCap;
            using (Bitmap b = new Bitmap(s.Width, s.Height))
            {
                s.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                int x = m.X + m.Width / 2, prev = 0;
                for (int y = m.Bottom - 1; y >= m.Top; y--)   // from the meter's start (its bottom) up
                {
                    int c = b.GetPixel(x, y).ToArgb();
                    int kind = c == litColor.ToArgb() ? 1 : c == t.MeterOff.ToArgb() ? 2 : c == capColor.ToArgb() ? 4 : 3;
                    if (kind != prev)
                    {
                        if (kind == 1) lit++;
                        else if (kind == 2) unlit++;
                        else if (kind == 4) { caps++; capFrom = y; }
                    }
                    if (kind == 1) litEnd = y;
                    prev = kind;
                }
            }
            int wantLit = s.LitSegments;
            s.ClearPeak();
            // The cap sits on the bar's top segment (drawn in the cap's color), right above the last lit one.
            bool capOnTop = caps == 1 && litEnd > capFrom;
            return lit + " " + unlit + " " + wantLit + " " + s.MeterSegments + " " + (t.MeterOff.ToArgb() != t.Track.ToArgb()) + " " + capOnTop;
        });
        string[] v = r.Split(' ');
        int litRuns = int.Parse(v[0]), unlitRuns = int.Parse(v[1]), want = int.Parse(v[2]), segments = int.Parse(v[3]);
        Check("meter", "the meter is drawn as separate segments, not as a bar like the slider track",
            segments >= 10 && litRuns == want - 1 && unlitRuns == segments - want && v[4] == "True",
            "lit " + litRuns + " of " + (want - 1) + " expected below the cap, unlit " + unlitRuns + " of " + (segments - want) + ", " + segments + " segments, own unlit color " + v[4]);
        Check("meter", "a peak cap in a color of its own sits on top of the bar", v[5] == "True", "cap on top " + v[5]);
        TestMeterEdges();
        TestPeakCap();
        TestLoopbackFilter();
    }

    // A meter update repaints only MeterRect, so nothing of the meter may be drawn outside it: an
    // anti-aliased edge half a pixel out was left behind in green when its segment went dark.
    // Checked in both looks on a full meter: the pixel row (or column) just outside each long side
    // of the meter must be the same as the background two pixels further out.
    static void TestMeterEdges()
    {
        string r = Ui(delegate
        {
            List<string> bad = new List<string>();
            foreach (bool rowLook in new bool[] { false, true })
                using (ChannelStrip s = new ChannelStrip(Theme.Current()))
                {
                    s.Rows = rowLook;
                    s.Size = rowLook ? new Size(form.DeviceStrip.Width * 4, ChannelStrip.RowHeight()) : form.DeviceStrip.Size;
                    s.SetPeak(1f);
                    Rectangle m = s.MeterRect();
                    using (Bitmap b = new Bitmap(s.Width, s.Height))
                    {
                        s.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                        int along = rowLook ? m.Width : m.Height;
                        Point thumb = s.SliderPoint(s.Percent);   // the slider's thumb reaches past the meter's edge
                        int thumbAt = rowLook ? thumb.X - m.X : thumb.Y - m.Y, skip = 30 * form.DeviceDpi / 96;
                        for (int i = 0; i < along; i++)
                        {
                            if (Math.Abs(i - thumbAt) < skip) continue;
                            Point[] pairs = rowLook
                                ? new Point[] { new Point(m.X + i, m.Y - 1), new Point(m.X + i, m.Y - 3), new Point(m.X + i, m.Bottom), new Point(m.X + i, m.Bottom + 2) }
                                : new Point[] { new Point(m.X - 1, m.Y + i), new Point(m.X - 3, m.Y + i), new Point(m.Right, m.Y + i), new Point(m.Right + 2, m.Y + i) };
                            for (int k = 0; k < 4; k += 2)
                                if (b.GetPixel(pairs[k].X, pairs[k].Y) != b.GetPixel(pairs[k + 1].X, pairs[k + 1].Y))
                                {
                                    bad.Add((rowLook ? "rows" : "columns") + " at " + pairs[k].X + "," + pairs[k].Y);
                                    break;
                                }
                            if (bad.Count > 0 && bad[bad.Count - 1].StartsWith(rowLook ? "rows" : "columns")) break;
                        }
                    }
                }
            return bad.Count == 0 ? "clean" : string.Join("; ", bad.ToArray());
        });
        Check("meter", "nothing of the meter is drawn outside the area a meter update repaints, in either look", r == "clean", r);
    }

    // How far one wheel notch scrolls the row from its start: one channel, unless the row ends sooner
    // (how far it can scroll depends on how many real apps are playing).
    static int OneChannelScroll()
    {
        return Ui(delegate { return Math.Min(form.Strips[0].Width, form.ScrollBar.Maximum - form.ScrollBar.LargeChange + 1); });
    }

    // The bar and peak cap's movement, tick by tick (33 ms ticks), on a strip of its own so the
    // real device's meter does not move it (fast ~73 dB/s bar fall, 500 ms cap hold + 30 dB/s cap fall).
    static void TestPeakCap()
    {
        string r = Ui(delegate
        {
            using (ChannelStrip s = new ChannelStrip(Theme.Current()))
            {
                s.Size = form.DeviceStrip.Size;
                s.SetPeak(0.5f);
                float top = s.CapPeak;
                int ticks = 0, capFellAt = -1, barFellAt = -1, barEmptyAt = -1;
                while (s.CapPeak > 0f && ticks < 1000)
                {
                    s.SetPeak(0f); ticks++;
                    if (capFellAt < 0 && s.CapPeak < top) capFellAt = ticks;
                    if (barFellAt < 0 && s.ShownPeak < top) barFellAt = ticks;
                    if (barEmptyAt < 0 && s.ShownPeak == 0f) barEmptyAt = ticks;
                }
                s.SetPeak(0.25f);
                float low = s.CapPeak;
                s.SetPeak(1f);
                float high = s.CapPeak;
                return string.Format(CultureInfo.InvariantCulture, "{0} {1} {2} {3} {4:0.000} {5:0.000} {6:0.000}", capFellAt, barFellAt, barEmptyAt, ticks, low, high, top);
            }
        });
        string[] v = r.Split(' ');
        int capFell = int.Parse(v[0]);
        int barFell = int.Parse(v[1]);
        int barEmpty = int.Parse(v[2]);
        int capEmpty = int.Parse(v[3]);
        Check("meter", "the bar falls quickly right away at ~73 dB/s (empties from -6 dB in ~0.76 s)",
            barFell == 1 && barEmpty * MixerForm.TickMs >= 650 && barEmpty * MixerForm.TickMs <= 900,
            "fell at tick " + barFell + ", empty after " + barEmpty * MixerForm.TickMs + " ms");
        Check("meter", "the peak cap holds for 500 ms before falling",
            capFell > 0 && capFell * MixerForm.TickMs >= ChannelStrip.CapHoldMs && (capFell - 1) * MixerForm.TickMs < ChannelStrip.CapHoldMs,
            capFell < 0 ? "never fell" : "fell after " + capFell * MixerForm.TickMs + " ms");
        Check("meter", "and falls smoothly at ~30 dB/s, reaching the bottom in ~2.3 s from -6 dB",
            Near(float.Parse(v[6], CultureInfo.InvariantCulture), 0.9f) && capEmpty * MixerForm.TickMs >= 2100 && capEmpty * MixerForm.TickMs <= 2600,
            "peak " + v[6] + ", empty after " + capEmpty * MixerForm.TickMs + " ms");
        Check("meter", "a new peak lifts it at once", float.Parse(v[4], CultureInfo.InvariantCulture) > 0.7f && v[5] == "1.000", "after -12 dB " + v[4] + ", after 0 dB " + v[5]);
    }

    // LoopbackFilter: Discord (voice) / loopback capture sessions mirror the endpoint peak in
    // Windows Core Audio; suppress the mirrored peak when other apps explain it, while keeping
    // real voice activity intact.
    static void TestLoopbackFilter()
    {
        LoopbackFilter f = new LoopbackFilter();
        // 1. Background music at 100% + silent Discord voice mirroring ep=0.40 -> Discord suppressed, music kept.
        float[] r1 = f.Filter("dev1", 0.40f, 0.40f, 1f, new LoopbackFilter.Sample[] {
            new LoopbackFilter.Sample { Key = "fb", Voice = false, Peak = 0.40f, Level = 1f },
            new LoopbackFilter.Sample { Key = "dv", Voice = true, Peak = 0.40f, Level = 1f }
        });
        // 2. Locked device (gain=0.5) or app at 50%: music pre-fader 0.40, ep=0.20, Discord loopback=0.20 -> Discord suppressed.
        float[] r2 = f.Filter("dev1", 0.20f, 0.20f, 0.5f, new LoopbackFilter.Sample[] {
            new LoopbackFilter.Sample { Key = "fb", Voice = false, Peak = 0.40f, Level = 1f },
            new LoopbackFilter.Sample { Key = "dv", Voice = true, Peak = 0.20f, Level = 1f }
        });
        // 3. Engine boundary tick: Discord holds a 10ms-stale peak (0.37) while ep moved to 0.30 -> still suppressed (1-tick debounce).
        float[] r3 = f.Filter("dev1", 0.30f, 0.30f, 0.5f, new LoopbackFilter.Sample[] {
            new LoopbackFilter.Sample { Key = "fb", Voice = false, Peak = 0.60f, Level = 1f },
            new LoopbackFilter.Sample { Key = "dv", Voice = true, Peak = 0.37f, Level = 1f }
        });
        // 4. Music silent, someone talking in Discord voice (0.30) -> NOT suppressed (immediate).
        f.Reset("dev1");
        float[] r4 = f.Filter("dev1", 0.30f, 0.30f, 1f, new LoopbackFilter.Sample[] {
            new LoopbackFilter.Sample { Key = "fb", Voice = false, Peak = 0f, Level = 1f },
            new LoopbackFilter.Sample { Key = "dv", Voice = true, Peak = 0.30f, Level = 1f }
        });
        // 5. Quiet music (0.10) + louder Discord voice (ep=0.35) for 2 ticks -> NOT suppressed.
        f.Filter("dev1", 0.35f, 0.35f, 1f, new LoopbackFilter.Sample[] {
            new LoopbackFilter.Sample { Key = "fb", Voice = false, Peak = 0.10f, Level = 1f },
            new LoopbackFilter.Sample { Key = "dv", Voice = true, Peak = 0.35f, Level = 1f }
        });
        float[] r5 = f.Filter("dev1", 0.35f, 0.35f, 1f, new LoopbackFilter.Sample[] {
            new LoopbackFilter.Sample { Key = "fb", Voice = false, Peak = 0.10f, Level = 1f },
            new LoopbackFilter.Sample { Key = "dv", Voice = true, Peak = 0.35f, Level = 1f }
        });
        // 6. Non-voice loopback recorder (e.g. ShadowPlay) learned after 3 ticks mirroring ep, then stays suppressed at 100%.
        f.Reset("dev1");
        float[] r6 = null;
        for (int t = 0; t < 3; t++)
            r6 = f.Filter("dev1", 0.20f, 0.20f, 1f, new LoopbackFilter.Sample[] {
                new LoopbackFilter.Sample { Key = "fb", Voice = false, Peak = 0.40f, Level = 0.5f },
                new LoopbackFilter.Sample { Key = "sp", Voice = false, Peak = 0.20f, Level = 1f }
            });
        float[] r6b = f.Filter("dev1", 0.40f, 0.40f, 1f, new LoopbackFilter.Sample[] {
            new LoopbackFilter.Sample { Key = "fb", Voice = false, Peak = 0.40f, Level = 1f },
            new LoopbackFilter.Sample { Key = "sp", Voice = false, Peak = 0.40f, Level = 1f }
        });
        bool ok = Near(r1[0], 0.40f) && r1[1] == 0f
            && Near(r2[0], 0.40f) && r2[1] == 0f
            && Near(r3[0], 0.60f) && r3[1] == 0f
            && r4[0] == 0f && Near(r4[1], 0.30f)
            && Near(r5[0], 0.10f) && Near(r5[1], 0.35f)
            && Near(r6[0], 0.40f) && r6[1] == 0f
            && Near(r6b[0], 0.40f) && r6b[1] == 0f;
        Check("meter", "loopback-capture sessions (Discord voice, recorders) do not mirror background audio while real voice still shows", ok,
            string.Format(CultureInfo.InvariantCulture, "r1={0:0.00}/{1:0.00} r2={2:0.00}/{3:0.00} r3={4:0.00}/{5:0.00} r4={6:0.00}/{7:0.00} r5={8:0.00}/{9:0.00} r6={10:0.00}/{11:0.00} r6b={12:0.00}/{13:0.00}",
                r1[0], r1[1], r2[0], r2[1], r3[0], r3[1], r4[0], r4[1], r5[0], r5[1], r6[0], r6[1], r6b[0], r6b[1]));
    }

    // Real sound: a quiet tone (-30 dBFS) on the device the user named, never another one. The
    // app's meter must read it at its level, the device's meter must move, and both must fall back
    // to empty when the tone stops. How the app's own level and mute affect its meter is recorded.
    static void TestSound()
    {
        if (soundDevice == null) { Info("no sound device given (run_tests.ps1 -SoundDevice); the meter test with real sound is skipped"); return; }
        DeviceInfo target = Ui(delegate
        {
            foreach (DeviceInfo d in form.Mixer.Devices) if (d.Name.IndexOf(soundDevice, StringComparison.OrdinalIgnoreCase) >= 0) return d;
            return null;
        });
        if (target == null) { Info("no output device named like '" + soundDevice + "'; the meter test with real sound is skipped"); return; }
        string shownBefore = Ui(delegate { return form.Mixer.Device != null ? form.Mixer.Device.Id : ""; });
        bool followBefore = Ui(delegate { return form.Mixer.FollowDefault; });
        if (shownBefore != target.Id) Ui(delegate { form.PickDevice(target.Id); return 0; });
        const float amp = 0.0316f;   // -30 dBFS
        int pid = -1;
        try
        {
            pid = StartTone("S", target.Id, amp, 30);
            long ms;
            WaitUntil(delegate { return StripOf(pid) != null; }, 2000, out ms);
            Ui(delegate { StripOf(pid).UserSetPercent(100); return 0; });   // Windows may start it at a level it remembers
            Thread.Sleep(400);   // a few meter periods of steady tone
            float peak = MaxOver(500, delegate { AppGroup g = GroupOf(pid); return g != null ? g.Peak : 0f; });
            float master = MaxOver(300, delegate { return form.Mixer.MasterPeak; });
            string drawn = Ui(delegate { ChannelStrip s = StripOf(pid); return s != null ? s.LitSegments + "/" + s.MeterSegments : "none"; });
            double db = 20 * Math.Log10(Math.Max(peak, 1e-6f));
            Check("sound", "the app's meter reads a -30 dBFS tone at -30 dB (within 2 dB)", Math.Abs(db + 30) <= 2,
                F(db) + " dB, drawn " + drawn + " segments lit, played on " + target.Name);
            int want = Ui(delegate { ChannelStrip s = StripOf(pid); return s != null ? (int)Math.Round(s.MeterSegments * (1 - db / -60.0)) : -1; });
            int lit = Ui(delegate { ChannelStrip s = StripOf(pid); return s != null ? s.LitSegments : -2; });
            Check("sound", "its meter lights the segments for that level", Math.Abs(lit - want) <= 1, lit + " lit, " + want + " expected");
            Check("sound", "the device's meter moves with it", master >= amp / 4, F(20 * Math.Log10(Math.Max(master, 1e-6f))) + " dB");

            // The app's meter shows its audio regardless of its own slider (pre-fader).
            Ui(delegate { StripOf(pid).UserSetPercent(50); return 0; });
            Thread.Sleep(300);
            float half = MaxOver(400, delegate { AppGroup g = GroupOf(pid); return g != null ? g.Peak : 0f; });
            float shownHalf = MaxOver(400, delegate { ChannelStrip s = StripOf(pid); return s != null ? s.ShownPeak : 0f; });
            double shownDb = -60.0 * (1 - shownHalf);   // the meter's scale: 0 = -60 dB, 1 = 0 dB
            Check("sound", "at level 50 the app's meter still shows -30 dB (within 2 dB)", Math.Abs(shownDb + 30) <= 2, F(shownDb) + " dB");
            Ui(delegate { StripOf(pid).UserToggleMute(); return 0; });
            Thread.Sleep(300);
            float muted = MaxOver(400, delegate { AppGroup g = GroupOf(pid); return g != null ? g.Peak : 0f; });
            Ui(delegate { ChannelStrip s = StripOf(pid); s.UserToggleMute(); s.UserSetPercent(100); return 0; });
            Info("Windows' own meter for the app at level 100: " + F(db) + " dB; at level 50: " + F(20 * Math.Log10(Math.Max(half, 1e-6f))) +
                 " dB; muted: " + F(20 * Math.Log10(Math.Max(muted, 1e-6f))) + " dB; device meter " + F(20 * Math.Log10(Math.Max(master, 1e-6f))) + " dB");

            StopProbe("S");
            bool empty = WaitUntil(delegate { return Ui(delegate { ChannelStrip s = StripOf(pid); return s == null || s.ShownPeak == 0f; }); }, 2000, out ms);
            Check("sound", "the meter falls back to empty after the sound stops", empty, ms + " ms");
        }
        finally
        {
            if (pid > 0) StopProbe("S");
            if (shownBefore != target.Id && shownBefore.Length > 0) Ui(delegate { form.PickDevice(shownBefore); return 0; });
            if (followBefore) Ui(delegate { form.PickDevice(form.Mixer.DefaultId); return 0; });
        }
    }

    // The mixer's own volume for a device Windows cannot set. Never on a real locked device (the
    // one being listened on): another device is treated as locked (Mixer.ForceLocked), and every
    // session's channel volumes there are recorded first and put back after.
    static void TestDeviceGain()
    {
        string def = Ui(delegate { return form.Mixer.DefaultId; });
        string x = null;
        int fewest = int.MaxValue;
        foreach (DeviceInfo d in Ui(delegate { return new List<DeviceInfo>(form.Mixer.Devices); }))
        {
            float min, max;
            Independent.Range(d.Id, out min, out max);
            if (d.Id == def || max - min < 0.01f) continue;   // not the default, not a really locked one
            int n = Independent.SessionStates(d.Id).Count;
            if (n < fewest) { fewest = n; x = d.Id; }
        }
        if (x == null) { Info("no second device that can be changed; the device gain test is skipped"); return; }
        Dictionary<string, Independent.SessionState> saved = Independent.SessionStates(x);
        float endpointBefore; bool endpointMute;
        Independent.Master(x, out endpointBefore, out endpointMute);
        try
        {
            Mixer.ForceLocked = x;
            Ui(delegate { form.PickDevice(x); return 0; });
            int g = StartTone("G", x, 0f, 60);   // silent: writes zeros
            long ms;
            WaitUntil(delegate { return StripOf(g) != null; }, 2000, out ms);
            float masterBefore = Independent.SessionStates(x).Count > 0 ? StateOf(x, g).Master : -1;
            string shown = Ui(delegate { return form.DeviceStrip.Percent + " " + form.DeviceStrip.LevelLocked; });
            GuardLocked(x);
            Ui(delegate { form.DeviceStrip.UserSetPercent(50); return 0; });
            Independent.SessionState after = StateOf(x, g);
            float endpointAfter; bool m2;
            Independent.Master(x, out endpointAfter, out m2);
            string ok = Ui(delegate { return form.DeviceStrip.Percent + " " + StripOf(g).Percent; });
            Check("device gain", "a device Windows cannot set gets the mixer's own volume: at 50 its apps' channel volumes are 0.5, their own levels and the device's Windows level stay",
                shown == "100 False" && after != null && Array.TrueForAll(after.Channels, delegate(float v) { return Math.Abs(v - 0.5f) < 0.001f; }) &&
                Math.Abs(after.Master - masterBefore) < 0.001f && Math.Abs(endpointAfter - endpointBefore) < 0.001f && ok.StartsWith("50 "),
                "before " + shown + "; channels " + (after != null ? string.Join("/", Array.ConvertAll(after.Channels, delegate(float v) { return v.ToString("0.00", CultureInfo.InvariantCulture); })) : "none") +
                ", app level " + masterBefore + " -> " + (after != null ? after.Master : -1) + ", device " + endpointBefore + " -> " + endpointAfter + ", device/app shown " + ok);

            int g2 = StartTone("G2", x, 0f, 60);
            Stopwatch sw = Stopwatch.StartNew();
            bool quick = WaitUntil(delegate { float[] c = Independent.Channels(x, g2); return c != null && Math.Abs(c[0] - 0.5f) < 0.001f; }, 2000, out ms);
            Check("device gain", "a new app on it gets that volume at once, within " + ReactionBudgetMs + " ms of being ready", quick && ms <= ReactionBudgetMs, ms + " ms");

            string stored = Settings.Get("gain." + x);
            Check("device gain", "the volume is saved", stored == "0.50", stored ?? "(none)");
            StopProbe("G");
            StopProbe("G2");

            if (soundDevice != null) GainWithSound();
        }
        finally
        {
            // Straight to the mixer's own volume: a device slider would set a Windows device level
            // if the device shown were not the one treated as locked.
            Ui(delegate { form.Mixer.Gains.Set(x, 1f); return 0; });
            Mixer.ForceLocked = null;
            Ui(delegate { form.PickDevice(def); form.Mixer.PollDevices(); return 0; });
            Independent.RestoreChannels(x, saved);
            string off = ChannelsOff(x, saved);
            Check("device gain", "every session's channel volumes on that device are back as they were", off.Length == 0, off);
        }
    }

    // On the sound device treated as locked: a -30 dBFS tone reads -30 dB on the device meter at
    // 100 and -36 dB at 50; the app's number and its meter stay.
    static void GainWithSound()
    {
        DeviceInfo target = Ui(delegate
        {
            foreach (DeviceInfo d in form.Mixer.Devices) if (d.Name.IndexOf(soundDevice, StringComparison.OrdinalIgnoreCase) >= 0) return d;
            return null;
        });
        if (target == null) { Info("no output device named like '" + soundDevice + "'; the device gain sound check is skipped"); return; }
        Dictionary<string, Independent.SessionState> saved = Independent.SessionStates(target.Id);
        try
        {
            Mixer.ForceLocked = target.Id;
            Ui(delegate { form.PickDevice(target.Id); form.Mixer.Gains.Set(target.Id, 1f); return 0; });
            int pid = StartTone("GS", target.Id, 0.0316f, 30);
            long ms;
            WaitUntil(delegate { return StripOf(pid) != null; }, 2000, out ms);
            Ui(delegate { StripOf(pid).UserSetPercent(100); return 0; });
            Thread.Sleep(400);
            float full = MaxOver(400, delegate { return form.Mixer.MasterPeak; });
            GuardLocked(target.Id);
            Ui(delegate { form.DeviceStrip.UserSetPercent(50); return 0; });
            Thread.Sleep(400);
            float half = MaxOver(400, delegate { return form.Mixer.MasterPeak; });
            float shownDev = MaxOver(300, delegate { return form.DeviceStrip.ShownPeak; });
            float app = MaxOver(300, delegate { ChannelStrip s = StripOf(pid); return s != null ? s.ShownPeak : 0f; });
            int appPct = Ui(delegate { return StripOf(pid).Percent; });
            double dFull = 20 * Math.Log10(Math.Max(full, 1e-6f)), dHalf = 20 * Math.Log10(Math.Max(half, 1e-6f));
            double dShownDev = -60.0 * (1 - shownDev), dApp = -60.0 * (1 - app);
            Check("device gain", "with sound: Windows' output drops 6 dB at 50 (-30 to -36 dB), while both device and app meters keep -30 dB",
                Math.Abs(dFull + 30) <= 2 && Math.Abs(dHalf + 36) <= 2 && Math.Abs(dShownDev + 30) <= 2 && appPct == 100 && Math.Abs(dApp + 30) <= 2,
                "output " + F(dFull) + " -> " + F(dHalf) + " dB, device meter " + F(dShownDev) + " dB, app " + appPct + " at " + F(dApp) + " dB, on " + target.Name);
            StopProbe("GS");
        }
        finally
        {
            Ui(delegate { form.Mixer.Gains.Set(target.Id, 1f); return 0; });
            Mixer.ForceLocked = null;
            Independent.RestoreChannels(target.Id, saved);
            string off = ChannelsOff(target.Id, saved);
            Check("device gain", "every session's channel volumes on the sound device are back as they were", off.Length == 0, off);
        }
    }

    // The device slider is about to move: it must be the mixer's own volume of this device, never
    // a Windows device level.
    static void GuardLocked(string id)
    {
        string state = Ui(delegate { return form.Mixer.Device != null && form.Mixer.Device.Id == id && form.Mixer.MasterLocked ? "ok" : "not"; });
        if (state != "ok") throw new Exception("device " + id + " is not shown as locked; its slider is not moved");
    }

    // Sessions still on the device whose channel volumes differ from what was recorded; "" when none.
    static string ChannelsOff(string deviceId, Dictionary<string, Independent.SessionState> saved)
    {
        List<string> off = new List<string>();
        foreach (KeyValuePair<string, Independent.SessionState> kv in Independent.SessionStates(deviceId))
        {
            Independent.SessionState was;
            if (!saved.TryGetValue(kv.Key, out was) || was.Channels.Length != kv.Value.Channels.Length) continue;
            for (int i = 0; i < was.Channels.Length; i++)
                if (Math.Abs(was.Channels[i] - kv.Value.Channels[i]) > 0.0005f) { off.Add("pid " + kv.Value.Pid); break; }
        }
        return string.Join(", ", off.ToArray());
    }

    static Independent.SessionState StateOf(string deviceId, int pid)
    {
        foreach (Independent.SessionState s in Independent.SessionStates(deviceId).Values) if (s.Pid == pid) return s;
        return null;
    }

    static float MaxOver(int ms, Func<float> read)
    {
        float max = 0f;
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < ms)
        {
            float v = Ui(read);
            if (v > max) max = v;
            Thread.Sleep(10);
        }
        return max;
    }

    static int StartTone(string tag, string deviceId, float amplitude, int seconds)
    {
        string dir = Path.Combine(outDir, "probes");
        Directory.CreateDirectory(dir);
        foreach (string f in new string[] { tag + ".ready", tag + ".stop" })
            if (File.Exists(Path.Combine(dir, f))) File.Delete(Path.Combine(dir, f));
        string probe = Path.Combine(binDir, "MixerProbe.exe");
        string args = string.Format(CultureInfo.InvariantCulture, "detach \"{0}\" tone \"{1}\" {2} \"{3}\" {4} {5}", probe, dir, tag, deviceId, amplitude, seconds);
        ProcessStartInfo psi = new ProcessStartInfo(probe, args);
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        using (Process p = Process.Start(psi)) p.WaitForExit();
        probeTags.Add(tag);
        return WaitReady(tag);
    }

    // Right-click menus. The command a menu item would run is recorded, never run, so no dialog
    // opens; run_tests.ps1 opens the real Properties dialog on its hidden desktop.
    static void TestMenus()
    {
        List<string> opened = new List<string>();
        Action<string> real = MixerForm.OpenControlPanel;
        MixerForm.OpenControlPanel = delegate(string a) { lock (opened) opened.Add(a); };
        try
        {
            string shown = Ui(delegate { return form.Mixer.Device.Id; });
            string other = Ui(delegate
            {
                foreach (DeviceTile t in form.DeviceTiles) if (t.DeviceId != shown) return t.DeviceId;
                return shown;
            });
            string got = Ui(delegate
            {
                MenuItemOf(form.DeviceStrip.ContextMenuStrip, "Properties").PerformClick();
                foreach (DeviceTile t in form.DeviceTiles)
                    if (t.DeviceId == other) MenuItemOf(t.ContextMenuStrip, "Properties").PerformClick();
                MenuItemOf(form.DeviceStrip.ContextMenuStrip, "Sound control panel").PerformClick();
                ChannelStrip sys = form.StripFor(Mixer.SystemKey);
                MenuItemOf(sys.ContextMenuStrip, "Windows sounds").PerformClick();
                return string.Join(" | ", opened.ToArray());
            });
            string want = string.Join(" | ", new string[] { MixerForm.DevicePropertiesArgs(shown), MixerForm.DevicePropertiesArgs(other), "mmsys.cpl", "mmsys.cpl,,sounds" });
            Check("menus", "right-click menus open the device's Properties (on the channel and on each tile), the Sound control panel, and Windows sounds",
                got == want, got);
            bool appMenus = Ui(delegate
            {
                foreach (ChannelStrip s in form.Strips)
                    if (s.ContextMenuStrip == null || MenuItemOf(s.ContextMenuStrip, "Rename") == null) return false;
                return true;
            });
            Check("menus", "every app channel has a menu with Rename", appMenus, "");
            File.WriteAllText(Path.Combine(outDir, "device-id.txt"), shown);   // for run_tests.ps1's real dialog check
        }
        finally { MixerForm.OpenControlPanel = real; }
    }

    // Renaming a channel from its menu: the box, Enter, Esc, the name kept for the app's next
    // process, "Use original name", and a name kept per role.
    static void TestRename()
    {
        int a = StartProbe("N", "BVM Rename Probe", Guid.Empty);
        long ms;
        WaitUntil(delegate { return StripOf(a) != null; }, 2000, out ms);
        Ui(delegate { MenuItemOf(StripOf(a).ContextMenuStrip, "Rename").PerformClick(); return 0; });
        string box = Ui(delegate { return form.RenameBox != null ? form.RenameBox.Text : "(no box)"; });
        SaveSnapshot("snapshot-rename.png");
        IntPtr h = Ui(delegate { form.RenameBox.Text = "My Probe"; return form.RenameBox.Handle; });
        PostKey(h, 0x0D);   // Enter
        bool renamed = WaitUntil(delegate { return Ui(delegate { return StripOf(a).Title; }) == "My Probe"; }, 1000, out ms);
        string saved = Settings.Get("name.BVM Rename Probe|");
        string original = Ui(delegate { return MenuItemOf(StripOf(a).ContextMenuStrip, "Use original name").Enabled + " " + (GroupOf(a).Detail.Contains("renamed from BVM Rename Probe")); });
        Check("rename", "Rename opens a box with the name; Enter keeps the new one, and it is saved",
            box == "BVM Rename Probe" && renamed && saved == "My Probe" && original == "True True", box + " -> " + Ui(delegate { return StripOf(a).Title; }) + ", saved '" + saved + "', original item/tooltip " + original);

        StopProbe("N");
        WaitUntil(delegate { return StripOf(a) == null; }, 3000, out ms);
        int b = StartProbe("N2", "BVM Rename Probe", Guid.Empty);
        bool kept = WaitUntil(delegate { ChannelStrip s = StripOf(b); return s != null && Ui(delegate { return s.Title; }) == "My Probe"; }, 2000, out ms);
        Check("rename", "the name stays for the app's next process", kept, Ui(delegate { ChannelStrip s = StripOf(b); return s != null ? s.Title : "(none)"; }));

        Ui(delegate { MenuItemOf(StripOf(b).ContextMenuStrip, "Rename").PerformClick(); form.RenameBox.Text = "Not kept"; return 0; });
        h = Ui(delegate { return form.RenameBox.Handle; });
        PostKey(h, VK_ESCAPE);
        bool closed = WaitUntil(delegate { return Ui(delegate { return form.RenameBox == null; }); }, 1000, out ms);
        string after = Ui(delegate { return StripOf(b).Title + " " + form.Visible; });
        Check("rename", "Esc cancels the box (and does not hide the window)", closed && after == "My Probe True", after);

        Ui(delegate { MenuItemOf(StripOf(b).ContextMenuStrip, "Use original name").PerformClick(); return 0; });
        string back = Ui(delegate { return StripOf(b).Title; });
        Check("rename", "Use original name brings the original back and forgets the name", back == "BVM Rename Probe" && Settings.Get("name.BVM Rename Probe|") == null, back);
        StopProbe("N2");

        // One of two same-named channels: the name belongs to its role only.
        int sounds = StartProbe("NS", "BVM Role Rename", Guid.Empty, Guid.Empty, null, "--utility-sub-type=audio.mojom.AudioService");
        int plain = StartProbe("NP", "BVM Role Rename", Guid.Empty, Guid.Empty);
        WaitUntil(delegate { return StripOf(sounds) != null && StripOf(plain) != null; }, 2000, out ms);
        Ui(delegate { form.RenameChannel(StripOf(sounds), "Probe sounds"); return 0; });
        string both = Ui(delegate { return StripOf(sounds).Title + " | " + StripOf(plain).Title; });
        Check("rename", "renaming one of two same-named channels names that one only (kept by its role)",
            both == "Probe sounds | BVM Role Rename" && Settings.Get("name.BVM Role Rename|sounds") == "Probe sounds", both);
        Ui(delegate { form.RenameChannel(StripOf(sounds), null); return 0; });
        StopProbe("NS");
        StopProbe("NP");
    }

    // The tag button: there while a channel has a name you gave it; it shows the original names
    // until pressed again, and renames nothing.
    // Claude's case: claude-chime gives one of Claude's sessions its GUID every second, and Claude
    // gives the session a GUID of its own again in between. The session stays on the shared
    // slider, and leaves only once it keeps a GUID of its own for Mixer.LeaveAfterMs.
    static void TestGroupingSettles()
    {
        Guid shared = Guid.NewGuid();
        int a = StartProbe("GA", "BVM Group Probe A", shared);
        int b = StartProbe("GB", "BVM Group Probe B", Guid.NewGuid());
        int old = Mixer.LeaveAfterMs;
        try
        {
            long ms;
            WaitUntil(delegate { return StripOf(a) != null && StripOf(b) != null; }, 2000, out ms);
            string dev = Ui(delegate { return form.Mixer.Device.Id; });
            Func<bool> together = delegate { return Ui(delegate { form.PollNow(); return GroupOf(a) != null && GroupOf(a) == GroupOf(b); }); };
            bool apart = !together();
            bool set = Independent.SetGrouping(dev, b, shared);
            bool joined = WaitUntil(together, 1000, out ms);
            Check("grouping", "a session given another's GUID joins its channel at once", apart && set && joined,
                "apart " + apart + ", set " + set + ", joined " + joined + " in " + ms + " ms");

            bool stayed = true;
            for (int i = 0; i < 8 && stayed; i++)
            {
                Independent.SetGrouping(dev, b, i % 2 == 0 ? Guid.NewGuid() : shared);
                Thread.Sleep(250);
                stayed = together();
            }
            Check("grouping", "flipping between a GUID of its own and the shared one, it stays on the shared channel", stayed, "");

            Mixer.LeaveAfterMs = 1000;
            Independent.SetGrouping(dev, b, Guid.NewGuid());
            bool still = together();
            Stopwatch sw = Stopwatch.StartNew();
            bool left = WaitUntil(delegate { return !together(); }, 3000, out ms);
            Check("grouping", "keeping a GUID of its own, it gets its own channel after a while (1 s here)",
                still && left && sw.ElapsedMilliseconds >= 900, "still together at first " + still + ", apart after " + sw.ElapsedMilliseconds + " ms");
        }
        finally
        {
            Mixer.LeaveAfterMs = old;
            StopProbe("GA");
            StopProbe("GB");
        }
    }

    // While the window is open, rows stay put when channels come and go.
    static void TestRowsStay()
    {
        string savedOrder = Settings.Get("order");
        try
        {
            int a = StartProbe("SA", "BVM Stay A", Guid.Empty);
            int b = StartProbe("SB", "BVM Stay B", Guid.Empty);
            int c = StartProbe("SC", "BVM Stay C", Guid.Empty);
            long ms;
            WaitUntil(delegate { return StripOf(a) != null && StripOf(b) != null && StripOf(c) != null; }, 2000, out ms);
            Ui(delegate { form.ArrangeRows(); return 0; });
            ChannelStrip sa = StripOf(a), sb = StripOf(b), sc = StripOf(c);
            Func<string> places = delegate
            {
                return Ui(delegate { return form.Location + " " + sa.Location + " " + sb.Location + " " + sc.Location; });
            };
            string before = places();

            // The tooltip: there over the name, gone while the pointer is on the slider, back after.
            string tipSteps = Ui(delegate
            {
                Rectangle t = sa.TitleBounds;
                Point name = new Point(t.X + t.Width / 2, t.Y + t.Height / 2);
                sa.PointerAt(name);
                string overName = form.TipShownFor(sa);
                sa.PointerAt(sa.SliderPoint(50));
                string overSlider = form.TipShownFor(sa);
                sa.PointerAt(name);
                string again = form.TipShownFor(sa);
                sa.PointerAt(new Point(-1, -1));
                return (overName.Length > 0) + " " + (overSlider ?? "").Length + " " + (again == overName);
            });
            Check("tooltip", "a channel's tooltip shows over its name, not while the pointer is on its slider", tipSteps == "True 0 True", "name/slider length/back " + tipSteps);

            StopProbe("SB");
            bool greyed = WaitUntil(delegate { return Ui(delegate { return form.Ended(sb) && !sb.IsDisposed && sb.NotPlaying && sb.Enabled; }); }, 3000, out ms);
            string after = places();
            Check("rows stay", "an app that ends keeps its row, greyed (its slider still works), and no row moves", greyed && after == before,
                "greyed " + greyed + " | " + before + " -> " + after);

            int b2 = StartProbe("SB", "BVM Stay B", Guid.Empty);
            bool back = WaitUntil(delegate { return Ui(delegate { return StripOf(b2) == sb && sb.Enabled && !form.Ended(sb); }); }, 3000, out ms);
            after = places();
            Check("rows stay", "coming back, it takes its row again", back && after == before, "back " + back + " | " + before + " -> " + after);

            // Saved first, but new while the window is open: it goes at the end.
            Settings.Set("order", "BVM Stay D" + (savedOrder != null ? "\t" + savedOrder : ""));
            int d = StartProbe("SD", "BVM Stay D", Guid.Empty);
            WaitUntil(delegate { return StripOf(d) != null; }, 3000, out ms);
            string end = Ui(delegate
            {
                List<ChannelStrip> rows = form.Strips;
                return (rows.IndexOf(StripOf(d)) == rows.Count - 1) + "";
            });
            after = places();
            Check("rows stay", "a new app goes at the end, whatever its saved place, and nothing else moves, the window neither",
                end == "True" && after == before, "last " + end + " | " + before + " -> " + after);

            // Closed to the tray and opened again: the saved order, and no greyed rows.
            StopProbe("SC");
            WaitUntil(delegate { return Ui(delegate { return form.Ended(sc); }); }, 3000, out ms);
            string reopened = Ui(delegate
            {
                form.CloseToTray();
                form.TrayClicked(false);
                List<ChannelStrip> rows = form.Strips;
                bool anyEnded = rows.Exists(delegate(ChannelStrip x) { return form.Ended(x); });
                return (rows.IndexOf(StripOf(d)) < rows.IndexOf(sa)) + " " + anyEnded + " " + sc.IsDisposed;
            });
            Check("rows stay", "opened again, every channel takes its saved place and the greyed rows go", reopened == "True False True", reopened);
        }
        finally
        {
            if (savedOrder == null) Settings.Remove("order"); else Settings.Set("order", savedOrder);
            foreach (string t in new string[] { "SA", "SB", "SC", "SD" }) StopProbe(t);
        }
    }

    // Levels for apps that aren't playing (AppLevels): set on a greyed row or on the bell button's
    // rows, given to the app each time it starts playing, also while the window is in the tray.
    static void TestAppLevels()
    {
        const string name = "BVM Level Probe";
        string key = null;
        long ms;
        try
        {
            Ui(delegate { form.SetShowResting(false); return 0; });
            int p = StartProbe("LV", name, Guid.Empty);
            WaitUntil(delegate { return StripOf(p) != null; }, 3000, out ms);
            Ui(delegate { form.ArrangeRows(); return 0; });
            ChannelStrip row = StripOf(p);
            key = Ui(delegate { return form.AppKeyOfStrip(row); });
            Ui(delegate { AppLevels.Forget(key); form.PollNow(); return 0; });   // a clean start
            bool met = Ui(delegate { return AppLevels.Get(key) != null; });
            Check("levels", "a playing app is remembered, known by its name", key == name + "|" && met, key + " remembered " + met);

            // It stops: its greyed row's slider sets the level it gets from now on; mute does nothing.
            StopProbe("LV");
            bool greyed = WaitUntil(delegate { return Ui(delegate { return form.Ended(row) && row.NotPlaying && row.Enabled; }); }, 3000, out ms);
            string set = Ui(delegate
            {
                row.UserSetPercent(30);
                row.UserToggleMute();
                float l;
                return AppLevels.TryGet(key, out l) + " " + Pct(l) + " " + row.Muted;
            });
            Check("levels", "a greyed row's slider saves a level for the app, and its mute does nothing", greyed && set == "True 30 False", "greyed " + greyed + ", saved/level/muted " + set);

            // In the tray, nothing polls; Windows says when the app plays again, and it gets 30%.
            WaitUntil(delegate { return !Independent.Running(p); }, 5000, out ms);
            int before = Ui(delegate { form.CloseToTray(); return form.LevelsApplied; });
            int p2 = StartProbe("LV", name, Guid.Empty);
            bool applied = WaitUntil(delegate { return Math.Abs(Independent.Volume(p2) - 0.30f) < 0.005f; }, 3000, out ms);
            string hidden = Ui(delegate { return form.Visible + " " + form.Polling + " " + (form.LevelsApplied - before); });
            double took = Ui(delegate { return form.LastLevelMs; });
            Check("levels", "playing again while the window is in the tray, it gets its saved level, with no polling",
                applied && hidden == "False False 1", "level " + Independent.Volume(p2) + ", visible/polling/applied " + hidden + ", " + took.ToString("0") + " ms after Windows' call");
            double scanMs = Ui(delegate { return form.LastScanMs; });
            Check("levels", "the saved level reaches the new session within 100 ms of Windows' call", took >= 0 && took < 100, took.ToString("0.0") + " ms; one look at the device takes " + scanMs.ToString("0.0") + " ms");

            // Opened, playing: the slider shows 30, and moving it changes the saved level too.
            string live = Ui(delegate
            {
                form.TrayClicked(false);
                ChannelStrip s = StripOf(p2);
                int shown = s != null ? s.Percent : -1;
                if (s != null) s.UserSetPercent(50);
                float l;
                AppLevels.TryGet(key, out l);
                return shown + " " + Pct(l) + " " + Pct(Independent.Volume(p2));
            });
            Check("levels", "while it plays, its slider shows the level, and moving it changes the saved level as well", live == "30 50 50", "shown/saved/level " + live);

            // The bell button: an app that isn't playing shows, greyed, with its level; setting it saves it.
            StopProbe("LV");
            WaitUntil(delegate { return !Independent.Running(p2); }, 5000, out ms);
            Ui(delegate { form.PollNow(); return 0; });
            Bitmap pair = Ui(delegate
            {
                RestingButton btn = form.RestingSwitch;
                Bitmap both = new Bitmap(btn.Width * 2, btn.Height);
                using (Bitmap one = new Bitmap(btn.Width, btn.Height))
                using (Graphics g = Graphics.FromImage(both))
                {
                    btn.DrawToBitmap(one, new Rectangle(0, 0, one.Width, one.Height));
                    g.DrawImage(one, 0, 0);
                    btn.PerformClick();
                    btn.DrawToBitmap(one, new Rectangle(0, 0, one.Width, one.Height));
                    g.DrawImage(one, btn.Width, 0);
                }
                return both;
            });
            pair.Save(Path.Combine(outDir, "snapshot-bell.png"));
            bool differ = false;
            for (int y = 0; y < pair.Height && !differ; y++)
                for (int x = 0; x < pair.Width / 2 && !differ; x++)
                    if (pair.GetPixel(x, y).ToArgb() != pair.GetPixel(x + pair.Width / 2, y).ToArgb()) differ = true;
            pair.Dispose();
            ChannelStrip rest = null;
            string bell = Ui(delegate
            {
                rest = form.Strips.Find(delegate(ChannelStrip x) { return form.Resting(x) && form.AppKeyOfStrip(x) == key; });
                return form.ShowResting + " " + Settings.Get("resting") + " " + (rest != null) + " " + (rest != null ? rest.NotPlaying + " " + rest.Percent + " " + rest.Title : "");
            });
            Check("levels", "the bell button shows apps that aren't playing, greyed, with their level, and is remembered (snapshot-bell.png)",
                differ && bell == "True on True True 50 " + name, "differ " + differ + ", " + bell);
            Ui(delegate
            {
                using (Bitmap shot = new Bitmap(form.Width, form.Height))
                {
                    form.DrawToBitmap(shot, new Rectangle(0, 0, shot.Width, shot.Height));
                    shot.Save(Path.Combine(outDir, "snapshot-resting.png"));
                }
                return 0;
            });
            string fromBell = Ui(delegate
            {
                rest.UserSetPercent(20);
                float l;
                AppLevels.TryGet(key, out l);
                return Pct(l) + "";
            });
            int p3 = StartProbe("LV", name, Guid.Empty);
            bool took20 = WaitUntil(delegate { return Math.Abs(Independent.Volume(p3) - 0.20f) < 0.005f; }, 3000, out ms);
            bool sameRow = WaitUntil(delegate { return Ui(delegate { return StripOf(p3) == rest && !rest.NotPlaying && !form.Resting(rest); }); }, 3000, out ms);
            Check("levels", "a level set on the bell's row is saved, the app gets it when it plays, and takes that row",
                fromBell == "20" && took20 && sameRow, "saved " + fromBell + ", level " + Independent.Volume(p3) + ", same row " + sameRow);

            // Forget: the row and the saved level go; the app then starts at whatever Windows gives it.
            StopProbe("LV");
            WaitUntil(delegate { return !Independent.Running(p3); }, 5000, out ms);
            WaitUntil(delegate
            {
                return Ui(delegate
                {
                    form.PollNow();
                    form.ArrangeRows();
                    return form.Strips.Exists(delegate(ChannelStrip x) { return form.Resting(x) && form.AppKeyOfStrip(x) == key; });
                });
            }, 3000, out ms);
            string forgot = Ui(delegate
            {
                ChannelStrip r = form.Strips.Find(delegate(ChannelStrip x) { return form.AppKeyOfStrip(x) == key; });
                string menu = "";
                if (r != null)
                {
                    menu = string.Join(";", form.MenuFor(r).ToArray()) + ";";
                    form.ForgetApp(r);
                }
                bool gone = !form.Strips.Exists(delegate(ChannelStrip x) { return form.AppKeyOfStrip(x) == key; });
                return menu + " " + gone + " " + (AppLevels.Get(key) == null) + " " + AppLevels.Has(key);
            });
            Check("levels", "a greyed app's menu has only Forget, which takes away its row and its saved level",
                forgot == "Forget this app; True True False", forgot);
            int applied0 = Ui(delegate { return form.LevelsApplied; });
            int p4 = StartProbe("LV", name, Guid.Empty);
            Thread.Sleep(700);
            float free = Independent.Volume(p4);
            int appliedAfter = Ui(delegate { return form.LevelsApplied; });
            Check("levels", "a forgotten app is left at its own level", appliedAfter == applied0 && Math.Abs(free - 1f) < 0.005f, "level " + free + ", applied " + (appliedAfter - applied0));

            // Cap: the bell button shows at most 10 recently closed apps (most recent first), not infinite.
            string capCheck = Ui(delegate
            {
                Settings.Set("app.BVM Cap Legacy|", "0.40\tBVM Cap Legacy");
                for (int i = 1; i <= 15; i++)
                    AppLevels.Remember(string.Format("BVM Cap {0:00}|", i), string.Format("BVM Cap {0:00}", i), "", 0.5f);
                AppLevels.Set("BVM Cap 01|", 0.25f);
                form.SetShowResting(true);
                form.ArrangeRows();
                List<ChannelStrip> shown = form.Strips.FindAll(delegate(ChannelStrip x) { return form.Resting(x); });
                List<string> keys = new List<string>();
                foreach (ChannelStrip s in shown) keys.Add(form.AppKeyOfStrip(s));
                bool right10 = shown.Count == MixerForm.MaxResting && keys[0] == "BVM Cap 15|" && keys[9] == "BVM Cap 06|"
                    && !keys.Contains("BVM Cap 05|") && !keys.Contains("BVM Cap 01|") && !keys.Contains("BVM Cap Legacy|");
                float oldSaved;
                bool keptOld = AppLevels.TryGet("BVM Cap 01|", out oldSaved) && Pct(oldSaved) == 25;
                AppLevels.Known leg = AppLevels.Get("BVM Cap Legacy|");
                bool legOk = leg != null && leg.Seen == 0 && Pct(leg.Level) == 40;
                form.ForgetApp(shown[0]);
                List<ChannelStrip> afterForget = form.Strips.FindAll(delegate(ChannelStrip x) { return form.Resting(x); });
                bool slidIn = afterForget.Count == MixerForm.MaxResting
                    && afterForget.Exists(delegate(ChannelStrip x) { return form.AppKeyOfStrip(x) == "BVM Cap 05|"; });
                return right10 + " " + keptOld + " " + legOk + " " + slidIn + " count=" + shown.Count + " first=" + (keys.Count > 0 ? keys[0] : "") + " last=" + (keys.Count > 0 ? keys[keys.Count - 1] : "");
            });
            Check("levels", "the bell button shows at most 10 most recent closed apps, keeping older saved levels",
                capCheck.StartsWith("True True True True "), capCheck);
        }
        finally
        {
            StopProbe("LV");
            Ui(delegate
            {
                form.SetShowResting(false);
                if (key != null) AppLevels.Forget(key);
                for (int i = 1; i <= 15; i++) AppLevels.Forget(string.Format("BVM Cap {0:00}|", i));
                AppLevels.Forget("BVM Cap Legacy|");
                return 0;
            });
        }
    }

    static int Pct(float v) { return (int)Math.Round(v * 100f); }

    static void TestOriginalNames()
    {
        int a = StartProbe("ON", "BVM Original Probe", Guid.Empty);
        long ms;
        WaitUntil(delegate { return StripOf(a) != null; }, 2000, out ms);
        // Whether a channel other than the probe has a name of yours (the test copy keeps none, but be sure).
        Func<bool> othersRenamed = delegate
        {
            return Ui(delegate
            {
                foreach (AppGroup g in form.Mixer.Groups)
                    if ((!g.Hidden || form.ShowingHidden) && g.Name != g.Original && !g.Name.StartsWith("BVM Nick")) return true;
                return false;
            });
        };
        bool others = othersRenamed();
        Ui(delegate { form.RenameChannel(StripOf(a), "BVM Nickname"); return 0; });
        string shown = Ui(delegate { return form.NamesSwitchShown + " " + form.NamesSwitch.Visible + " " + StripOf(a).Title; });
        Check("original names", "a renamed channel brings the tag button", shown == "True True BVM Nickname", shown);

        string on = Ui(delegate { form.NamesSwitch.PerformClick(); return form.NamesSwitch.On + " " + StripOf(a).Title + " " + form.NamesSwitch.Tip; });
        string kept = Settings.Get("name.BVM Original Probe|");
        Check("original names", "pressed, it shows the original name and keeps yours saved",
            on == "True BVM Original Probe Show your names" && kept == "BVM Nickname", on + ", saved '" + kept + "'");

        string off = Ui(delegate { form.NamesSwitch.PerformClick(); return form.NamesSwitch.On + " " + StripOf(a).Title; });
        Check("original names", "pressed again, your name is back", off == "False BVM Nickname", off);

        // On, then the probe's name of yours goes: with no other name of yours the button goes
        // and turns itself off; with one, it stays as it was.
        Ui(delegate { form.NamesSwitch.PerformClick(); form.RenameChannel(StripOf(a), null); return 0; });
        string gone = Ui(delegate { return form.NamesSwitchShown + " " + form.ShowingOriginalNames + " " + StripOf(a).Title; });
        string want = others ? "True True BVM Original Probe" : "False False BVM Original Probe";
        Check("original names", others ? "another channel still has a name of yours, so the button stays on"
                                       : "with no name of yours left, the button goes and is off", gone == want, gone);
        Ui(delegate { form.SetShowOriginalNames(false); return 0; });
        StopProbe("ON");
    }

    // The device tiles: they scroll sideways when they don't fit (the arrows, the wheel, Tab to a
    // tile), the buttons stay in the window, and a tile can be dragged or moved from its menu.
    static void TestDeviceTiles()
    {
        int count = Ui(delegate { return form.DeviceTiles.Count; });
        if (count < 2)
        {
            Info("device tiles: only " + count + " output device, so nothing to scroll or move");
            return;
        }
        Size before = Ui(delegate { return form.Size; });
        string savedOrder = Settings.Get("device.order");
        long ms;
        try
        {
            string narrow = Ui(delegate
            {
                form.Width = form.MinimumSize.Width;
                Rectangle look = form.LookSwitch.Bounds;
                bool inside = look.Right <= form.LookSwitch.Parent.ClientSize.Width && form.TileStrip.Right <= look.Left;
                return inside + " " + form.LeftArrow.Visible + " " + form.RightArrow.Visible + " " + form.TileScroll;
            });
            Check("device tiles", "in a narrow window the look button stays in it, and an arrow shows more tiles to the right",
                narrow == "True False True 0", "button inside, left arrow, right arrow, scroll: " + narrow);
            string grid = Ui(delegate
            {
                Rectangle bell = form.RestingSwitch.Bounds, auto = form.AutoHideButton.Bounds;
                return (auto.Top >= bell.Bottom && bell.Left >= form.TileStrip.Right && auto.Right <= form.AutoHideButton.Parent.ClientSize.Width) +
                    " bell=" + bell + " auto=" + auto;
            });
            Check("device tiles", "top-bar buttons sit in a 2-row grid to the right of the device tiles", grid.StartsWith("True "), grid);

            string end = Ui(delegate
            {
                for (int i = 0; i < 20 && form.RightArrow.Visible; i++) form.RightArrow.PerformClick();
                List<DeviceTile> t = form.DeviceTiles;
                // Lower index = nearer the front. (Pictures from DrawToBitmap draw overlapping
                // controls in the wrong order, so this is checked here instead.)
                Control.ControlCollection bar = form.TileStrip.Parent.Controls;
                bool onTop = bar.GetChildIndex(form.LeftArrow) < bar.GetChildIndex(form.TileStrip) &&
                             bar.GetChildIndex(form.RightArrow) < bar.GetChildIndex(form.TileStrip);
                return form.RightArrow.Visible + " " + form.LeftArrow.Visible + " " + (t[t.Count - 1].Right <= form.TileStrip.Width) + " " + onTop;
            });
            Check("device tiles", "the right arrow scrolls to the last tile, then goes; the left one shows, over the tiles",
                end == "False True True True", "right arrow, left arrow, last tile fits, arrows on top: " + end);

            int scrolled = Ui(delegate { return form.TileScroll; });
            IntPtr th = Ui(delegate { return form.DeviceTiles[count - 1].Handle; });
            Point onTile = Ui(delegate { DeviceTile t = form.DeviceTiles[count - 1]; return t.PointToScreen(new Point(t.Width / 2, t.Height / 2)); });
            PostMessage(th, WM_MOUSEWHEEL, new IntPtr(120 << 16), LParam(onTile));   // one notch up
            int up = 0;
            WaitUntil(delegate { up = Ui(delegate { return form.TileScroll; }); return up < scrolled; }, 1000, out ms);
            Check("device tiles", "the wheel over the tiles scrolls them back", up < scrolled, scrolled + " -> " + up);

            // The test window can't take the focus (it never activates), so the tile's Enter event,
            // which Tab raises, is raised directly.
            string focused = Ui(delegate
            {
                typeof(Control).GetMethod("OnEnter", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)
                    .Invoke(form.DeviceTiles[0], new object[] { EventArgs.Empty });
                return form.TileScroll + " " + form.LeftArrow.Visible;
            });
            Check("device tiles", "a tile reached with the keyboard scrolls into view", focused == "0 False", focused);
        }
        finally { Ui(delegate { form.Size = before; return 0; }); }

        // Drag the first tile to just past the second.
        List<string> ids = Ui(delegate { List<string> l = new List<string>(); foreach (DeviceTile t in form.DeviceTiles) l.Add(t.DeviceId); return l; });
        string shownDevice = Ui(delegate { return form.Mixer.Device.Id; });
        int requests;
        lock (defaultRequests) requests = defaultRequests.Count;
        try
        {
            string menu = Ui(delegate
            {
                ContextMenuStrip first = form.DeviceTiles[0].ContextMenuStrip, last = form.DeviceTiles[count - 1].ContextMenuStrip;
                return MenuItemOf(first, "Move left").Enabled + " " + MenuItemOf(first, "Move right").Enabled + " " + MenuItemOf(last, "Move right").Enabled;
            });
            Check("device tiles", "a tile's menu moves it; the first can't move left and the last can't move right", menu == "False True False", menu);

            IntPtr h = Ui(delegate { return form.DeviceTiles[0].Handle; });
            Point press = Ui(delegate { DeviceTile t = form.DeviceTiles[0]; return new Point(t.Width / 2, t.Height / 2); });
            Point past = Ui(delegate
            {
                DeviceTile t0 = form.DeviceTiles[0], t1 = form.DeviceTiles[1];
                return t0.PointToClient(t1.PointToScreen(new Point(t1.Width - 4, t1.Height / 2)));
            });
            PostMessage(h, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), LParam(press));
            PostMessage(h, WM_MOUSEMOVE, new IntPtr(MK_LBUTTON), LParam(new Point(press.X + 20, press.Y)));
            PostMessage(h, WM_MOUSEMOVE, new IntPtr(MK_LBUTTON), LParam(past));
            bool mark = Ui(delegate { return form.TileDropMarkShown; });
            PostMessage(h, WM_LBUTTONUP, IntPtr.Zero, LParam(past));
            bool moved = WaitUntil(delegate { return Ui(delegate { return form.DeviceTiles[1].DeviceId == ids[0]; }); }, 1000, out ms);
            string saved = Settings.Get("device.order") ?? "";
            int newRequests;
            lock (defaultRequests) newRequests = defaultRequests.Count;
            string after = Ui(delegate
            {
                return form.DeviceTiles[0].DeviceId == ids[1] && !form.TileDropMarkShown && form.Mixer.Device.Id == shownDevice
                    ? "ok" : "first " + form.DeviceTiles[0].DeviceId + ", mark " + form.TileDropMarkShown + ", shown " + form.Mixer.Device.Id;
            });
            Check("device tiles", "dragging a tile shows where it goes and drops it there, without picking the device, and the order is saved",
                mark && moved && after == "ok" && newRequests == requests && saved.IndexOf(ids[1]) >= 0 && saved.IndexOf(ids[1]) < saved.IndexOf(ids[0]),
                "mark " + mark + ", moved " + moved + ", " + after + ", default requests " + (newRequests - requests) + ", saved '" + saved.Replace('\t', ',') + "'");

            // The saved order is used when the tiles are made again (as at the next start).
            string again = Ui(delegate
            {
                foreach (string id in ids) form.SetDeviceHidden(id, true);    // takes every tile away...
                foreach (string id in ids) form.SetDeviceHidden(id, false);   // ...and makes them again
                return form.DeviceTiles[0].DeviceId == ids[1] && form.DeviceTiles[1].DeviceId == ids[0] ? "kept" : "first " + form.DeviceTiles[0].DeviceId;
            });
            Check("device tiles", "remade tiles keep the saved order", again == "kept", again);

            Ui(delegate { MenuItemOf(form.DeviceTiles[1].ContextMenuStrip, "Move left").PerformClick(); return 0; });
            string back = Ui(delegate { return form.DeviceTiles[0].DeviceId == ids[0] ? "back" : "first " + form.DeviceTiles[0].DeviceId; });
            Check("device tiles", "Move left puts it back in front", back == "back", back);
        }
        finally
        {
            Ui(delegate
            {
                if (savedOrder == null) Settings.Remove("device.order"); else Settings.Set("device.order", savedOrder);
                foreach (string id in ids) form.SetDeviceHidden(id, false);
                form.PickDevice(shownDevice);
                return 0;
            });
        }
    }

    // Updates, against a stand-in for GitHub on 127.0.0.1 (FakeGitHub) that acts like the private
    // repository. Nothing here closes or updates this program or touches the real app folder: the
    // dialogs, the helper's start and the exit are hooks, and the app folder is a scratch one.
    static void TestUpdates()
    {
        string root = Path.Combine(outDir, "update");
        string app = Path.Combine(root, "app");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        Directory.CreateDirectory(app);
        File.WriteAllText(Path.Combine(app, Updater.ExeName), "OLD BUILD");

        string apiBefore = Updater.ApiBase;
        Func<string> tokenBefore = Updater.TokenSource;
        Func<Updater.Release, string> askBefore = MixerForm.AskUpdate;
        Action<string> tellBefore = MixerForm.Tell, runBefore = MixerForm.RunHelper;
        Func<string, bool> confirmBefore = MixerForm.Confirm;
        string dirBefore = MixerForm.UpdateAppDir;
        Action exitBefore = Ui(delegate { return form.ExitForUpdate; });
        List<string> said = new List<string>();
        string answer = "skip", asked = null, script = null, confirmed = null;
        bool exited = false;
        using (FakeGitHub gh = new FakeGitHub())
        {
            try
            {
                gh.Files[Updater.ExeName] = Encoding.ASCII.GetBytes("NEW BUILD 9.9");
                gh.Files[Updater.SetupAsset] = Encoding.ASCII.GetBytes("FAKE SETUP");
                Updater.ApiBase = gh.Base;
                Updater.TokenSource = delegate { return gh.Token; };
                MixerForm.AskUpdate = delegate(Updater.Release r) { asked = r.Tag; return answer; };
                MixerForm.Tell = delegate(string t) { lock (said) said.Add(t); };
                MixerForm.Confirm = delegate(string t) { confirmed = t; return true; };
                MixerForm.RunHelper = delegate(string s) { script = s; };
                MixerForm.UpdateAppDir = app;
                Ui(delegate
                {
                    form.ExitForUpdate = delegate { exited = true; };
                    Settings.Remove("update.skipped");
                    Settings.Remove("update.checked");
                    return 0;
                });
                long ms;

                // The daily check: a tray notification and the tray item; nothing is asked yet.
                Ui(delegate { form.CheckForUpdate(false); return 0; });
                WaitUntil(delegate { return Ui(delegate { return form.PendingRelease != null; }); }, 10000, out ms);
                string item = Ui(delegate { return form.UpdateItem.Text; });
                string auth = string.Join(", ", gh.Requests.ToArray());
                Check("updates", "the daily check finds a newer release in the private repository (asking again with the token) and offers it in the tray menu",
                    item == "Update to version 9.9" && asked == null && auth.Contains("auth=no") && auth.Contains("/releases/latest auth=yes"), item + "; " + auth);

                // "Skip this version": the daily check is quiet about it from then on.
                Ui(delegate { form.UpdateItem.PerformClick(); return 0; });
                string skipped = Settings.Get("update.skipped");
                Ui(delegate { form.CheckForUpdate(false); return 0; });
                Thread.Sleep(1500);
                bool quiet = Ui(delegate { return form.PendingRelease == null && form.UpdateItem.Text == "Check for updates"; });
                Check("updates", "Skip this version keeps the daily check quiet about it", asked == "v9.9" && skipped == "v9.9" && quiet, skipped + " " + quiet);

                // "Check for updates", then "Update now", on a standalone copy: the exe, the helper, the exit.
                answer = "update";
                Ui(delegate { form.UpdateItem.PerformClick(); return 0; });
                WaitUntil(delegate { return exited || said.Count > 0; }, 15000, out ms);
                string text = script != null && File.Exists(script) ? File.ReadAllText(script) : "";
                string newExe = Path.Combine(Path.GetTempPath(), "BarkBarkVolumeMixer-update", "new", Updater.ExeName);
                bool fetched = File.Exists(newExe) && File.ReadAllText(newExe) == "NEW BUILD 9.9";
                Check("updates", "Update now on a standalone copy downloads the new exe, asks before closing, starts the helper and closes",
                    exited && fetched && confirmed != null && confirmed.Contains("9.9") && text.Contains("Get-Process -Id " + Process.GetCurrentProcess().Id) &&
                    text.Contains("Copy-Item") && text.Contains(newExe) && gh.Requests.Contains("/api-assets/" + Updater.ExeName + " auth=yes"),
                    "exited " + exited + ", fetched " + fetched + ", said " + string.Join(" | ", said.ToArray()));

                // The helper itself, for real, on the scratch folder (waiting for a process that has ended).
                int gone;
                using (Process p = Process.Start(new ProcessStartInfo(Path.Combine(binDir, "MixerProbe.exe"), "noop") { UseShellExecute = false, CreateNoWindow = true }))
                {
                    p.WaitForExit();
                    gone = p.Id;
                }
                string helper = Path.Combine(root, "helper.ps1");
                File.WriteAllText(helper, Updater.HelperScript(gone, app, null, newExe, "9.9", false, false), new UTF8Encoding(true));
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -File \"" + helper + "\"");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                using (Process p = Process.Start(psi)) p.WaitForExit(30000);
                string now = File.ReadAllText(Path.Combine(app, Updater.ExeName));
                Check("updates", "the helper puts the new exe in place of the portable copy's",
                    now == "NEW BUILD 9.9" && !File.Exists(Path.Combine(app, Updater.ExeName + ".old")), now);

                // An installed copy: the installer, run silently, starting the mixer again itself.
                File.WriteAllText(Path.Combine(app, "unins000.exe"), "");
                exited = false;
                script = null;
                Ui(delegate { form.UpdateItem.PerformClick(); return 0; });
                WaitUntil(delegate { return exited || said.Count > 0; }, 15000, out ms);
                text = script != null && File.Exists(script) ? File.ReadAllText(script) : "";
                Check("updates", "an installed copy downloads the installer and runs it silently, which starts the mixer again",
                    exited && text.Contains(Updater.SetupAsset) && text.Contains("/VERYSILENT") && text.Contains("/RELAUNCH=1"), "exited " + exited);

                using (UpdateDialog d = Ui(delegate { return new UpdateDialog(Theme.Current(), Updater.Parse("{\"tag_name\":\"v9.9\",\"body\":\"- Faster\\n- Better\"}"), true); }))
                    Ui(delegate
                    {
                        // Shown under QuietWindows (transparent, off the main screen, never activated),
                        // since a form draws its controls only once they exist.
                        d.StartPosition = FormStartPosition.Manual;
                        d.Location = new Point(SystemInformation.VirtualScreen.Right + 200, 0);
                        d.Show();
                        Application.DoEvents();
                        using (Bitmap b = new Bitmap(d.Width, d.Height))
                        {
                            d.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                            b.Save(Path.Combine(outDir, "snapshot-update.png"), ImageFormat.Png);
                        }
                        return 0;
                    });
            }
            finally
            {
                Updater.ApiBase = apiBefore;
                Updater.TokenSource = tokenBefore;
                MixerForm.AskUpdate = askBefore;
                MixerForm.Tell = tellBefore;
                MixerForm.Confirm = confirmBefore;
                MixerForm.RunHelper = runBefore;
                MixerForm.UpdateAppDir = dirBefore;
                Ui(delegate { form.ExitForUpdate = exitBefore; return 0; });
                try { Directory.Delete(Path.Combine(Path.GetTempPath(), "BarkBarkVolumeMixer-update"), true); } catch (Exception) { }
            }
        }
    }

    // Hiding a device from the tiles (Windows keeps it) and showing it again from another tile's menu.
    static void TestHideDevice()
    {
        string def = Ui(delegate { return form.Mixer.DefaultId; });
        string other = Ui(delegate
        {
            foreach (DeviceTile t in form.DeviceTiles) if (t.DeviceId != def) return t.DeviceId;
            return null;
        });
        if (other == null) { Info("only one output device; the hide test is skipped"); return; }
        int before = Ui(delegate { return form.DeviceTiles.Count; });
        int windowsBefore = Independent.DeviceCount();
        Ui(delegate { foreach (DeviceTile t in form.DeviceTiles) if (t.DeviceId == other) MenuItemOf(t.ContextMenuStrip, "Hide").PerformClick(); return 0; });
        string state = Ui(delegate
        {
            bool gone = !form.DeviceTiles.Exists(delegate(DeviceTile t) { return t.DeviceId == other; });
            return gone + " " + form.DeviceTiles.Count + " " + Settings.Get("hidden.devices");
        });
        Check("hide device", "Hide on a device tile takes the tile away and saves it; Windows still has the device",
            state == "True " + (before - 1) + " " + other && Independent.DeviceCount() == windowsBefore, state);

        // The eye button shows it dimmed; "Show" in its menu brings it back for good.
        string shown = Ui(delegate
        {
            bool eye = form.HiddenSwitch.Visible;
            form.HiddenSwitch.PerformClick();
            DeviceTile t = form.DeviceTiles.Find(delegate(DeviceTile x) { return x.DeviceId == other; });
            return eye + " " + (t != null && t.Dimmed) + " " + (t != null ? t.ContextMenuStrip.Items["hide"].Text : "-");
        });
        Check("hide device", "the eye button appears, and shows the hidden tile dimmed with Show in its menu", shown == "True True Show", shown);
        string back = Ui(delegate
        {
            foreach (DeviceTile t in form.DeviceTiles) if (t.DeviceId == other) MenuItemOf(t.ContextMenuStrip, "Show").PerformClick();
            DeviceTile x = form.DeviceTiles.Find(delegate(DeviceTile y) { return y.DeviceId == other; });
            return (x != null && !x.Dimmed) + " " + form.DeviceTiles.Count + " '" + Settings.Get("hidden.devices") + "' " + form.HiddenSwitch.Visible + " " + form.ShowingHidden;
        });
        Check("hide device", "Show brings the tile back; with nothing hidden the eye button goes and turns off",
            back == "True " + before + " '' False False", back);
    }

    // Hiding an app's channel: kept by its name like a rename, so it stays hidden when it starts
    // again; the eye button shows it dimmed with Show in its menu.
    static void TestHideApp()
    {
        int a = StartProbe("HA", "BVM Hide Probe", Guid.Empty);
        long ms;
        WaitUntil(delegate { return StripOf(a) != null; }, 2000, out ms);
        Ui(delegate { MenuItemOf(StripOf(a).ContextMenuStrip, "Hide").PerformClick(); return 0; });
        string state = Ui(delegate { return (StripOf(a) == null) + " " + Settings.Get("hide.BVM Hide Probe|") + " " + form.HiddenSwitch.Visible; });
        Check("hide app", "Hide takes the app's channel away, saves it, and the eye button appears", state == "True 1 True", state);

        StopProbe("HA");
        WaitUntil(delegate { return GroupOf(a) == null; }, 3000, out ms);
        int b = StartProbe("HB", "BVM Hide Probe", Guid.Empty);
        bool known = WaitUntil(delegate { return Ui(delegate { return GroupOf(b) != null; }); }, 2000, out ms);
        string again = Ui(delegate { return known + " " + (StripOf(b) == null); });
        Check("hide app", "it stays hidden when the app starts again", again == "True True", again);

        string dim = Ui(delegate
        {
            form.HiddenSwitch.PerformClick();
            ChannelStrip s = StripOf(b);
            return (s != null && s.Dimmed) + " " + (s != null ? s.ContextMenuStrip.Items["hide"].Text : "-") + " " + form.ShowingHidden;
        });
        SaveSnapshot("snapshot-hidden.png");
        Check("hide app", "the eye button shows it dimmed, with Show in its menu", dim == "True Show True", dim);
        string back = Ui(delegate
        {
            MenuItemOf(StripOf(b).ContextMenuStrip, "Show").PerformClick();
            ChannelStrip s = StripOf(b);
            return (s != null && !s.Dimmed) + " " + (Settings.Get("hide.BVM Hide Probe|") == null) + " " + form.HiddenSwitch.Visible + " " + form.ShowingHidden;
        });
        Check("hide app", "Show brings it back for good; with nothing hidden the eye button goes", back == "True True False False", back);
        StopProbe("HB");
    }

    // Moving app channels: with the menu and by dragging the name. The order is saved, so an app
    // that starts again takes its place back.
    static void TestReorder()
    {
        Ui(delegate { Settings.Remove("order"); form.ArrangeRows(); return 0; });
        int a = StartProbe("OA", "BVM Order A", Guid.Empty);
        long ms;
        WaitUntil(delegate { return StripOf(a) != null; }, 2000, out ms);
        int b = StartProbe("OB", "BVM Order B", Guid.Empty);
        WaitUntil(delegate { return StripOf(b) != null; }, 2000, out ms);
        Func<int, int> at = delegate(int pid) { return Ui(delegate { return form.Strips.IndexOf(StripOf(pid)); }); };
        int ia = at(a), ib = at(b), count = Ui(delegate { return form.Strips.Count; });
        Check("reorder", "a new app goes at the end", ia >= 0 && ib == ia + 1 && ib == count - 1, ia + " " + ib + " of " + count);

        string items = Ui(delegate
        {
            ContextMenuStrip first = form.Strips[0].ContextMenuStrip, last = StripOf(b).ContextMenuStrip;
            return first.Items["moveback"].Enabled + " " + first.Items["movenext"].Enabled + " " + last.Items["movenext"].Enabled + " " + last.Items["moveback"].Text;
        });
        Check("reorder", "the first can't move left and the last can't move right", items == "False True False Move left", items);
        Ui(delegate { MenuItemOf(StripOf(b).ContextMenuStrip, "Move left").PerformClick(); return 0; });
        string saved = Ui(delegate { return Settings.Get("order") ?? ""; });
        Check("reorder", "Move left puts it before the one it followed, and saves the order",
            at(b) >= 0 && at(a) == at(b) + 1 && saved.IndexOf("BVM Order B") >= 0 && saved.IndexOf("BVM Order B") < saved.IndexOf("BVM Order A"),
            ia + " -> " + at(b) + " " + at(a) + " '" + saved.Replace('\t', ',') + "' rows: " + Ui(delegate { List<string> r = new List<string>(); foreach (ChannelStrip x in form.Strips) r.Add(x.Title + (form.Ended(x) ? "(ended)" : "")); return string.Join(",", r.ToArray()); }));
        string rowsText = Ui(delegate
        {
            form.SetLook(true);
            string t = StripOf(a).ContextMenuStrip.Items["moveback"].Text + "/" + StripOf(a).ContextMenuStrip.Items["movenext"].Text;
            form.SetLook(false);
            return t;
        });
        Check("reorder", "in the rows look the items say up and down", rowsText == "Move up/Move down", rowsText);

        // Moved to the front, then started again: it comes back at the front, not at the end.
        Ui(delegate { form.MoveChannel(StripOf(a), 0); return 0; });
        Check("reorder", "it can go in front of System Sounds", at(a) == 0, at(a).ToString());
        StopProbe("OA");
        WaitUntil(delegate { return Ui(delegate { return GroupOf(a) == null; }); }, 3000, out ms);
        a = StartProbe("OA2", "BVM Order A", Guid.Empty);
        WaitUntil(delegate { return StripOf(a) != null; }, 2000, out ms);
        Check("reorder", "an app that starts again takes its saved place", at(a) == 0, at(a) + " of " + Ui(delegate { return form.Strips.Count; }));

        // Drag A by its name to just past B.
        IntPtr h = Ui(delegate { return StripOf(a).Handle; });
        Point press = Ui(delegate { Rectangle t = StripOf(a).TitleBounds; return new Point(t.Left + t.Width / 2, t.Top + t.Height / 2); });
        Point past = Ui(delegate
        {
            ChannelStrip sa = StripOf(a), sb = StripOf(b);
            return sa.PointToClient(sb.PointToScreen(new Point(sb.Width - 4, press.Y)));
        });
        int before = at(b);
        PostMessage(h, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), LParam(press));
        PostMessage(h, WM_MOUSEMOVE, new IntPtr(MK_LBUTTON), LParam(new Point(press.X + 20, press.Y)));
        PostMessage(h, WM_MOUSEMOVE, new IntPtr(MK_LBUTTON), LParam(past));
        bool mark = Ui(delegate { return form.DropMarkShown; });
        PostMessage(h, WM_LBUTTONUP, IntPtr.Zero, LParam(past));
        bool moved = WaitUntil(delegate { return at(a) == before; }, 1000, out ms);
        bool markGone = Ui(delegate { return !form.DropMarkShown; });
        Check("reorder", "dragging the name shows where it goes, and drops it there", mark && moved && markGone && at(b) == before - 1,
            "mark " + mark + ", A at " + at(a) + ", B at " + at(b) + " (B was " + before + "), mark gone " + markGone);
        SaveSnapshot("snapshot-reorder.png");

        // The cue: dots while the pointer is on the channel, brighter with the move cursor on the
        // name. Checked in one go on the window's thread, before the real pointer (elsewhere) can
        // end the hover.
        string cue = Ui(delegate
        {
            ChannelStrip s = StripOf(a), other = StripOf(b);
            Rectangle t = s.TitleBounds;
            SendMessage(s.Handle, WM_MOUSEMOVE, IntPtr.Zero, LParam(new Point(t.Left + t.Width / 2, t.Top + t.Height / 2)));
            string onName = s.GripShown + " " + s.GripBright + " " + (s.Cursor == Cursors.SizeAll);
            using (Bitmap bmp = new Bitmap(s.Width, s.Height))
            {
                s.DrawToBitmap(bmp, new Rectangle(0, 0, bmp.Width, bmp.Height));
                bmp.Save(Path.Combine(outDir, "snapshot-grip.png"), ImageFormat.Png);
            }
            SendMessage(s.Handle, WM_MOUSEMOVE, IntPtr.Zero, LParam(s.SliderPoint(50)));
            string onSlider = s.GripShown + " " + s.GripBright + " " + (s.Cursor == Cursors.Default);
            return onName + " | " + onSlider + " | " + other.GripShown + " " + form.DeviceStrip.GripShown;
        });
        Check("reorder", "on the name: dots, brighter, move cursor; on the slider: faint dots, normal cursor; none elsewhere",
            cue == "True True True | True False True | False False", cue);

        StopProbe("OA2");
        StopProbe("OB");
        Ui(delegate { Settings.Remove("order"); return 0; });
    }

    [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int w, int h, int flags);
    const int SWP_NOSIZE = 0x1, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10;
    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }

    // A double-click on an app's channel brings its window forward, onto the mixer's screen. The
    // probe's window can't be seen or activated, and the bringing itself is recorded, not done, so
    // nothing takes your focus.
    static void TestOpenApp()
    {
        Action<IntPtr, Screen> real = MixerForm.BringWindow;
        IntPtr brought = IntPtr.Zero;
        Screen onto = null;
        int calls = 0;
        MixerForm.BringWindow = delegate(IntPtr w, Screen s) { brought = w; onto = s; calls++; };
        AppWindow.TakeToolWindows = true;
        try
        {
            int pid = StartProbe("W", "BVM Window Probe", Guid.Empty, Guid.Empty, null, "--window");
            long ms;
            WaitUntil(delegate { return StripOf(pid) != null; }, 2000, out ms);
            IntPtr h = Ui(delegate { return StripOf(pid).Handle; });
            Point name = Ui(delegate { Rectangle t = StripOf(pid).TitleBounds; return new Point(t.Left + t.Width / 2, t.Top + t.Height / 2); });
            Action<Point> twice = delegate(Point p)
            {
                for (int i = 0; i < 2; i++)
                {
                    PostMessage(h, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), LParam(p));
                    PostMessage(h, WM_LBUTTONUP, IntPtr.Zero, LParam(p));
                }
                Ui(delegate { return 0; });   // after the clicks are handled
            };

            twice(name);
            int owner = 0;
            if (brought != IntPtr.Zero) GetWindowThreadProcessId(brought, out owner);
            bool sameScreen = onto != null && onto.DeviceName == Ui(delegate { return Screen.FromControl(form).DeviceName; });
            Check("open app", "double-clicking the name brings that app's window, onto the mixer's screen",
                calls == 1 && owner == pid && sameScreen, calls + " calls, window of PID " + owner + " (probe " + pid + "), mixer's screen " + sameScreen);

            calls = 0;
            twice(Ui(delegate { return StripOf(pid).SliderPoint(60); }));
            Check("open app", "a double-click on the slider only sets the level", calls == 0, calls + " calls");
            PostMessage(h, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), LParam(name));
            PostMessage(h, WM_LBUTTONUP, IntPtr.Zero, LParam(name));
            Ui(delegate { return 0; });
            Thread.Sleep(SystemInformation.DoubleClickTime + 100);
            PostMessage(h, WM_LBUTTONDOWN, new IntPtr(MK_LBUTTON), LParam(name));
            PostMessage(h, WM_LBUTTONUP, IntPtr.Zero, LParam(name));
            Ui(delegate { return 0; });
            Check("open app", "two slow clicks are not a double-click", calls == 0, calls + " calls");
            IntPtr sys = Ui(delegate
            {
                foreach (ChannelStrip s in form.Strips) { AppGroup g = GroupFor(s); if (g != null && g.IsSystem) return s.Handle; }
                return IntPtr.Zero;
            });
            if (sys != IntPtr.Zero)
            {
                h = sys;
                twice(name);
                Check("open app", "System Sounds has no window, so nothing happens", calls == 0, calls + " calls");
            }

            // Placing on another screen: the same distance from the working area's corner, shrunk
            // to fit, kept inside.
            Rectangle a = new Rectangle(0, 0, 1920, 1040), b = new Rectangle(1920, 0, 1280, 680);
            Rectangle p1 = AppWindow.PlaceOn(new Rectangle(100, 50, 800, 600), a, b);
            Rectangle p2 = AppWindow.PlaceOn(new Rectangle(0, 0, 1920, 1040), a, b);
            Rectangle p3 = AppWindow.PlaceOn(new Rectangle(1500, 300, 800, 600), a, b);
            Check("open app", "a window moved to another screen keeps its place and size as far as they fit",
                p1 == new Rectangle(2020, 50, 800, 600) && p2 == b && p3 == new Rectangle(2400, 80, 800, 600), p1 + " " + p2 + " " + p3);

            // A real move, when there is a second screen. The probe's window (unseen, click-through,
            // never activated) is parked off-screen below the primary screen, so that counts as
            // the screen it is on, and is moved onto a secondary screen: never onto the primary.
            Screen second = null;
            foreach (Screen sc in Screen.AllScreens) if (!sc.Primary) { second = sc; break; }
            if (second != null && brought != IntPtr.Zero)
            {
                Rectangle prim = Screen.PrimaryScreen.Bounds;
                SetWindowPos(brought, IntPtr.Zero, prim.X + 100, SystemInformation.VirtualScreen.Bottom + 200, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
                Screen from = Screen.FromHandle(brought);
                if (from.Primary)
                {
                    AppWindow.Bring(brought, second, false);
                    RECT r;
                    GetWindowRect(brought, out r);
                    Rectangle got = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                    // 2 px of slack: the probe isn't DPI-aware, so its coordinates are scaled and rounded.
                    Rectangle area = second.WorkingArea;
                    area.Inflate(2, 2);
                    Check("open app", "the window really moves onto the other screen (a secondary one)",
                        area.Contains(got) && !got.IntersectsWith(prim), got + " in " + second.WorkingArea);
                }
                else Info("open app: the parked window did not count as on the primary screen, so the real move was not tried");
            }
            else Info("open app: one screen only, so moving a window between screens was not tried for real");
            StopProbe("W");

            // An app closed to the tray: its hidden main window is the one brought, and bringing
            // shows it (here without activating; the probe's window stays unseen).
            calls = 0;
            brought = IntPtr.Zero;
            int tray = StartProbe("WH", "BVM Hidden Window Probe", Guid.Empty, Guid.Empty, null, "--hidden-window");
            WaitUntil(delegate { return StripOf(tray) != null; }, 2000, out ms);
            h = Ui(delegate { return StripOf(tray).Handle; });
            twice(name);
            owner = 0;
            if (brought != IntPtr.Zero) GetWindowThreadProcessId(brought, out owner);
            bool wasHidden = brought != IntPtr.Zero && !IsWindowVisible(brought);
            Check("open app", "for an app closed to the tray, its hidden main window is the one brought",
                calls == 1 && owner == tray && wasHidden, calls + " calls, window of PID " + owner + " (probe " + tray + "), hidden " + wasHidden);
            if (brought != IntPtr.Zero)
            {
                AppWindow.Bring(brought, Screen.FromHandle(brought), false);
                Check("open app", "bringing it shows it", IsWindowVisible(brought), "");
            }
            StopProbe("WH");
        }
        finally
        {
            MixerForm.BringWindow = real;
            AppWindow.TakeToolWindows = false;
        }
    }

    static AppGroup GroupFor(ChannelStrip s)
    {
        foreach (AppGroup g in form.Mixer.Groups) if (form.StripFor(g.Key) == s) return g;
        return null;
    }

    static ToolStripItem MenuItemOf(ContextMenuStrip m, string text)
    {
        if (m == null) throw new Exception("no menu (looking for '" + text + "')");
        foreach (ToolStripItem i in m.Items) if (i.Text == text) return i;
        throw new Exception("no menu item '" + text + "'");
    }

    static void TestSnapshot()
    {
        SaveSnapshot("snapshot.png");
        Check("snapshot", "the window renders (see snapshot.png)", File.Exists(Path.Combine(outDir, "snapshot.png")), "");
    }

    static void SaveSnapshot(string name)
    {
        string path = Path.Combine(outDir, name);
        Ui(delegate
        {
            // Fake meter levels for the picture only; the next tick puts the real ones back.
            int i = 0;
            foreach (ChannelStrip s in form.Strips) s.SetPeak(i++ % 2 == 0 ? 0.3f : 0.05f);
            form.DeviceStrip.SetPeak(0.5f);
            using (Bitmap b = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                b.Save(path, ImageFormat.Png);
            }
            return 0;
        });
    }

    static void TestLeak()
    {
        Ui(delegate { form.Mixer.PollSessions(); return 0; });
        Collect();
        long blocks0, kb0;
        Leak.Measure(out blocks0, out kb0);
        int sessionsNow = Ui(delegate { int n = 0; foreach (AppGroup g in form.Mixer.Groups) n += g.Sessions.Count; return n; });
        for (int round = 0; round < 10; round++)
            Ui(delegate
            {
                for (int i = 0; i < 200; i++) form.Mixer.PollSessions();
                for (int i = 0; i < 30; i++) form.Mixer.PollDevices();
                return 0;
            });
        Collect();
        long blocks1, kb1;
        Leak.Measure(out blocks1, out kb1);
        Info("leak check over 2000 app list polls (" + sessionsNow + " sessions) and 300 device polls: native session blocks " +
             blocks0 + " -> " + blocks1 + ", private memory " + kb0 + " KB -> " + kb1 + " KB");
        // The count includes freed heap blocks that still hold the text, so it drifts by tens to a
        // few hundred without growing with the poll count. The leak this guards against added about
        // 12 per poll (24,000 here).
        Check("leak", "no native session objects pile up", blocks1 - blocks0 < 1000, (blocks1 - blocks0) + " more blocks");
        Check("leak", "private memory grows less than 4 MB", kb1 - kb0 < 4096, (kb1 - kb0) + " KB");
    }

    static void Collect()
    {
        Ui(delegate { GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); return 0; });
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }

    // ---- probes ----

    static int StartProbe(string tag, string name, Guid grouping) { return StartProbe(tag, name, grouping, Guid.Empty); }

    static int StartProbe(string tag, string name, Guid grouping, Guid shared) { return StartProbe(tag, name, grouping, shared, null, ""); }
    static int StartProbe(string tag, string name, Guid grouping, Guid shared, string childTag) { return StartProbe(tag, name, grouping, shared, childTag, ""); }

    // With a child tag, the probe starts a child probe of the same name once its own session exists.
    // Flags ("--...") go on the probe's command line (see Probe.cs).
    static int StartProbe(string tag, string name, Guid grouping, Guid shared, string childTag, string flags)
    {
        string dir = Path.Combine(outDir, "probes");
        Directory.CreateDirectory(dir);
        foreach (string t in new string[] { tag, childTag })
            if (t != null)
                foreach (string f in new string[] { t + ".ready", t + ".stop" })
                    if (File.Exists(Path.Combine(dir, f))) File.Delete(Path.Combine(dir, f));
        string probe = Path.Combine(binDir, "MixerProbe.exe");
        string args = string.Format("detach \"{0}\" hold \"{1}\" {2} \"{3}\" {4} 300 {5} {6} {7}", probe, dir, tag,
            name ?? "-", grouping == Guid.Empty ? "-" : grouping.ToString(), shared == Guid.Empty ? "-" : shared.ToString(), childTag ?? "", flags);
        ProcessStartInfo psi = new ProcessStartInfo(probe, args.TrimEnd());
        psi.UseShellExecute = false;
        psi.CreateNoWindow = true;
        using (Process p = Process.Start(psi)) p.WaitForExit();
        probeTags.Add(tag);
        return WaitReady(tag);
    }

    static int WaitReady(string tag)
    {
        string ready = Path.Combine(outDir, "probes", tag + ".ready");
        Stopwatch sw = Stopwatch.StartNew();
        while (!File.Exists(ready))
        {
            if (sw.ElapsedMilliseconds > 10000) throw new Exception("probe " + tag + " did not start");
            Thread.Sleep(10);
        }
        int pid = int.Parse(File.ReadAllText(ready), CultureInfo.InvariantCulture);
        probePids[tag] = pid;
        return pid;
    }

    static void StopProbe(string tag)
    {
        File.WriteAllText(Path.Combine(outDir, "probes", tag + ".stop"), "");
    }

    static void StopProbes()
    {
        foreach (string tag in probeTags)
            try { StopProbe(tag); } catch { }
        foreach (KeyValuePair<string, int> kv in probePids)
        {
            try
            {
                using (Process p = Process.GetProcessById(kv.Value))
                {
                    if (!p.ProcessName.Equals("MixerProbe", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!p.WaitForExit(5000)) { p.Kill(); Line("NOTE probe " + kv.Key + " had to be killed (pid " + kv.Value + ")"); }
                }
            }
            catch (ArgumentException) { }            // already gone
            catch (InvalidOperationException) { }    // exited while we looked
        }
    }

    // ---- helpers ----

    static AppGroup GroupOf(int pid)
    {
        foreach (AppGroup g in form.Mixer.Groups)
            foreach (Session s in g.Sessions)
                if (s.Pid == pid) return g;
        return null;
    }

    static ChannelStrip StripOf(int pid)
    {
        if (form.InvokeRequired) return Ui(delegate { return StripOf(pid); });
        AppGroup g = GroupOf(pid);
        return g != null ? form.StripFor(g.Key) : null;
    }

    static T Ui<T>(Func<T> f) { return (T)form.Invoke(f); }

    static double[] TimeOnUi(int n, MethodInvoker body)
    {
        return Ui(delegate
        {
            double sum = 0, max = 0;
            Stopwatch sw = new Stopwatch();
            for (int i = 0; i < n; i++)
            {
                sw.Restart();
                body();
                double ms = sw.Elapsed.TotalMilliseconds;
                sum += ms;
                if (ms > max) max = ms;
            }
            return new double[] { sum / n, max };
        });
    }

    static bool WaitUntil(Func<bool> cond, int timeoutMs, out long ms)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (true)
        {
            if (cond()) { ms = sw.ElapsedMilliseconds; return true; }
            if (sw.ElapsedMilliseconds > timeoutMs) { ms = sw.ElapsedMilliseconds; return false; }
            Thread.Sleep(2);
        }
    }

    static bool Near(float a, float b) { return Math.Abs(a - b) < 0.006f; }

    static IntPtr LParam(Point p) { return new IntPtr((p.Y << 16) | (p.X & 0xFFFF)); }

    // A key press for hwnd. The mixer ignores keys pressed with Shift, Ctrl or Alt, and reads those
    // from the keyboard state, which can be the user's real keyboard (typing while the tests run).
    // So the key is sent only once no modifier reads as held (waiting up to 3 seconds).
    static void PostKey(IntPtr hwnd, int vk)
    {
        long ms;
        WaitUntil(delegate { return Ui(delegate { return Control.ModifierKeys; }) == Keys.None; }, 3000, out ms);
        PostMessage(hwnd, WM_KEYDOWN, new IntPtr(vk), new IntPtr(1));
    }

    static string Hash(Bitmap b)
    {
        StringBuilder sb = new StringBuilder();
        for (int y = 0; y < b.Height; y += 3)
            for (int x = 0; x < b.Width; x += 3)
                sb.Append(b.GetPixel(x, y).ToArgb().ToString("x8"));
        return sb.ToString().GetHashCode().ToString("x8");
    }

    static string F(double v) { return v.ToString("0.0", CultureInfo.InvariantCulture); }

    // An .ico with a 32 px BMP frame in solid red (a wrong small frame) and a 256 px PNG frame in
    // solid green (the right picture).
    static void WriteTestIco(string path)
    {
        byte[] png;
        using (Bitmap g = new Bitmap(256, 256))
        using (MemoryStream ms = new MemoryStream())
        {
            using (Graphics gr = Graphics.FromImage(g)) gr.Clear(Color.FromArgb(255, 0, 230, 0));
            g.Save(ms, ImageFormat.Png);
            png = ms.ToArray();
        }
        const int w = 32;
        int dibLen = 40 + w * w * 4 + w * 4;   // header, 32 bpp pixels, 1 bpp mask (rows padded to 4 bytes)
        using (BinaryWriter o = new BinaryWriter(File.Create(path)))
        {
            o.Write((short)0); o.Write((short)1); o.Write((short)2);
            o.Write((byte)w); o.Write((byte)w); o.Write((byte)0); o.Write((byte)0); o.Write((short)1); o.Write((short)32);
            o.Write(dibLen); o.Write(6 + 32);
            o.Write((byte)0); o.Write((byte)0); o.Write((byte)0); o.Write((byte)0); o.Write((short)1); o.Write((short)32);
            o.Write(png.Length); o.Write(6 + 32 + dibLen);
            o.Write(40); o.Write(w); o.Write(w * 2); o.Write((short)1); o.Write((short)32);
            o.Write(0); o.Write(w * w * 4); o.Write(0); o.Write(0); o.Write(0); o.Write(0);
            for (int i = 0; i < w * w; i++) { o.Write((byte)0); o.Write((byte)0); o.Write((byte)230); o.Write((byte)255); }   // BGRA red
            o.Write(new byte[w * 4]);
            o.Write(png);
        }
    }

    // Each step starts with the rows in their saved places and no greyed rows left by the steps
    // before, as when the window opens.
    static void Step(string name, Action test)
    {
        try
        {
            if (form != null && form.IsHandleCreated) Ui(delegate { form.ArrangeRows(); return 0; });
            test();
        }
        catch (Exception ex) { Fail(name, "threw " + ex); }
    }

    static void Check(string area, string what, bool ok, string detail)
    {
        if (!ok) failures++;
        Line((ok ? "PASS " : "FAIL ") + area + ": " + what + (detail.Length > 0 ? "  [" + detail + "]" : ""));
    }

    static void Fail(string area, string detail) { Check(area, "error", false, detail); }
    static void Info(string text) { Line("INFO " + text); }

    static void Line(string text)
    {
        lock (report) report.AppendLine(text);
    }
}

// Reads and changes audio state with its own COM objects, apart from the mixer under test.
static class Independent
{
    [ThreadStatic] static IMMDeviceEnumerator en;

    static IMMDeviceEnumerator En { get { if (en == null) en = CoreAudio.CreateEnumerator(); return en; } }

    public static string DefaultId() { return CoreAudio.DefaultRenderId(En); }

    // Every live session on one device: instance id -> (pid, channel volumes, master level).
    public sealed class SessionState { public int Pid; public float[] Channels; public float Master; }

    public static Dictionary<string, SessionState> SessionStates(string deviceId)
    {
        Dictionary<string, SessionState> result = new Dictionary<string, SessionState>();
        IMMDevice dev;
        if (En.GetDevice(deviceId, out dev) != 0 || dev == null) return result;
        IAudioSessionManager2 mgr = CoreAudio.Activate<IAudioSessionManager2>(dev);
        IAudioSessionEnumerator se;
        if (mgr != null && mgr.GetSessionEnumerator(out se) == 0)
        {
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
                IChannelAudioVolume ch = o as IChannelAudioVolume;
                uint count;
                if (state != CoreAudio.AudioSessionStateExpired && id != null && ch != null && ch.GetChannelCount(out count) == 0 && count > 0)
                {
                    SessionState s = new SessionState { Pid = pid, Channels = new float[count] };
                    ch.GetAllVolumes(count, s.Channels);
                    ((ISimpleAudioVolume)o).GetMasterVolume(out s.Master);
                    result[id] = s;
                }
                Session.FinalRelease(o);
            }
            CoreAudio.Release(se);
        }
        CoreAudio.Release(mgr);
        CoreAudio.Release(dev);
        return result;
    }

    // Puts back the channel volumes recorded by SessionStates, for the sessions still there.
    public static void RestoreChannels(string deviceId, Dictionary<string, SessionState> saved)
    {
        IMMDevice dev;
        if (En.GetDevice(deviceId, out dev) != 0 || dev == null) return;
        IAudioSessionManager2 mgr = CoreAudio.Activate<IAudioSessionManager2>(dev);
        IAudioSessionEnumerator se;
        if (mgr != null && mgr.GetSessionEnumerator(out se) == 0)
        {
            int n;
            se.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                object o;
                if (se.GetSession(i, out o) != 0) continue;
                string id;
                ((IAudioSessionControl2)o).GetSessionInstanceIdentifier(out id);
                SessionState s;
                IChannelAudioVolume ch = o as IChannelAudioVolume;
                if (id != null && ch != null && saved.TryGetValue(id, out s))
                {
                    Guid g = Guid.Empty;
                    ch.SetAllVolumes((uint)s.Channels.Length, s.Channels, ref g);
                }
                Session.FinalRelease(o);
            }
            CoreAudio.Release(se);
        }
        CoreAudio.Release(mgr);
        CoreAudio.Release(dev);
    }

    // Gives pid's session on the device another grouping GUID, from outside as claude-chime does.
    public static bool SetGrouping(string deviceId, int pid, Guid grouping)
    {
        bool done = false;
        IMMDevice dev;
        if (En.GetDevice(deviceId, out dev) != 0 || dev == null) return false;
        IAudioSessionManager2 mgr = CoreAudio.Activate<IAudioSessionManager2>(dev);
        IAudioSessionEnumerator se;
        if (mgr != null && mgr.GetSessionEnumerator(out se) == 0)
        {
            int n;
            se.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                object o;
                if (se.GetSession(i, out o) != 0) continue;
                IAudioSessionControl2 c = (IAudioSessionControl2)o;
                int p, state;
                c.GetProcessId(out p);
                c.GetState(out state);
                if (p == pid && state != CoreAudio.AudioSessionStateExpired)
                {
                    Guid g = grouping, ctx = Guid.Empty;
                    done = c.SetGroupingParam(ref g, ref ctx) == 0;
                }
                Session.FinalRelease(o);
            }
            CoreAudio.Release(se);
        }
        CoreAudio.Release(mgr);
        CoreAudio.Release(dev);
        return done;
    }

    // The channel volumes of pid's session on the device, or null.
    public static float[] Channels(string deviceId, int pid)
    {
        foreach (SessionState s in SessionStates(deviceId).Values) if (s.Pid == pid) return s.Channels;
        return null;
    }

    public static int DeviceCount()
    {
        IMMDevice[] all = CoreAudio.ActiveRenderDevices(En);
        foreach (IMMDevice d in all) CoreAudio.Release(d);
        return all.Length;
    }

    // The device with this id, or the default device for null.
    static IAudioEndpointVolume Endpoint(string id, out IMMDevice dev)
    {
        int hr = id == null ? En.GetDefaultAudioEndpoint(CoreAudio.eRender, CoreAudio.eConsole, out dev) : En.GetDevice(id, out dev);
        if (hr != 0) throw new Exception("no such device: " + id);
        return CoreAudio.Activate<IAudioEndpointVolume>(dev);
    }

    public static void Master(out float level, out bool mute) { Master(null, out level, out mute); }

    public static void Master(string id, out float level, out bool mute)
    {
        IMMDevice dev;
        IAudioEndpointVolume ev = Endpoint(id, out dev);
        try
        {
            ev.GetMasterVolumeLevelScalar(out level);
            ev.GetMute(out mute);
        }
        finally { CoreAudio.Release(ev); CoreAudio.Release(dev); }
    }

    public static void Range(string id, out float minDb, out float maxDb)
    {
        IMMDevice dev;
        IAudioEndpointVolume ev = Endpoint(id, out dev);
        try
        {
            float step;
            if (ev.GetVolumeRange(out minDb, out maxDb, out step) != 0) minDb = maxDb = 0;
        }
        finally { CoreAudio.Release(ev); CoreAudio.Release(dev); }
    }

    public static void SetMaster(string id, float level, bool mute)
    {
        IMMDevice dev;
        IAudioEndpointVolume ev = Endpoint(id, out dev);
        Guid ctx = Guid.Empty;
        try
        {
            ev.SetMasterVolumeLevelScalar(level, ref ctx);
            ev.SetMute(mute, ref ctx);
        }
        finally { CoreAudio.Release(ev); CoreAudio.Release(dev); }
    }

    // Sessions on the default device that belong to a running process (or to several, or are System Sounds).
    public static int LiveSessionCount()
    {
        return With(-1, null, 0);
    }

    // Every live session on every output device except the test probes: instance id -> "exe level mute".
    public static Dictionary<string, string> AllSessions()
    {
        Dictionary<string, string> result = new Dictionary<string, string>();
        foreach (IMMDevice dev in CoreAudio.ActiveRenderDevices(En))
        {
            IAudioSessionManager2 mgr = CoreAudio.Activate<IAudioSessionManager2>(dev);
            IAudioSessionEnumerator se;
            if (mgr != null && mgr.GetSessionEnumerator(out se) == 0)
            {
                int n;
                se.GetCount(out n);
                for (int i = 0; i < n; i++)
                {
                    object o;
                    if (se.GetSession(i, out o) != 0) continue;
                    IAudioSessionControl2 c = (IAudioSessionControl2)o;
                    int pid, state;
                    string id;
                    float v;
                    bool m;
                    c.GetProcessId(out pid);
                    c.GetState(out state);
                    c.GetSessionInstanceIdentifier(out id);
                    ((ISimpleAudioVolume)c).GetMasterVolume(out v);
                    ((ISimpleAudioVolume)c).GetMute(out m);
                    string exe = pid == 0 ? "System Sounds" : "?";
                    if (pid != 0)
                        try { using (Process p = Process.GetProcessById(pid)) exe = p.ProcessName; } catch { }
                    if (state != CoreAudio.AudioSessionStateExpired && exe != "MixerProbe" && id != null)
                        result[id] = exe + " " + v.ToString("0.000", CultureInfo.InvariantCulture) + (m ? " muted" : "");
                    CoreAudio.Release(o);
                }
                CoreAudio.Release(se);
            }
            CoreAudio.Release(mgr);
            CoreAudio.Release(dev);
        }
        return result;
    }

    // Runs f on the first live session of pid on the default device. With pid -1 and no f, counts
    // the live sessions instead (System Sounds, shared ones, and those of running processes).
    static T With<T>(int pid, Func<IAudioSessionControl2, T> f, T none)
    {
        IMMDevice dev;
        if (En.GetDefaultAudioEndpoint(CoreAudio.eRender, CoreAudio.eConsole, out dev) != 0) return none;
        IAudioSessionManager2 mgr = CoreAudio.Activate<IAudioSessionManager2>(dev);
        IAudioSessionEnumerator se;
        T result = none;
        bool found = false;
        int count = 0;
        if (mgr.GetSessionEnumerator(out se) == 0)
        {
            int n;
            se.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                object o;
                if (se.GetSession(i, out o) != 0) continue;
                IAudioSessionControl2 c = (IAudioSessionControl2)o;
                int p, state;
                int hr = c.GetProcessId(out p);
                c.GetState(out state);
                if (state != CoreAudio.AudioSessionStateExpired)
                {
                    if (f == null)
                    {
                        string id;
                        c.GetSessionInstanceIdentifier(out id);
                        bool shared = hr == CoreAudio.AUDCLNT_S_NO_SINGLE_PROCESS || (id != null && id.EndsWith("%b#"));
                        bool idleInput = PlaysInput(id) && state != CoreAudio.AudioSessionStateActive;
                        if ((c.IsSystemSoundsSession() == 0 || shared || Running(p)) && !idleInput) count++;
                    }
                    else if (!found && p == pid) { result = f(c); found = true; }
                }
                CoreAudio.Release(o);
            }
            CoreAudio.Release(se);
        }
        CoreAudio.Release(mgr);
        CoreAudio.Release(dev);
        if (f == null) return (T)(object)count;
        return result;
    }

    // Windows playing an input device: the middle part of the session id ends in that input
    // device's GUID, which has a key in the endpoint store.
    public static bool PlaysInput(string id)
    {
        if (id == null) return false;
        string[] parts = id.Split('|');
        int b = parts.Length > 1 ? parts[1].LastIndexOf("%b{", StringComparison.Ordinal) : -1;
        if (b < 0) return false;
        string guid = parts[1].Substring(b + 2);
        using (Microsoft.Win32.RegistryKey k = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(
            @"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Capture\" + guid))
            return k != null;
    }

    // Instance ids of the default device's sessions that play an input device, with "active" or "idle".
    public static Dictionary<string, string> InputSessions()
    {
        Dictionary<string, string> result = new Dictionary<string, string>();
        IMMDevice dev;
        if (En.GetDefaultAudioEndpoint(CoreAudio.eRender, CoreAudio.eConsole, out dev) != 0) return result;
        IAudioSessionManager2 mgr = CoreAudio.Activate<IAudioSessionManager2>(dev);
        IAudioSessionEnumerator se;
        if (mgr != null && mgr.GetSessionEnumerator(out se) == 0)
        {
            int n;
            se.GetCount(out n);
            for (int i = 0; i < n; i++)
            {
                object o;
                if (se.GetSession(i, out o) != 0) continue;
                IAudioSessionControl2 c = (IAudioSessionControl2)o;
                int state;
                string id;
                c.GetState(out state);
                c.GetSessionInstanceIdentifier(out id);
                if (state != CoreAudio.AudioSessionStateExpired && PlaysInput(id))
                    result[id] = state == CoreAudio.AudioSessionStateActive ? "active" : "idle";
                CoreAudio.Release(o);
            }
            CoreAudio.Release(se);
        }
        CoreAudio.Release(mgr);
        CoreAudio.Release(dev);
        return result;
    }

    public static bool Running(int pid)
    {
        try { using (Process p = Process.GetProcessById(pid)) return !p.HasExited; }
        catch (ArgumentException) { return false; }
        catch (InvalidOperationException) { return false; }
        catch (System.ComponentModel.Win32Exception) { return true; }   // running, but may not be opened
    }

    public static float Volume(int pid)
    {
        return With(pid, delegate(IAudioSessionControl2 c) { float v; ((ISimpleAudioVolume)c).GetMasterVolume(out v); return v; }, -1f);
    }

    public static bool Mute(int pid)
    {
        return With(pid, delegate(IAudioSessionControl2 c) { bool m; ((ISimpleAudioVolume)c).GetMute(out m); return m; }, false);
    }

    public static void SetVolume(int pid, float v)
    {
        With(pid, delegate(IAudioSessionControl2 c) { Guid g = Guid.Empty; ((ISimpleAudioVolume)c).SetMasterVolume(v, ref g); return 0; }, 0);
    }

    public static void SetMute(int pid, bool m)
    {
        With(pid, delegate(IAudioSessionControl2 c) { Guid g = Guid.Empty; ((ISimpleAudioVolume)c).SetMute(m, ref g); return 0; }, 0);
    }

    public static void SetName(int pid, string name)
    {
        With(pid, delegate(IAudioSessionControl2 c) { Guid g = Guid.Empty; c.SetDisplayName(name, ref g); return 0; }, 0);
    }
}

// Counts the native objects audioses.dll creates for every session object handed to this process
// ("AudioClientRpc" in UTF-16 in private read-write memory), and private memory.
static class Leak
{
    [StructLayout(LayoutKind.Sequential)]
    struct MBI { public IntPtr BaseAddress, AllocationBase; public uint AllocationProtect; public uint pad1; public IntPtr RegionSize; public uint State, Protect, Type, pad2; }
    [DllImport("kernel32.dll")] static extern IntPtr GetCurrentProcess();
    [DllImport("kernel32.dll")] static extern IntPtr VirtualQueryEx(IntPtr h, IntPtr addr, out MBI mbi, IntPtr len);
    [DllImport("kernel32.dll")] static extern bool ReadProcessMemory(IntPtr h, IntPtr addr, byte[] buf, IntPtr size, out IntPtr read);

    const uint MEM_COMMIT = 0x1000, MEM_PRIVATE = 0x20000, PAGE_READWRITE = 0x04, PAGE_GUARD = 0x100;

    public static void Measure(out long blocks, out long privateKb)
    {
        IntPtr h = GetCurrentProcess();
        byte[] pat = Encoding.Unicode.GetBytes("AudioClientRpc");
        byte[] buf = new byte[1 << 20];
        long addr = 0;
        blocks = 0;
        MBI m;
        while (VirtualQueryEx(h, new IntPtr(addr), out m, new IntPtr(Marshal.SizeOf(typeof(MBI)))) != IntPtr.Zero)
        {
            long size = m.RegionSize.ToInt64();
            if (m.State == MEM_COMMIT && m.Type == MEM_PRIVATE && (m.Protect & PAGE_GUARD) == 0 && (m.Protect & PAGE_READWRITE) != 0)
            {
                for (long off = 0; off < size; off += buf.Length)
                {
                    int len = (int)Math.Min(size - off, buf.Length);
                    IntPtr got;
                    if (!ReadProcessMemory(h, new IntPtr(m.BaseAddress.ToInt64() + off), buf, new IntPtr(len), out got)) continue;
                    for (int i = 0; i + pat.Length <= len; i += 2)
                    {
                        if (buf[i] != pat[0]) continue;
                        int k = 1;
                        while (k < pat.Length && buf[i + k] == pat[k]) k++;
                        if (k == pat.Length) blocks++;
                    }
                }
            }
            addr = m.BaseAddress.ToInt64() + size;
            if (addr <= 0) break;
        }
        // The search pattern itself lives in this process's memory too; that copy is the same in both samples.
        using (Process p = Process.GetCurrentProcess()) privateKb = p.PrivateMemorySize64 >> 10;
    }
}
