// Updates from the app's releases on GitHub, as BBVideoCutter does: the latest release is looked
// up (once a day from the tray, or from "Check for updates"), and a newer one is installed only
// when asked to. An installed copy downloads the installer and runs it silently; a portable copy
// downloads the zip and swaps its exe. Either way a hidden PowerShell helper waits for the mixer
// to close, does the work, and starts it again.
//
// The repository is private: GitHub answers an anonymous request for its releases with "not
// found", so the lookup and the download then go again with the token of the GitHub CLI
// ("gh auth token"), which works on a machine signed in to it.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Web.Script.Serialization;

namespace BetterMixer
{
    public static class Updater
    {
        public const string Repo = "Thmyris/better-volume-mixer";
        public const string SetupAsset = "BetterVolumeMixer-Setup.exe";
        public const string PortableAsset = "BetterVolumeMixer-Portable.zip";
        public const string ExeName = "BetterVolumeMixer.exe";
        public static readonly TimeSpan CheckEvery = TimeSpan.FromHours(24);

        // The API's address; the tests point it at a local server (BETTERVOLUMEMIXER_UPDATE_API).
        public static string ApiBase = Environment.GetEnvironmentVariable("BETTERVOLUMEMIXER_UPDATE_API") ?? "https://api.github.com";
        // Where a token comes from when GitHub wants one; the tests replace it.
        public static Func<string> TokenSource = GhToken;
        static string token;   // once one was needed, for the download too

        public sealed class Asset { public string Name = "", ApiUrl = "", BrowserUrl = ""; public long Size; }

        public sealed class Release
        {
            public string Tag = "", Notes = "", PageUrl = "";
            public List<Asset> Assets = new List<Asset>();
            public string Version { get { return Tag.TrimStart('v', 'V'); } }

            public Asset Find(string name)
            {
                foreach (Asset a in Assets) if (string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase)) return a;
                return null;
            }
        }

