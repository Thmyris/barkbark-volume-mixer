// BarkBark Volume Mixer: a replacement for the Windows 10 Volume Mixer (SndVol.exe).
//
// When installed in place of SndVol.exe (install.ps1), Windows starts this program with SndVol's
// path and switches as arguments, which are ignored, and every way of opening the old mixer opens
// this one. Only one copy runs per desktop; starting it again brings its window to the front, also
// when the window was closed to the tray icon. "/tray" (what "Start with Windows" runs) starts it
// with only the tray icon showing, and does nothing when a copy is already running.
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle(BarkBarkMixer.App.Name)]
[assembly: AssemblyProduct(BarkBarkMixer.App.Name)]
[assembly: AssemblyCompany("Thmyris")]
[assembly: AssemblyVersion(BarkBarkMixer.App.Version + ".0.0")]
[assembly: AssemblyFileVersion(BarkBarkMixer.App.Version + ".0.0")]
[assembly: AssemblyInformationalVersion(BarkBarkMixer.App.Version)]

namespace BarkBarkMixer
{

    static class Program
    {
        const string MutexName = @"Local\BarkBarkVolumeMixer.SingleInstance";
        static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        const int ASFW_ANY = -1;

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")]
        static extern IntPtr GetThreadDesktop(int threadId);
        [DllImport("kernel32.dll")]
        static extern int GetCurrentThreadId();
        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern bool GetUserObjectInformationW(IntPtr obj, int index, StringBuilder info, int length, out int needed);
        const int UOI_NAME = 2;

        // "Default" for the normal desktop. A copy on another desktop (the tests run one on a
        // desktop that is never shown) could not show its window here, so each desktop gets its own.
        static string DesktopName()
        {
            StringBuilder sb = new StringBuilder(256);
            int needed;
            if (GetUserObjectInformationW(GetThreadDesktop(GetCurrentThreadId()), UOI_NAME, sb, sb.Capacity * 2, out needed) && sb.Length > 0)
                return sb.ToString();
            return "Default";
        }

        [STAThread]
        static int Main(string[] args)
        {
            bool hidden = Array.Exists(args, delegate(string a) { return string.Equals(a, Startup.HiddenArg, StringComparison.OrdinalIgnoreCase); });
            Mutex mutex = null;
            try
            {
                bool created;
                try { mutex = new Mutex(true, MutexName + "." + DesktopName(), out created); }
                catch (UnauthorizedAccessException) { created = true; }   // held by an elevated copy; run on our own
                if (!created && hidden) return 0;
                if (!created)
                {
                    // Let the running copy take the foreground (it may, since the user just started us).
                    // A broadcast reaches only the windows on this desktop.
                    AllowSetForegroundWindow(ASFW_ANY);
                    PostMessage(HWND_BROADCAST, MixerForm.ShowMessage, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }

                // The tests point this at a scratch folder, so they never touch the user's saved position.
                string dataDir = Environment.GetEnvironmentVariable("BARKBARKVOLUMEMIXER_DATA");
                if (!string.IsNullOrEmpty(dataDir)) MixerForm.DataDir = dataDir;

                SetProcessDPIAware();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate(object s, ThreadExceptionEventArgs e) { Log.Write(e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs e)
                {
                    Exception ex = e.ExceptionObject as Exception;
                    if (ex != null) Log.Write(ex);
                };
                MixerForm form = new MixerForm();
                form.StartHidden = hidden;
                Application.Run(form);
                return 0;
            }
            finally
            {
                if (mutex != null) mutex.Dispose();
            }
        }
    }
}
