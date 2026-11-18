// What the mixer shows for an app: its name, its icon, and whether its process still runs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace BarkBarkMixer
{
    // One process that owns audio sessions. Holds a process handle, so a reused PID is never
    // mistaken for the old process.
    public sealed class ProcInfo : IDisposable
    {
        public readonly int Pid;
        public readonly string ExePath;       // "" when Windows does not tell us
        public readonly string Description;   // the exe's file description, else its name
        IntPtr handle;
        readonly bool missing;                // no process has this PID

        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, SYNCHRONIZE = 0x00100000;
        const int ERROR_INVALID_PARAMETER = 87;

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll")]
        static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageNameW(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll")]
        static extern bool GetProcessTimes(IntPtr h, out long created, out long exited, out long kernel, out long user);
        [DllImport("ntdll.dll")]
        static extern int NtQueryInformationProcess(IntPtr h, int infoClass, ref ProcessBasicInformation info, int size, out int returned);

        [StructLayout(LayoutKind.Sequential)]
        struct ProcessBasicInformation
        {
            public IntPtr ExitStatus, PebBaseAddress, AffinityMask, BasePriority, UniqueProcessId, InheritedFromUniqueProcessId;
        }

        [DllImport("ntdll.dll")]
        static extern int NtQueryInformationProcess(IntPtr h, int infoClass, IntPtr buffer, int size, out int returned);
        [DllImport("psapi.dll", SetLastError = true)]
        static extern bool EnumProcessModulesEx(IntPtr h, [Out] IntPtr[] modules, int size, out int needed, int filter);
        [DllImport("psapi.dll", CharSet = CharSet.Unicode)]
        static extern int GetModuleBaseNameW(IntPtr h, IntPtr module, StringBuilder name, int size);
        const uint PROCESS_QUERY_INFORMATION = 0x0400, PROCESS_VM_READ = 0x0010;

        List<int> ancestors;
        string role;                    // null until known; see Role()
        int roleCheckedAt;

        public ProcInfo(int pid)
        {
            Pid = pid;
            handle = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION | SYNCHRONIZE, false, pid);
            missing = handle == IntPtr.Zero && Marshal.GetLastWin32Error() == ERROR_INVALID_PARAMETER;
            ExePath = "";
            if (handle != IntPtr.Zero)
            {
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageNameW(handle, 0, sb, ref size)) ExePath = sb.ToString();
            }
            Description = Describe(pid, ExePath);
        }

        // False once the process has exited. A process we may not open counts as running;
        // its sessions still leave when Windows expires them.
        public bool Alive
        {
            get
            {
                if (missing) return false;
                return handle == IntPtr.Zero || WaitForSingleObject(handle, 0) != 0;
            }
        }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) CloseHandle(handle);
            handle = IntPtr.Zero;
        }

        // The processes that started this one: parent, grandparent, and so on, as far as they still
        // run and may be opened. A parent PID that now belongs to a process younger than its child
        // was reused, and ends the line. Worked out once, on first use.
        public List<int> Ancestors()
        {
            if (ancestors != null) return ancestors;
            ancestors = new List<int>();
            long childCreated;
            int pid;
            if (handle == IntPtr.Zero || !Times(handle, out childCreated) || !Parent(handle, out pid)) return ancestors;
            for (int depth = 0; depth < 32 && pid > 4; depth++)
            {
                IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) break;
                try
                {
                    long created;
                    int parent;
                    if (!Times(h, out created) || created > childCreated || !Parent(h, out parent)) break;
                    ancestors.Add(pid);
                    childCreated = created;
                    pid = parent;
                }
                finally { CloseHandle(h); }
            }
            return ancestors;
        }

        // What this process plays, for telling apart two channels of one app (Discord's app sounds
        // and its voice): "sounds" for a Chromium/Electron audio service (its command line has
        // --utility-sub-type=audio.mojom.AudioService), "voice" for a process that loaded a module
        // with "voice" in its name (discord_voice.node), "" when neither. Neither depends on the
        // app's folder or version, so it holds across updates. Modules can load later, so "" is
        // checked again after 5 seconds; a role once found is kept.
        public string Role()
        {
            if (role != null && (role.Length > 0 || unchecked(Environment.TickCount - roleCheckedAt) < 5000)) return role;
            roleCheckedAt = Environment.TickCount;
            role = "";
            if (handle == IntPtr.Zero) return role;
            string cmd = CommandLine(handle);
            if (cmd.IndexOf("--utility-sub-type=audio.mojom.AudioService", StringComparison.OrdinalIgnoreCase) >= 0) role = "sounds";
            else if (HasModule(Pid, "voice")) role = "voice";
            return role;
        }

        // What the exe was started with after its own path: the script for python.exe
        // ("C:\tools\tool.py --flag"). "" when there is nothing or it may not be read. Read once.
        public string Arguments
        {
            get
            {
                if (arguments == null) arguments = handle == IntPtr.Zero ? "" : AfterExe(CommandLine(handle));
                return arguments;
            }
        }
        string arguments;

        // The exe of the process that started this one, while it still runs; "" otherwise.
        public string ParentPath
        {
            get
            {
                if (parentPath != null) return parentPath;
                parentPath = "";
                if (Ancestors().Count == 0) return parentPath;
                IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, ancestors[0]);
                if (h == IntPtr.Zero) return parentPath;
                try
                {
                    StringBuilder sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (QueryFullProcessImageNameW(h, 0, sb, ref size)) parentPath = sb.ToString();
                }
                finally { CloseHandle(h); }
                return parentPath;
            }
        }
        string parentPath;

        public int ParentPid { get { return Ancestors().Count > 0 ? ancestors[0] : 0; } }

        // A command line without its first part (the exe, quoted or not).
        internal static string AfterExe(string cmd)
        {
            cmd = cmd.Trim();
            int end;
            if (cmd.StartsWith("\""))
            {
                end = cmd.IndexOf('"', 1);
                end = end < 0 ? cmd.Length : end + 1;
            }
            else
            {
                end = cmd.IndexOfAny(new char[] { ' ', '\t' });
                if (end < 0) end = cmd.Length;
            }
            return cmd.Substring(end).Trim();
        }

        // ProcessCommandLineInformation (Windows 8.1 and later): a UNICODE_STRING and its text.
        static string CommandLine(IntPtr h)
        {
            int size = 4096, returned;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    int status = NtQueryInformationProcess(h, 60, buf, size, out returned);
                    if (status == 0)
                    {
                        int len = Marshal.ReadInt16(buf) & 0xFFFF;
                        IntPtr text = Marshal.ReadIntPtr(buf, IntPtr.Size);
                        return text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text, len / 2);
                    }
                    if (returned <= size) return "";
                    size = returned;
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
            return "";
        }

        static bool HasModule(int pid, string part)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_INFORMATION | PROCESS_VM_READ, false, pid);
            if (h == IntPtr.Zero) return false;
            try
            {
                IntPtr[] mods = new IntPtr[1024];
                int needed;
                if (!EnumProcessModulesEx(h, mods, mods.Length * IntPtr.Size, out needed, 3)) return false;   // LIST_MODULES_ALL
                int n = Math.Min(mods.Length, needed / IntPtr.Size);
                StringBuilder sb = new StringBuilder(260);
                for (int i = 0; i < n; i++)
                {
                    sb.Length = 0;
                    if (GetModuleBaseNameW(h, mods[i], sb, sb.Capacity) > 0 &&
                        sb.ToString().IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0) return true;
                }
                return false;
            }
            finally { CloseHandle(h); }
        }

        static bool Times(IntPtr h, out long created)
        {
            long exited, kernel, user;
            return GetProcessTimes(h, out created, out exited, out kernel, out user);
        }

        static bool Parent(IntPtr h, out int pid)
        {
            ProcessBasicInformation info = new ProcessBasicInformation();
            int returned;
            pid = 0;
            if (NtQueryInformationProcess(h, 0, ref info, Marshal.SizeOf(typeof(ProcessBasicInformation)), out returned) != 0) return false;
            pid = info.InheritedFromUniqueProcessId.ToInt32();
            return true;
        }

        [DllImport("version.dll", CharSet = CharSet.Unicode)]
        static extern int GetFileVersionInfoSizeW(string file, IntPtr unused);
        [DllImport("version.dll", CharSet = CharSet.Unicode)]
        static extern bool GetFileVersionInfoW(string file, int unused, int size, byte[] data);
        [DllImport("version.dll", CharSet = CharSet.Unicode)]
        static extern bool VerQueryValueW(byte[] block, string sub, out IntPtr value, out int len);

        // A version string from any language block the exe lists. .NET reads only one, so it finds
        // no description in some exes (nvcontainer.exe) where Windows' mixer does ("NVIDIA Container").
        static string VersionString(string exe, string name)
        {
            int size = GetFileVersionInfoSizeW(exe, IntPtr.Zero);
            if (size <= 0) return "";
            byte[] data = new byte[size];
            IntPtr p;
            int len;
            if (!GetFileVersionInfoW(exe, 0, size, data) || !VerQueryValueW(data, @"\VarFileInfo\Translation", out p, out len)) return "";
            for (int i = 0; i + 4 <= len; i += 4)
            {
                int lang = Marshal.ReadInt16(p, i) & 0xFFFF, codepage = Marshal.ReadInt16(p, i + 2) & 0xFFFF;
                IntPtr s;
                int n;
                string sub = string.Format(@"\StringFileInfo\{0:x4}{1:x4}\{2}", lang, codepage, name);
                if (VerQueryValueW(data, sub, out s, out n) && n > 1)
                {
                    string v = Marshal.PtrToStringUni(s, n - 1).Trim();
                    if (v.Length > 0) return v;
                }
            }
            return "";
        }

        // A Store app's package name ("WhatsApp"), else the exe's description, else its file name.
        static string Describe(int pid, string exe)
        {
            if (exe.Length > 0)
            {
                string root = Package.Root(exe);
                string packaged = root != null ? Package.DisplayName(root) : null;
                if (!string.IsNullOrEmpty(packaged)) return packaged;
                try
                {
                    FileVersionInfo fv = FileVersionInfo.GetVersionInfo(exe);
                    string d = (fv.FileDescription ?? "").Trim();
                    if (d.Length == 0) d = (fv.ProductName ?? "").Trim();
                    if (d.Length == 0) d = VersionString(exe, "FileDescription");
                    if (d.Length == 0) d = VersionString(exe, "ProductName");
                    if (d.Length > 0) return d;
                }
                catch { }
                return Path.GetFileNameWithoutExtension(exe);
            }
            try { using (Process p = Process.GetProcessById(pid)) return p.ProcessName; }
            catch { return "Process " + pid; }
        }
    }

    // ProcInfo per PID, renewed when a PID turns out to belong to a new process.
    public sealed class ProcCache : IDisposable
    {
        readonly Dictionary<int, ProcInfo> byPid = new Dictionary<int, ProcInfo>();

        public ProcInfo Get(int pid)
        {
            ProcInfo p;
            if (byPid.TryGetValue(pid, out p))
            {
                if (p.Alive) return p;
                p.Dispose();
            }
            p = new ProcInfo(pid);
            byPid[pid] = p;
            return p;
        }

        // Drops every entry whose PID is not in keep.
        public void Prune(HashSet<int> keep)
        {
            List<int> gone = new List<int>();
            foreach (KeyValuePair<int, ProcInfo> kv in byPid) if (!keep.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (int pid in gone)
            {
                byPid[pid].Dispose();
                byPid.Remove(pid);
            }
        }

        public void Dispose()
        {
            foreach (ProcInfo p in byPid.Values) p.Dispose();
            byPid.Clear();
        }
    }

    // Store (MSIX) packages: the folder an exe's package lives in, and the package's display name.
    public static class Package
    {
        static readonly Dictionary<string, string> names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // The folder holding AppxManifest.xml for the exe's package (the exe may sit in a subfolder),
        // or null for an exe that is not in a package.
        public static string Root(string exe)
        {
            try
            {
                string dir = Path.GetDirectoryName(exe);
                for (int i = 0; i < 4 && !string.IsNullOrEmpty(dir); i++)
                {
                    if (File.Exists(Path.Combine(dir, "AppxManifest.xml"))) return dir;
                    dir = Path.GetDirectoryName(dir);
                }
            }
            catch { }
            return null;
        }

        // <Properties><DisplayName> of the package, resolved when it is an "ms-resource:" reference.
        // Null when there is none or it cannot be resolved.
        public static string DisplayName(string root)
        {
            string cached;
            if (names.TryGetValue(root, out cached)) return cached;
            string result = null;
            try
            {
                string xml = File.ReadAllText(Path.Combine(root, "AppxManifest.xml"));
                Match m = Regex.Match(xml, @"<Properties>.*?<DisplayName>\s*([^<]+?)\s*</DisplayName>", RegexOptions.Singleline);
                if (m.Success)
                {
                    string v = System.Net.WebUtility.HtmlDecode(m.Groups[1].Value);
                    if (!v.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) result = v;
                    else
                    {
                        Match id = Regex.Match(xml, "<Identity[^>]*\\sName=\"([^\"]+)\"");
                        if (id.Success) result = ResolveResource(Path.GetFileName(root), id.Groups[1].Value, v.Substring(12));
                    }
                }
            }
            catch { result = null; }
            names[root] = result;
            return result;
        }

        // "ms-resource:AppName", "ms-resource:/Resources/AppName" and "ms-resource://Name/Resources/AppName"
        // all name a string in the package's resources.
        static string ResolveResource(string fullName, string name, string key)
        {
            string[] uris = key.StartsWith("//") ? new string[] { "ms-resource:" + key }
                : key.StartsWith("/") ? new string[] { "ms-resource://" + name + key }
                : new string[] { "ms-resource://" + name + "/resources/" + key, "ms-resource://" + name + "/" + key };
            foreach (string u in uris)
            {
                string r = Names.Resolve("@{" + fullName + "?" + u + "}");
                if (r.Length > 0) return r;
            }
            return null;
        }
    }

    public static class Names
    {
        [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
        static extern int SHLoadIndirectString(string source, StringBuilder output, int size, IntPtr reserved);

        static readonly Dictionary<string, string> resolved = new Dictionary<string, string>();

        // Resolves "@file,-id" and "@{package?ms-resource://...}" strings; returns others as they are,
        // and "" when an indirect string cannot be resolved.
        public static string Resolve(string s)
        {
            if (string.IsNullOrEmpty(s)) return "";
            s = s.Trim();
            if (!s.StartsWith("@")) return s;
            string r;
            if (resolved.TryGetValue(s, out r)) return r;
            StringBuilder sb = new StringBuilder(512);
            r = SHLoadIndirectString(s, sb, sb.Capacity, IntPtr.Zero) == 0 ? sb.ToString().Trim() : "";
            if (resolved.Count < 1000) resolved[s] = r;
            return r;
        }
    }

    // Loads icons as bitmaps at a given pixel size and caches them. Sources:
    //   "path"            a session icon path: "file,index", "@file,-resid", or an .ico file
    //   "exe:<exe path>"  the icon of an exe, else its package logo (Store apps), else a generic one
    public sealed class IconCache : IDisposable
    {
        readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        static extern uint PrivateExtractIconsW(string file, int index, int cx, int cy, IntPtr[] icons, int[] ids, uint count, uint flags);
        [DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr h);

        public Bitmap Get(string source, int size)
        {
            if (string.IsNullOrEmpty(source)) source = "exe:";
            string key = size + "|" + source;
            Bitmap b;
            if (cache.TryGetValue(key, out b)) return b;
            b = null;
            try
            {
                if (source.StartsWith("exe:")) b = FromExe(source.Substring(4), size);
                else b = FromIconPath(source, size);
            }
            catch { b = null; }
            if (b == null) b = Generic(size);
            cache[key] = b;
            return b;
        }

        static Bitmap FromIconPath(string path, int size)
        {
            string file = path.Trim();
            if (file.StartsWith("@")) file = file.Substring(1);
            int index = 0;
            int comma = file.LastIndexOf(',');
            int parsed;
            if (comma > 0 && int.TryParse(file.Substring(comma + 1).Trim(), out parsed))
            {
                index = parsed;
                file = file.Substring(0, comma);
            }
            file = Environment.ExpandEnvironmentVariables(file.Trim().Trim('"'));
            if (file.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return FromPng(file, size);
            if (file.EndsWith(".ico", StringComparison.OrdinalIgnoreCase)) return FromIco(file, size);
            return Extract(file, index, size);
        }

        static Bitmap FromExe(string exe, int size)
        {
            if (exe.Length == 0 || !File.Exists(exe)) return null;
            Bitmap b = Extract(exe, 0, size);
            if (b != null) return b;
            string png = PackageLogo(exe, size);
            return png != null ? FromPng(png, size) : null;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern uint ExtractIconExW(string file, int index, IntPtr[] large, IntPtr[] small, uint count);

        // True when the file has an icon of its own (not the generic one Windows gives an exe without).
        public static bool HasIcon(string file)
        {
            return File.Exists(file) && ExtractIconExW(file, -1, null, null, 0) > 0;
        }

        // An icon at exactly this size (no scaling blur), or null. The caller owns it.
        public static Icon LoadIcon(string file, int index, int size)
        {
            if (!File.Exists(file)) return null;
            IntPtr[] icons = new IntPtr[1];
            if (PrivateExtractIconsW(file, index, size, size, icons, null, 1, 0) != 1 || icons[0] == IntPtr.Zero) return null;
            try
            {
                using (Icon ic = Icon.FromHandle(icons[0])) return (Icon)ic.Clone();
            }
            finally { DestroyIcon(icons[0]); }
        }

        // A negative index is a resource id, as in "mmres.dll,-3010".
        static Bitmap Extract(string file, int index, int size)
        {
            if (!File.Exists(file)) return null;
            IntPtr[] icons = new IntPtr[1];
            if (PrivateExtractIconsW(file, index, size, size, icons, null, 1, 0) != 1 || icons[0] == IntPtr.Zero) return null;
            try
            {
                using (Icon ic = Icon.FromHandle(icons[0]))
                using (Bitmap raw = ic.ToBitmap())
                    return Fit(raw, size);
            }
            finally { DestroyIcon(icons[0]); }
        }

        // An .ico file an app names (not an exe's or dll's icon): drawn from its largest frame,
        // scaled down. Tools that build .ico files sometimes get the small frames wrong (the
        // WhatsApp watcher's were cropped); the largest one is the picture as made.
        // .NET's Icon class passes over frames stored as PNG (the usual 256 px one), so the frame
        // list is read here: a PNG frame is decoded as such, a BMP frame through Icon at its size.
        static Bitmap FromIco(string file, int size)
        {
            if (!File.Exists(file)) return null;
            byte[] b = File.ReadAllBytes(file);
            if (b.Length < 6 || BitConverter.ToUInt16(b, 2) != 1) return null;
            int count = BitConverter.ToUInt16(b, 4), best = -1, bestW = 0;
            for (int i = 0; i < count && 6 + 16 * (i + 1) <= b.Length; i++)
            {
                int w = b[6 + 16 * i] == 0 ? 256 : b[6 + 16 * i];
                if (w > bestW) { bestW = w; best = i; }
            }
            if (best < 0) return null;
            int len = BitConverter.ToInt32(b, 6 + 16 * best + 8), off = BitConverter.ToInt32(b, 6 + 16 * best + 12);
            if (off < 0 || len <= 0 || off + len > b.Length) return null;
            if (len > 8 && b[off] == 0x89 && b[off + 1] == (byte)'P' && b[off + 2] == (byte)'N' && b[off + 3] == (byte)'G')
                using (MemoryStream ms = new MemoryStream(b, off, len))
                using (Bitmap raw = new Bitmap(ms))
                    return Fit(raw, size);
            using (Icon ic = new Icon(file, bestW, bestW))
            using (Bitmap raw = ic.ToBitmap())
                return Fit(raw, size);
        }

        static Bitmap FromPng(string file, int size)
        {
            if (!File.Exists(file)) return null;
            using (Bitmap raw = new Bitmap(file)) return Fit(raw, size);
        }

        static Bitmap Fit(Image src, int size)
        {
            Bitmap b = new Bitmap(size, size, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.DrawImage(src, new Rectangle(0, 0, size, size));
            }
            return b;
        }

        static Bitmap Generic(int size)
        {
            using (Bitmap raw = SystemIcons.Application.ToBitmap()) return Fit(raw, size);
        }

        // A Store (MSIX) app's exe often has no icon; its logo is a set of PNGs named in
        // AppxManifest.xml. Picks the smallest one at least `size` wide (else the largest),
        // preferring the "unplated" variants drawn for the taskbar.
        static string PackageLogo(string exe, int size)
        {
            string dir = Package.Root(exe);
            if (dir == null) return null;
            string manifest = Path.Combine(dir, "AppxManifest.xml");
            Match m = Regex.Match(File.ReadAllText(manifest), "Square44x44Logo=\"([^\"]+)\"");
            if (!m.Success) return null;
            string logo = Path.Combine(dir, m.Groups[1].Value);
            string logoDir = Path.GetDirectoryName(logo);
            string stem = Path.GetFileNameWithoutExtension(logo);
            if (!Directory.Exists(logoDir)) return null;

            foreach (string pattern in new string[] { ".targetsize-*_altform-unplated.png", ".targetsize-*.png" })
            {
                SortedDictionary<int, string> bySize = new SortedDictionary<int, string>();
                foreach (string f in Directory.GetFiles(logoDir, stem + pattern))
                {
                    string name = Path.GetFileName(f);
                    if (pattern == ".targetsize-*.png" && name.Contains("_")) continue;   // plain ones only
                    Match sm = Regex.Match(name, @"\.targetsize-(\d+)");
                    int px;
                    if (sm.Success && int.TryParse(sm.Groups[1].Value, out px) && !bySize.ContainsKey(px)) bySize[px] = f;
                }
                string best = null;
                foreach (KeyValuePair<int, string> p in bySize)
                {
                    best = p.Value;
                    if (p.Key >= size) break;
                }
                if (best != null) return best;
            }
            return File.Exists(logo) ? logo : null;
        }

        public void Dispose()
        {
            foreach (Bitmap b in cache.Values) b.Dispose();
            cache.Clear();
        }
    }
}
