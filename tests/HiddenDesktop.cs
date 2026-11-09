// Runs the real mixer exe on a desktop of its own that is never shown, so the test can start it
// without any window appearing on the user's screen or taking the user's focus. That desktop has
// no taskbar, so the mixer's tray icon cannot reach the user's taskbar either.
//
//   HiddenDesktop.exe <snapshot.png> <exe> [args...]
//
// 1. starts <exe> [args...] there and times how long until its window is visible;
// 2. starts a second copy, which must hand over to the first and exit;
// 3. checks the first copy still has exactly one window, saves a picture of it (PrintWindow);
// 4. checks no taskbar can be found from that desktop;
// 5. clicks the X button (WM_SYSCOMMAND SC_CLOSE): with no taskbar to hide in, it must exit;
// 6. starts a third copy and sets its exit event, as install.ps1 and uninstall.ps1 do; it must exit.
// Prints one line: window_ms=<n> second_exit_ms=<n> second_code=<n> windows=<n> taskbar=<0|1>
//                  x_closed=<0|1> exit_closed=<0|1> centered=<0|1> width=<px> height=<px> dpi=<n> hbar=<px> title=<...>
//
//   HiddenDesktop.exe hold <seconds> <exe> [args...]
//
// Starts <exe> there, prints "pid=<n>" once its window is up, then waits up to <seconds> for it
// to exit and prints "exit_code=<n>" (or "exit_code=timeout", after ending it).
//
//   HiddenDesktop.exe window <snapshot.png> "<command line>" [width]
//
// Runs the command line as given (for rundll32, whose arguments must not be quoted), waits for
// its window, saves a picture of it, prints "title=<...>", then closes it (WM_CLOSE, then ends
// the process if it is still running after 3 seconds).
//
//   HiddenDesktop.exe tray <exe>
//
// The hidden start that "Start with Windows" uses (<exe> /tray):
// 1. starts it and asks it to exit before it was ever opened; it must exit;
// 2. starts it again; it must keep running with no visible window;
// 3. starts "<exe> /tray" once more, which must exit at once and leave the first copy hidden;
// 4. starts "<exe>", which must hand over: the first copy's window shows, centred;
// 5. asks the first copy to exit.
// Prints one line: ready_ms=<n> unshown_exit=<0|1> hidden_windows=<n> tray_again_code=<n>
//                  tray_again_windows=<n> shown_ms=<n> shown_centered=<0|1> handover_code=<n> exit_closed=<0|1>
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

