// Bringing an app's window to the front, on the mixer's monitor (a double-click on its channel).
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace BetterMixer
{
    public static class AppWindow
    {
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumProc f, IntPtr l);
        delegate bool EnumProc(IntPtr hwnd, IntPtr l);
        [DllImport("user32.dll")] static extern int GetWindowThreadProcessId(IntPtr hwnd, out int pid);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int GetWindowTextLength(IntPtr hwnd);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder s, int max);
        [DllImport("user32.dll")] static extern bool GetWindowPlacement(IntPtr hwnd, ref Placement p);
        [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr hwnd, ref Placement p);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int value, int size);
        [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder name, ref int size);

        [StructLayout(LayoutKind.Sequential)]
        struct Rect { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        struct Placement
        {
            public int Length, Flags, ShowCmd;
            public Point MinPosition, MaxPosition;
            public Rect Normal;
        }

        const int GW_OWNER = 4, GWL_EXSTYLE = -20, WS_EX_TOOLWINDOW = 0x80, WS_EX_APPWINDOW = 0x40000;
        const int DWMWA_CLOAKED = 14, WPF_RESTORETOMAXIMIZED = 2;
        const int SW_SHOWNORMAL = 1, SW_SHOWMINIMIZED = 2, SW_SHOWMAXIMIZED = 3, SW_SHOWNOACTIVATE = 4, SW_RESTORE = 9;
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        // Tests only: a probe's window is a tool window, so it gets no taskbar button.
        internal static bool TakeToolWindows = false;

        // The window to bring: the top one (in z-order) that the taskbar would list, of the app's
        // processes and of the ones they came from with the same exe (a Chromium or Electron app
        // plays from a helper whose parent has the window); failing that, of any process running
        // the same exe. IntPtr.Zero when there is none (System Sounds, a background service).
        public static IntPtr Find(AppGroup g)
        {
            HashSet<int> pids = new HashSet<int>();
            HashSet<string> exes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Session s in g.Sessions)
            {
                if (s.Proc == null || s.Pid <= 0) continue;
                pids.Add(s.Pid);
                string exe = s.Proc.ExePath;
                if (exe.Length == 0) continue;
                exes.Add(exe);
                foreach (int a in s.Proc.Ancestors())
                {
                    if (!string.Equals(ExeOf(a), exe, StringComparison.OrdinalIgnoreCase)) break;
                    pids.Add(a);
                }
            }
            IntPtr w = TopWindow(pids);
            if (w != IntPtr.Zero || exes.Count == 0) return w;
            HashSet<int> same = new HashSet<int>();
            foreach (Process p in Process.GetProcesses())
                using (p)
                    if (!pids.Contains(p.Id) && exes.Contains(ExeOf(p.Id))) same.Add(p.Id);
            return TopWindow(same);
        }

        static IntPtr TopWindow(HashSet<int> pids)
        {
            IntPtr found = IntPtr.Zero;
            if (pids.Count == 0) return found;
            EnumWindows(delegate(IntPtr h, IntPtr l)
            {
                if (!Listed(h)) return true;
                if (OwnedBy(h, pids) || (ClassOf(h) == "ApplicationFrameWindow" && ChildOwnedBy(h, pids))) { found = h; return false; }
                return true;
            }, IntPtr.Zero);
            return found;
        }

        // As the taskbar lists windows: shown, not cloaked (another virtual desktop, a suspended
        // Store app), with a title, and either unowned and not a tool window, or marked for the taskbar.
        static bool Listed(IntPtr h)
        {
            if (!IsWindowVisible(h) || GetWindowTextLength(h) == 0) return false;
            int cloaked;
            if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked != 0) return false;
            int ex = GetWindowLong(h, GWL_EXSTYLE);
            if ((ex & WS_EX_APPWINDOW) != 0) return true;
            return GetWindow(h, GW_OWNER) == IntPtr.Zero && ((ex & WS_EX_TOOLWINDOW) == 0 || TakeToolWindows);
        }

        static bool OwnedBy(IntPtr h, HashSet<int> pids)
        {
            int pid;
            GetWindowThreadProcessId(h, out pid);
            return pids.Contains(pid);
        }

        // A Store app's window belongs to ApplicationFrameHost; the app's own window is inside it.
        static bool ChildOwnedBy(IntPtr frame, HashSet<int> pids)
        {
            bool yes = false;
            EnumChildWindows(frame, delegate(IntPtr c, IntPtr l) { yes = OwnedBy(c, pids); return !yes; }, IntPtr.Zero);
            return yes;
        }

        static string ClassOf(IntPtr h)
        {
            StringBuilder sb = new StringBuilder(64);
            GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        static string ExeOf(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return "";
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageNameW(h, 0, sb, ref size) ? sb.ToString() : "";
            }
            finally { CloseHandle(h); }
        }

        // Moves the window onto the screen `to` when it is on another one (keeping its size, as far
        // as it fits, and its place from the working area's corner), restores it when minimized, and,
        // with activate, brings it to the front. A maximized window is maximized there.
        public static void Bring(IntPtr w, Screen to, bool activate)
        {
            Placement p = new Placement();
            p.Length = Marshal.SizeOf(typeof(Placement));
            if (GetWindowPlacement(w, ref p))
            {
                bool minimized = IsIconic(w) || p.ShowCmd == SW_SHOWMINIMIZED;
                bool maximized = minimized ? (p.Flags & WPF_RESTORETOMAXIMIZED) != 0 : p.ShowCmd == SW_SHOWMAXIMIZED;
                Screen from = Screen.FromHandle(w);   // a minimized window's is where it was before
                bool move = from.DeviceName != to.DeviceName;
                if (move)
                {
                    // The normal position is in workspace coordinates: from the primary working area's corner.
                    bool tool = (GetWindowLong(w, GWL_EXSTYLE) & WS_EX_TOOLWINDOW) != 0;
                    Size shift = tool ? Size.Empty : (Size)Screen.PrimaryScreen.WorkingArea.Location - (Size)Screen.PrimaryScreen.Bounds.Location;
                    Rectangle normal = Rectangle.FromLTRB(p.Normal.Left, p.Normal.Top, p.Normal.Right, p.Normal.Bottom);
                    normal.Offset(shift.Width, shift.Height);
                    Rectangle r = PlaceOn(normal, from.WorkingArea, to.WorkingArea);
                    r.Offset(-shift.Width, -shift.Height);
                    p.Normal = new Rect { Left = r.Left, Top = r.Top, Right = r.Right, Bottom = r.Bottom };
                }
                if (move || minimized)
                {
                    // A maximized window is first put at its new normal place, then maximized on
                    // the screen it is on by then.
                    p.Flags = 0;
                    p.ShowCmd = activate && !maximized ? SW_SHOWNORMAL : SW_SHOWNOACTIVATE;
                    SetWindowPlacement(w, ref p);
                    if (maximized) ShowWindow(w, SW_SHOWMAXIMIZED);
                }
            }
            else if (IsIconic(w)) ShowWindow(w, SW_RESTORE);
            if (activate) SetForegroundWindow(w);
        }

        // The rectangle r (on the working area `from`) moved to the working area `to`: the same
        // distance from its top-left corner, shrunk to fit and kept inside it.
        public static Rectangle PlaceOn(Rectangle r, Rectangle from, Rectangle to)
        {
            int w = Math.Min(r.Width, to.Width), h = Math.Min(r.Height, to.Height);
            int x = to.X + (r.X - from.X), y = to.Y + (r.Y - from.Y);
            x = Math.Max(to.X, Math.Min(x, to.Right - w));
            y = Math.Max(to.Y, Math.Min(y, to.Bottom - h));
            return new Rectangle(x, y, w, h);
        }
    }
}
