// "Start with Windows": a value under HKCU\...\Run that starts this exe hidden in the tray when the
// user signs in. Task Manager's Startup tab can switch such a value off without removing it; it
// keeps that under Explorer\StartupApproved\Run, as a binary value whose first byte is odd when off.
using System;
using Microsoft.Win32;

namespace BarkBarkMixer
{
    public static class Startup
    {
        public const string HiddenArg = "/tray";
        public const string ValueName = "BarkBarkVolumeMixer";
        // Under HKEY_CURRENT_USER. The tests point these at scratch keys.
        public static string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        public static string ApprovedKey = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run";

        public static string Command(string exe) { return "\"" + exe + "\" " + HiddenArg; }

        // On when Windows will start this exe at sign-in. A value that starts another copy of the
        // program, or that Task Manager switched off, counts as off.
        public static bool IsOn(string exe)
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
            {
                string v = k != null ? k.GetValue(ValueName) as string : null;
                if (!string.Equals(v, Command(exe), StringComparison.OrdinalIgnoreCase)) return false;
            }
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ApprovedKey))
            {
                byte[] state = k != null ? k.GetValue(ValueName) as byte[] : null;
                return state == null || state.Length == 0 || (state[0] & 1) == 0;
            }
        }

        // Also clears Task Manager's switch for it, so turning it on here is never overruled there.
        public static void Set(string exe, bool on)
        {
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
            {
                if (on) k.SetValue(ValueName, Command(exe));
                else k.DeleteValue(ValueName, false);
            }
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(ApprovedKey, true))
                if (k != null) k.DeleteValue(ValueName, false);
        }
    }
}