        // The latest release. Throws (WebException, IOException) when it cannot be had.
        public static Release FetchLatest()
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            string url = ApiBase.TrimEnd('/') + "/repos/" + Repo + "/releases/latest";
            string json;
            try { json = GetText(url, token); }
            catch (WebException ex)
            {
                HttpWebResponse r = ex.Response as HttpWebResponse;
                if (r == null || token != null || (r.StatusCode != HttpStatusCode.NotFound && r.StatusCode != HttpStatusCode.Unauthorized)) throw;
                // Private: only a signed-in request sees it.
                token = TokenSource();
                if (string.IsNullOrEmpty(token))
                    throw new IOException("GitHub shows no release to this computer. The repository is private: sign in with the GitHub CLI (gh auth login) to get updates.");
                try { json = GetText(url, token); }
                catch (WebException again)
                {
                    HttpWebResponse r2 = again.Response as HttpWebResponse;
                    if (r2 != null && r2.StatusCode == HttpStatusCode.NotFound) throw new IOException("No release has been published yet.");
                    throw;
                }
            }
            return Parse(json);
        }

        public static Release Parse(string json)
        {
            Dictionary<string, object> d = new JavaScriptSerializer().DeserializeObject(json) as Dictionary<string, object>;
            if (d == null) throw new IOException("GitHub's answer is not a release.");
            Release r = new Release { Tag = Str(d, "tag_name"), Notes = Str(d, "body").Trim(), PageUrl = Str(d, "html_url") };
            if (VersionOf(r.Tag) == null) throw new IOException("GitHub's answer names no version.");
            object assets;
            if (d.TryGetValue("assets", out assets) && assets is IEnumerable)
                foreach (object o in (IEnumerable)assets)
                {
                    Dictionary<string, object> a = o as Dictionary<string, object>;
                    if (a == null) continue;
                    object size;
                    a.TryGetValue("size", out size);
                    r.Assets.Add(new Asset { Name = Str(a, "name"), ApiUrl = Str(a, "url"), BrowserUrl = Str(a, "browser_download_url"),
                                             Size = size is int ? (int)size : size is long ? (long)size : 0 });
                }
            return r;
        }

        static string Str(Dictionary<string, object> d, string key)
        {
            object v;
            return d.TryGetValue(key, out v) && v != null ? v.ToString() : "";
        }

        // (1, 2) for "v1.2"; trailing zeros dropped, so 1.0 equals 1. Null without a number.
        public static List<int> VersionOf(string text)
        {
            text = (text ?? "").Trim().TrimStart('v', 'V');
            List<int> parts = new List<int>();
            foreach (string p in text.Split('.'))
            {
                int n;
                if (!int.TryParse(p, NumberStyles.None, CultureInfo.InvariantCulture, out n)) break;
                parts.Add(n);
            }
            if (parts.Count == 0) return null;
            while (parts.Count > 1 && parts[parts.Count - 1] == 0) parts.RemoveAt(parts.Count - 1);
            return parts;
        }

        public static bool IsNewer(string tag, string current)
        {
            List<int> a = VersionOf(tag), b = VersionOf(current);
            if (a == null || b == null) return false;
            for (int i = 0; i < Math.Max(a.Count, b.Count); i++)
            {
                int x = i < a.Count ? a[i] : 0, y = i < b.Count ? b[i] : 0;
                if (x != y) return x > y;
            }
            return false;
        }

        // The installer's copy has Inno Setup's uninstaller next to it; a portable copy has none.
        public static bool Installed(string appDir) { return File.Exists(Path.Combine(appDir, "unins000.exe")); }

        // A copy in the source tree (bin next to src): updated with git and build.ps1, not by itself.
        public static bool InSourceTree(string appDir)
        {
            string up = Path.GetDirectoryName(appDir.TrimEnd('\\'));
            return up != null && File.Exists(Path.Combine(up, "build.ps1")) && Directory.Exists(Path.Combine(up, "src"));
        }

        // Saves the asset to folder; report gets the share done (0-1). Returns the file's path.
        public static string Download(Asset a, string folder, Action<double> report)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, a.Name);
            // A private repository's files come through the API, with the token.
            HttpWebRequest req = Request(token != null ? a.ApiUrl : a.BrowserUrl, token);
            req.Accept = "application/octet-stream";
            long done = 0;
            using (WebResponse resp = req.GetResponse())
            using (Stream src = resp.GetResponseStream())
            using (FileStream dst = File.Create(path))
            {
                long total = resp.ContentLength > 0 ? resp.ContentLength : a.Size;
                byte[] buf = new byte[1 << 16];
                int n;
                while ((n = src.Read(buf, 0, buf.Length)) > 0)
                {
                    dst.Write(buf, 0, n);
                    done += n;
                    if (report != null && total > 0) report((double)done / total);
                }
            }
            if (a.Size > 0 && done != a.Size) throw new IOException("The download is incomplete (" + done + " of " + a.Size + " bytes).");
            return path;
        }

        static string GetText(string url, string auth)
        {
            HttpWebRequest req = Request(url, auth);
            req.Accept = "application/vnd.github+json";
            using (WebResponse resp = req.GetResponse())
            using (StreamReader r = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                return r.ReadToEnd();
        }

        static HttpWebRequest Request(string url, string auth)
        {
            HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
            req.UserAgent = "BetterVolumeMixer/" + App.Version;
            req.Timeout = 30000;
            req.ReadWriteTimeout = 30000;
            if (!string.IsNullOrEmpty(auth)) req.Headers["Authorization"] = "Bearer " + auth;
            return req;
        }

        // The GitHub CLI's token, or null (not installed, not signed in). No window.
        static string GhToken()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("gh", "auth token");
                psi.UseShellExecute = false;
                psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string t = p.StandardOutput.ReadToEnd().Trim();
                    if (!p.WaitForExit(5000)) { try { p.Kill(); } catch { } return null; }
                    return p.ExitCode == 0 && t.Length > 0 ? t : null;
                }
            }
            catch (Exception) { return null; }
        }

        static string Ps(string s) { return "'" + (s ?? "").Replace("'", "''") + "'"; }

        // PowerShell that waits for the mixer (pid) to exit, then runs the installer setup silently
        // (it starts the mixer again itself: /RELAUNCH=1), or puts newExe in place of the portable
        // copy's exe in appDir (the old one back if that fails) and starts it. A small window shows
        // it working; visible=false makes it transparent (tests), relaunch=false skips the start.
        public static string HelperScript(int pid, string appDir, string setup, string newExe, string version, bool relaunch, bool visible)
        {
            StringBuilder s = new StringBuilder();
            s.AppendLine("$ErrorActionPreference = 'Stop'");
            s.AppendLine("$form = $null");
            s.AppendLine("try {");
            s.AppendLine("    Add-Type -AssemblyName System.Windows.Forms, System.Drawing");
            s.AppendLine("    Add-Type -Name Win -Namespace BVM -MemberDefinition '[DllImport(\"user32.dll\")] public static extern bool ShowWindow(System.IntPtr h, int n);'");
            s.AppendLine("    $form = New-Object System.Windows.Forms.Form");
            s.AppendLine("    $form.Text = " + Ps(App.Name));
            s.AppendLine("    $form.FormBorderStyle = 'FixedDialog'");
            s.AppendLine("    $form.ControlBox = $false");
            s.AppendLine("    $form.StartPosition = 'CenterScreen'");
            s.AppendLine("    $form.ClientSize = New-Object System.Drawing.Size(380, 92)");
            s.AppendLine("    $form.Opacity = " + (visible ? "1" : "0"));
            s.AppendLine("    $label = New-Object System.Windows.Forms.Label");
            s.AppendLine("    $label.SetBounds(16, 16, 348, 22)");
            s.AppendLine("    $label.Text = 'Waiting for the mixer to close...'");
            s.AppendLine("    $bar = New-Object System.Windows.Forms.ProgressBar");
            s.AppendLine("    $bar.SetBounds(16, 48, 348, 24)");
            s.AppendLine("    $bar.Style = 'Marquee'");
            s.AppendLine("    $form.Controls.Add($label)");
            s.AppendLine("    $form.Controls.Add($bar)");
            s.AppendLine("    $script:done = $false");
            s.AppendLine("    $form.Add_FormClosing({ if (-not $script:done) { $_.Cancel = $true } })");
            s.AppendLine("    [void][BVM.Win]::ShowWindow($form.Handle, 4)");   // shown without taking the keyboard
            s.AppendLine("} catch { $form = $null }");
            s.AppendLine("function Pump { if ($form) { try { [System.Windows.Forms.Application]::DoEvents() } catch {} } }");
            s.AppendLine("function Say($t) { if ($form) { try { $label.Text = $t } catch {}; Pump } }");
            s.AppendLine("function Done { if ($form) { $script:done = $true; try { $form.Close() } catch {} } }");
            s.AppendLine("while (Get-Process -Id " + pid + " -ErrorAction SilentlyContinue) { Pump; Start-Sleep -Milliseconds 50 }");
            s.AppendLine("Say " + Ps("Installing version " + version + "..."));
            if (setup != null)
            {
                string args = "'/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART'" + (relaunch ? ",'/RELAUNCH=1'" : "");
                s.AppendLine("$setup = Start-Process -PassThru -FilePath " + Ps(setup) + " -ArgumentList " + args);
                s.AppendLine("while (-not $setup.HasExited) { Pump; Start-Sleep -Milliseconds 50 }");
                s.AppendLine("Done");
                return s.ToString();
            }
            s.AppendLine("$exe = Join-Path " + Ps(appDir) + " " + Ps(ExeName));
            s.AppendLine("$old = $exe + '.old'");
            s.AppendLine("try {");
            s.AppendLine("    if (Test-Path -LiteralPath $old) { Remove-Item -LiteralPath $old -Force }");
            s.AppendLine("    if (Test-Path -LiteralPath $exe) { Rename-Item -LiteralPath $exe -NewName ($(Split-Path -Leaf $exe) + '.old') }");
            s.AppendLine("    Copy-Item -LiteralPath " + Ps(newExe) + " -Destination $exe -Force");
            s.AppendLine("    Remove-Item -LiteralPath $old -Force -ErrorAction SilentlyContinue");
            s.AppendLine("} catch {");
            s.AppendLine("    if ((Test-Path -LiteralPath $old) -and -not (Test-Path -LiteralPath $exe)) { Rename-Item -LiteralPath $old -NewName (Split-Path -Leaf $exe) }");
            s.AppendLine("}");
            s.AppendLine("Remove-Item -LiteralPath " + Ps(Path.GetDirectoryName(Path.GetDirectoryName(newExe))) + " -Recurse -Force -ErrorAction SilentlyContinue");
            if (relaunch) s.AppendLine("Say 'Starting the mixer...'; Start-Process -FilePath $exe");
            s.AppendLine("Done");
            return s.ToString();
        }

        // Starts the helper with no window, out of any job the mixer runs in (which could end it
        // with the mixer).
        public static void LaunchHelper(string script)
        {
            string cmd = "powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -WindowStyle Hidden -File \"" + script + "\"";
            if (!Start(cmd, CREATE_NO_WINDOW | CREATE_BREAKAWAY_FROM_JOB) && !Start(cmd, CREATE_NO_WINDOW))
                throw new IOException("Could not start the update helper (Windows error " + System.Runtime.InteropServices.Marshal.GetLastWin32Error() + ").");
        }

        const uint CREATE_NO_WINDOW = 0x08000000, CREATE_BREAKAWAY_FROM_JOB = 0x01000000;

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        struct STARTUPINFO
        {
            public int cb; public string lpReserved, lpDesktop, lpTitle;
            public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
            public short wShowWindow, cbReserved2; public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
        }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        struct PROCESS_INFORMATION { public IntPtr hProcess, hThread; public int dwProcessId, dwThreadId; }
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode, SetLastError = true)]
        static extern bool CreateProcessW(string app, StringBuilder cmd, IntPtr pa, IntPtr ta, bool inherit, uint flags,
            IntPtr env, string dir, ref STARTUPINFO si, out PROCESS_INFORMATION pi);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);

        static bool Start(string cmd, uint flags)
        {
            STARTUPINFO si = new STARTUPINFO();
            si.cb = System.Runtime.InteropServices.Marshal.SizeOf(typeof(STARTUPINFO));
            PROCESS_INFORMATION pi;
            if (!CreateProcessW(null, new StringBuilder(cmd), IntPtr.Zero, IntPtr.Zero, false, flags, IntPtr.Zero, null, ref si, out pi)) return false;
            CloseHandle(pi.hThread);
            CloseHandle(pi.hProcess);
            return true;
        }
    }
}
