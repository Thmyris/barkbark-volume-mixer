// Runs the real mixer exe on a desktop of its own that is never shown, so the test can start it
// without any window appearing on the user's screen or taking the user's focus.
//
//   HiddenDesktop.exe <snapshot.png> <exe> [args...]
//
// 1. starts <exe> [args...] there and times how long until its window is visible;
// 2. starts a second copy, which must hand over to the first and exit;
// 3. checks the first copy still has exactly one window, saves a picture of it (PrintWindow);
// 4. closes it with WM_CLOSE.
// Prints one line: window_ms=<n> second_exit_ms=<n> second_code=<n> windows=<n> closed=<0|1>
//                  width=<px> height=<px> dpi=<n> title=<...>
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
    [DllImport("user32.dll")] static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] static extern bool PrintWindow(IntPtr hwnd, IntPtr hdc, uint flags);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
        IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll")] static extern bool TerminateProcess(IntPtr h, uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);

    const uint GENERIC_ALL = 0x10000000;
    const int WM_CLOSE = 0x10;

    static IntPtr desk;
    static string deskName;

    static int Main(string[] args)
    {
        if (args.Length < 2) { Console.Error.WriteLine("usage: HiddenDesktop <snapshot.png> <exe> [args...]"); return 2; }
        SetProcessDPIAware();   // real pixel sizes, like the mixer itself
        string png = args[0];
        StringBuilder cmd = new StringBuilder("\"" + args[1] + "\"");
        for (int i = 2; i < args.Length; i++) cmd.Append(" \"").Append(args[i]).Append('"');

        deskName = "BetterMixerTest" + Process.GetCurrentProcess().Id;
        desk = CreateDesktopW(deskName, IntPtr.Zero, IntPtr.Zero, 0, GENERIC_ALL, IntPtr.Zero);
        if (desk == IntPtr.Zero) { Console.Error.WriteLine("CreateDesktop failed: " + Marshal.GetLastWin32Error()); return 3; }

        string result = "";
        // Window calls run on a thread that belongs to the hidden desktop.
        Thread t = new Thread(delegate() { result = Run(cmd.ToString(), png); });
        t.Start();
        t.Join();
        CloseDesktop(desk);
        Console.WriteLine(result);
        return 0;
    }

    static string Run(string cmd, string png)
    {
        if (!SetThreadDesktop(desk)) return "error=SetThreadDesktop";
        Stopwatch sw = Stopwatch.StartNew();
        PROCESS_INFORMATION first;
        if (!Start(cmd, out first)) return "error=start " + Marshal.GetLastWin32Error();
        try
        {
            IntPtr window = IntPtr.Zero;
            while (sw.ElapsedMilliseconds < 10000)
            {
                List<IntPtr> w = Windows(first.dwProcessId);
                if (w.Count > 0) { window = w[0]; break; }
                Thread.Sleep(5);
            }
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
                if (t.StartsWith("Volume Mixer")) windows++;
                StringBuilder cls = new StringBuilder(256);
                GetClassNameW(w, cls, cls.Capacity);
                all.Add(cls + " '" + t + "'");
            }
            Console.Error.WriteLine("visible windows of the first copy: " + string.Join(", ", all.ToArray()));
            RECT wr;
            GetWindowRect(window, out wr);
            uint dpi = GetDpiForWindow(window);
            string title = "";
            if (window != IntPtr.Zero)
            {
                title = Text(window);
                Snapshot(window, png);
                PostMessage(window, WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            }
            bool closed = WaitForSingleObject(first.hProcess, 5000) == 0;
            return string.Format("window_ms={0} second_exit_ms={1} second_code={2} windows={3} closed={4} width={6} height={7} dpi={8} title={5}",
                windowMs, secondMs, secondCode, windows, closed ? 1 : 0, title, wr.Right - wr.Left, wr.Bottom - wr.Top, dpi);
        }
        finally
        {
            if (WaitForSingleObject(first.hProcess, 0) != 0) TerminateProcess(first.hProcess, 1);
            CloseHandle(first.hProcess);
            CloseHandle(first.hThread);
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
