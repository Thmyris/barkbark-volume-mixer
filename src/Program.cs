// Better Volume Mixer: a replacement for the Windows 10 Volume Mixer (SndVol.exe).
//
// Arguments are ignored. When installed in place of SndVol.exe (install.ps1), Windows starts this
// program with SndVol's path and switches as arguments, and every way of opening the old mixer
// opens this one. Only one copy runs; starting it again brings the open window to the front.
using System;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("Volume Mixer")]
[assembly: AssemblyProduct("Better Volume Mixer")]
[assembly: AssemblyVersion("1.0.0.0")]
[assembly: AssemblyFileVersion("1.0.0.0")]

namespace BetterMixer
{
    static class Program
    {
        const string MutexName = @"Local\BetterVolumeMixer.SingleInstance";
        static readonly IntPtr HWND_BROADCAST = new IntPtr(0xFFFF);
        const int ASFW_ANY = -1;

        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")]
        static extern bool PostMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);
        [DllImport("user32.dll")]
        static extern bool AllowSetForegroundWindow(int pid);

        [STAThread]
        static int Main(string[] args)
        {
            Mutex mutex = null;
            try
            {
                bool created;
                try { mutex = new Mutex(true, MutexName, out created); }
                catch (UnauthorizedAccessException) { created = true; }   // held by an elevated copy; run on our own
                if (!created)
                {
                    // Let the running copy take the foreground (it may, since the user just started us).
                    AllowSetForegroundWindow(ASFW_ANY);
                    PostMessage(HWND_BROADCAST, MixerForm.ShowMessage, IntPtr.Zero, IntPtr.Zero);
                    return 0;
                }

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
                Application.Run(new MixerForm());
                return 0;
            }
            finally
            {
                if (mutex != null) mutex.Dispose();
            }
        }
    }
}