static class HiddenDesktop
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct STARTUPINFO
    {
        public int cb; public string lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    struct RECT { public int Left, Top, Right, Bottom; }

    delegate bool EnumProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateDesktopW(string name, IntPtr device, IntPtr devmode, int flags, uint access, IntPtr sa);
    [DllImport("user32.dll")] static extern bool CloseDesktop(IntPtr desk);
    [DllImport("user32.dll")] static extern bool SetThreadDesktop(IntPtr desk);
    [DllImport("user32.dll")] static extern bool EnumDesktopWindows(IntPtr desk, EnumProc proc, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hwnd, out int pid);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowTextW(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassNameW(IntPtr hwnd, StringBuilder sb, int max);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out RECT r);
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    const int SM_CYHSCROLL = 3;   // the sideways scroll bar's height, which the mixer adds past 10 apps
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowW(string cls, string title);
    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public int dwFlags; }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);
    [DllImport("user32.dll")] static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);

    // The window's centre is within 2 px of its screen's work area centre.
    static bool Centered(IntPtr hwnd)
    {
        RECT r;
        MONITORINFO mi = new MONITORINFO();
        mi.cbSize = Marshal.SizeOf(typeof(MONITORINFO));
        if (!GetWindowRect(hwnd, out r) || !GetMonitorInfoW(MonitorFromWindow(hwnd, 2), ref mi)) return false;
        return Math.Abs((r.Left + r.Right) - (mi.rcWork.Left + mi.rcWork.Right)) <= 4 &&
               Math.Abs((r.Top + r.Bottom) - (mi.rcWork.Top + mi.rcWork.Bottom)) <= 4;
    }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
        IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    const uint GENERIC_ALL = 0x10000000;
    const int WM_SYSCOMMAND = 0x0112, SC_CLOSE = 0xF060;

    static IntPtr desk;
    static string deskName;

    static int Main(string[] args)
    {
        bool hold = args.Length > 0 && args[0] == "hold";
        bool tray = args.Length > 0 && args[0] == "tray";
        bool window = args.Length > 2 && args[0] == "window";
        if (args.Length < (hold ? 3 : 2))
        {
            Console.Error.WriteLine("usage: HiddenDesktop <snapshot.png> <exe> [args...]\n       HiddenDesktop hold <seconds> <exe> [args...]\n       HiddenDesktop tray <exe>");
            return 2;
        }
        SetProcessDPIAware();   // real pixel sizes, like the mixer itself
        int first = hold ? 2 : 1;
        StringBuilder cmd = new StringBuilder("\"" + args[first] + "\"");
        for (int i = first + 1; i < args.Length; i++) cmd.Append(" \"").Append(args[i]).Append('"');

        deskName = "BarkBarkMixerTest" + Process.GetCurrentProcess().Id;
        desk = CreateDesktopW(deskName, IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
        if (desk == IntPtr.Zero) { Console.Error.WriteLine("CreateDesktop failed: " + Marshal.GetLastWin32Error()); return 3; }

        string result = "";
        // Window calls (and broadcasts, which reach only this desktop) run on a thread that
        // belongs to the hidden desktop.
        Thread t = new Thread(delegate()
        {
            result = hold ? Hold(cmd.ToString(), int.Parse(args[1]) * 1000) : tray ? Tray("\"" + args[1] + "\"")
                   : window ? ShowWindowOf(args[2], args[1], args.Length > 3 ? int.Parse(args[3]) : 0) : Run(cmd.ToString(), args[0]);
        });
        t.Start();
        t.Join();
        CloseDesktop(desk);
        Console.WriteLine(result);
        return 0;
    }

    static string Hold(string cmd, int timeoutMs)
    {
        if (!SetThreadDesktop(desk)) return "error=SetThreadDesktop";
        PROCESS_INFORMATION p;
        if (!Start(cmd, out p)) return "error=start " + Marshal.GetLastWin32Error();
        try
        {
            if (WaitForWindow(p.dwProcessId, 10000) == IntPtr.Zero) return "error=no window";
            Console.WriteLine("pid=" + p.dwProcessId);
            Console.Out.Flush();
            if (WaitForSingleObject(p.hProcess, (uint)timeoutMs) != 0) return "exit_code=timeout";
            uint code;
            GetExitCodeProcess(p.hProcess, out code);
            return "exit_code=" + (int)code;
        }
        finally
        {
            if (WaitForSingleObject(p.hProcess, 0) != 0) TerminateProcess(p.hProcess, 1);
            CloseHandle(p.hProcess);
            CloseHandle(p.hThread);
        }
    }

    static string Tray(string exe)
    {
        if (!SetThreadDesktop(desk)) return "error=SetThreadDesktop";
        PROCESS_INFORMATION unshown = new PROCESS_INFORMATION(), first = new PROCESS_INFORMATION();
        try
        {
            bool unshownExit = Start(exe + " /tray", out unshown) && WaitForListening(unshown.dwProcessId, 10000) >= 0 &&
                RequestExit(unshown.dwProcessId) && ExitsCleanly(unshown, 5000);

            if (!Start(exe + " /tray", out first)) return "error=start " + Marshal.GetLastWin32Error();
            long readyMs = WaitForListening(first.dwProcessId, 10000);
            Thread.Sleep(500);   // time enough for a window to show, if it wrongly would
            int hiddenWindows = Windows(first.dwProcessId).Count;

            uint trayAgainCode = 999;
            PROCESS_INFORMATION again;
            if (Start(exe + " /tray", out again))
            {
                if (WaitForSingleObject(again.hProcess, 10000) != 0) TerminateProcess(again.hProcess, 1);
                GetExitCodeProcess(again.hProcess, out trayAgainCode);
                CloseHandle(again.hProcess);
                CloseHandle(again.hThread);
            }
            Thread.Sleep(300);
            int trayAgainWindows = Windows(first.dwProcessId).Count;

            Stopwatch sw = Stopwatch.StartNew();
            uint handoverCode = 999;
            long shownMs = -1;
            bool shownCentered = false;
            PROCESS_INFORMATION plain;
            if (Start(exe, out plain))
            {
                IntPtr shown = WaitForWindow(first.dwProcessId, 10000);
                if (shown != IntPtr.Zero)
                {
                    shownMs = sw.ElapsedMilliseconds;
                    shownCentered = Centered(shown);
                }
                if (WaitForSingleObject(plain.hProcess, 10000) != 0) TerminateProcess(plain.hProcess, 1);
                GetExitCodeProcess(plain.hProcess, out handoverCode);
                CloseHandle(plain.hProcess);
                CloseHandle(plain.hThread);
            }
            bool exitClosed = RequestExit(first.dwProcessId) && ExitsCleanly(first, 5000);
            return string.Format("ready_ms={0} unshown_exit={1} hidden_windows={2} tray_again_code={3} " +
                "tray_again_windows={4} shown_ms={5} shown_centered={6} handover_code={7} exit_closed={8}",
                readyMs, unshownExit ? 1 : 0, hiddenWindows, trayAgainCode, trayAgainWindows, shownMs, shownCentered ? 1 : 0,
                handoverCode, exitClosed ? 1 : 0);
        }
        finally
        {
            foreach (PROCESS_INFORMATION p in new PROCESS_INFORMATION[] { unshown, first })
            {
                if (p.hProcess == IntPtr.Zero) continue;
                if (WaitForSingleObject(p.hProcess, 0) != 0) TerminateProcess(p.hProcess, 1);
                CloseHandle(p.hProcess);
                CloseHandle(p.hThread);
            }
        }
    }

    // width: when above 0, the window is made that wide (in pixels) before the picture.
    static string ShowWindowOf(string cmd, string png, int width)
    {
        if (!SetThreadDesktop(desk)) return "error=SetThreadDesktop";
        PROCESS_INFORMATION p;
        if (!Start(cmd, out p)) return "error=start " + Marshal.GetLastWin32Error();
        try
        {
            IntPtr w = WaitForWindow(p.dwProcessId, 10000);
            if (w == IntPtr.Zero) return "error=no window";
            if (width > 0)
            {
                RECT r;
                GetWindowRect(w, out r);
                SetWindowPos(w, IntPtr.Zero, 0, 0, width, r.Bottom - r.Top, 0x0002 | 0x0004 | 0x0010);   // NOMOVE | NOZORDER | NOACTIVATE
            }
            Thread.Sleep(500);   // let it finish drawing
            string title = Text(w);
            Snapshot(w, png);
            PostMessage(w, 0x0010, IntPtr.Zero, IntPtr.Zero);   // WM_CLOSE
            WaitForSingleObject(p.hProcess, 3000);
            return "title=" + title;
        }
        finally
        {
            if (WaitForSingleObject(p.hProcess, 0) != 0) TerminateProcess(p.hProcess, 1);
            CloseHandle(p.hProcess);
            CloseHandle(p.hThread);
        }
    }

    // Milliseconds until the copy listens for the exit request (its window exists, shown or not); -1 if it never does.
    static long WaitForListening(int pid, int timeoutMs)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            EventWaitHandle e;
            if (EventWaitHandle.TryOpenExisting(@"Local\BarkBarkVolumeMixer.Exit." + pid, out e)) { e.Dispose(); return sw.ElapsedMilliseconds; }
            Thread.Sleep(5);
        }
        return -1;
    }

    static IntPtr WaitForWindow(int pid, int timeoutMs)
    {
        Stopwatch sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            List<IntPtr> w = Windows(pid);
            if (w.Count > 0) return w[0];
            Thread.Sleep(5);
        }
        return IntPtr.Zero;
    }

    // What install.ps1 and uninstall.ps1 do to make a running copy exit.
    static bool RequestExit(int pid)
    {
        EventWaitHandle e;
        if (!EventWaitHandle.TryOpenExisting(@"Local\BarkBarkVolumeMixer.Exit." + pid, out e)) return false;
        using (e) e.Set();
        return true;
    }

    // Exited with code 0 within timeoutMs.
    static bool ExitsCleanly(PROCESS_INFORMATION p, uint timeoutMs)
    {
        uint code;
        return WaitForSingleObject(p.hProcess, timeoutMs) == 0 && GetExitCodeProcess(p.hProcess, out code) && code == 0;
    }

    static string Run(string cmd, string png)
    {
        if (!SetThreadDesktop(desk)) return "error=SetThreadDesktop";
        Stopwatch sw = Stopwatch.StartNew();
        PROCESS_INFORMATION first;
        if (!Start(cmd, out first)) return "error=start " + Marshal.GetLastWin32Error();
        PROCESS_INFORMATION third = new PROCESS_INFORMATION();
        try
        {
            IntPtr window = WaitForWindow(first.dwProcessId, 10000);
            long windowMs = window != IntPtr.Zero ? sw.ElapsedMilliseconds : -1;
            Thread.Sleep(500);   // let it settle before starting the second copy

            sw.Restart();
            PROCESS_INFORMATION second;
            long secondMs = -1;
            uint secondCode = 999;
            if (Start(cmd, out second))
            {
                if (WaitForSingleObject(second.hProcess, 10000) == 0) secondMs = sw.ElapsedMilliseconds;
                else TerminateProcess(second.hProcess, 1);
                GetExitCodeProcess(second.hProcess, out secondCode);
                CloseHandle(second.hProcess);
                CloseHandle(second.hThread);
            }
            Thread.Sleep(300);
            int windows = 0;
            List<string> all = new List<string>();
            foreach (IntPtr w in Windows(first.dwProcessId))
            {
                string t = Text(w);
                if (t.StartsWith("BarkBark Volume Mixer")) windows++;
                StringBuilder cls = new StringBuilder(256);
                GetClassNameW(w, cls, cls.Capacity);
                all.Add(cls + " '" + t + "'");
            }
            Console.Error.WriteLine("visible windows of the first copy: " + string.Join(", ", all.ToArray()));
            RECT wr;
            GetWindowRect(window, out wr);
            uint dpi = GetDpiForWindow(window);
            string title = "";
            bool taskbar = FindWindowW("Shell_TrayWnd", null) != IntPtr.Zero;
            bool xClosed = false, centered = false;
            if (window != IntPtr.Zero)
            {
                title = Text(window);
                centered = Centered(window);
                Snapshot(window, png);
                PostMessage(window, WM_SYSCOMMAND, new IntPtr(SC_CLOSE), IntPtr.Zero);
                xClosed = ExitsCleanly(first, 5000);
            }

            bool exitClosed = false;
            if (Start(cmd, out third) && WaitForWindow(third.dwProcessId, 10000) != IntPtr.Zero)
                exitClosed = RequestExit(third.dwProcessId) && ExitsCleanly(third, 5000);
            return string.Format("window_ms={0} second_exit_ms={1} second_code={2} windows={3} taskbar={4} x_closed={5} " +
                "exit_closed={6} centered={7} width={8} height={9} dpi={10} hbar={11} title={12}",
                windowMs, secondMs, secondCode, windows, taskbar ? 1 : 0, xClosed ? 1 : 0, exitClosed ? 1 : 0, centered ? 1 : 0,
                wr.Right - wr.Left, wr.Bottom - wr.Top, dpi, GetSystemMetrics(SM_CYHSCROLL), title);
        }
        finally
        {
            foreach (PROCESS_INFORMATION p in new PROCESS_INFORMATION[] { first, third })
            {
                if (p.hProcess == IntPtr.Zero) continue;
                if (WaitForSingleObject(p.hProcess, 0) != 0) TerminateProcess(p.hProcess, 1);
                CloseHandle(p.hProcess);
                CloseHandle(p.hThread);
            }
        }
    }

    static bool Start(string cmd, out PROCESS_INFORMATION pi)
    {
        STARTUPINFO si = new STARTUPINFO();
        si.cb = Marshal.SizeOf(typeof(STARTUPINFO));
        si.lpDesktop = "WinSta0\\" + deskName;
        return CreateProcessW(null, new StringBuilder(cmd), IntPtr.Zero, IntPtr.Zero, false, 0, IntPtr.Zero, null, ref si, out pi);
    }

    static string Text(IntPtr hwnd)
    {
        StringBuilder sb = new StringBuilder(256);
        GetWindowTextW(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    // Visible top-level windows of pid on the hidden desktop.
    static List<IntPtr> Windows(int pid)
    {
        List<IntPtr> found = new List<IntPtr>();
        EnumDesktopWindows(desk, delegate(IntPtr hwnd, IntPtr l)
        {
            int p;
            GetWindowThreadProcessId(hwnd, out p);
            if (p == pid && IsWindowVisible(hwnd)) found.Add(hwnd);
            return true;
        }, IntPtr.Zero);
        return found;
    }

    static void Snapshot(IntPtr hwnd, string png)
    {
        RECT r;
        if (!GetWindowRect(hwnd, out r) || r.Right <= r.Left || r.Bottom <= r.Top) return;
        using (Bitmap b = new Bitmap(r.Right - r.Left, r.Bottom - r.Top))
        {
            using (Graphics g = Graphics.FromImage(b))
            {
                IntPtr dc = g.GetHdc();
                PrintWindow(hwnd, dc, 2);   // PW_RENDERFULLCONTENT
                g.ReleaseHdc(dc);
            }
            b.Save(png, ImageFormat.Png);
        }
    }
}
