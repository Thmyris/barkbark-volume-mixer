// The mixer's view of the audio system: output devices, the device being shown, and its app
// sessions grouped the way the Windows mixer groups them.
//
// Everything is polled, never pushed by events: each poll rebuilds the picture from what Windows
// reports right now, so a missed notification can never leave a stale or missing slider behind.
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace BarkBarkMixer
{
    public sealed class DeviceInfo
    {
        public string Id = "", Name = "", Description = "", IconPath = "";

        public override string ToString() { return Name; }
    }

    // One audio session: an app's stream group on one device.
    public sealed class Session : IDisposable
    {
        public readonly string InstanceId;
        public readonly long Order;         // when this mixer first saw it; keeps slider order stable
        public readonly int Pid;
        public readonly bool IsSystem;      // the "System Sounds" session
        public bool MultiProcess;           // shared by several processes; Pid is the one that made it
        public readonly ProcInfo Proc;      // null for System Sounds, and when Windows gives no PID
        public Guid Grouping;               // the one its slider goes by (Mixer.SettleGroupings)
        public Guid SaidGrouping;           // the one the session gave last
        internal bool GroupingSettled;
        internal Guid PendingGrouping;      // a GUID it moved to, not taken yet
        internal int PendingSince;
        public string DisplayName = "";     // resolved; "" when the app set none
        public string IconPath = "";        // as the app set it; "" when none
        public int State;                   // AudioSessionStateInactive or Active
        // The GUID in the middle part of the instance id ("...\svchost.exe%b{guid}|..."). It is all
        // zeros for apps; for Windows playing an input device ("Listen to this device", a
        // Bluetooth hands-free call) it is that device's GUID.
        public readonly Guid SourceGuid;
        public bool Gone;

        IAudioSessionControl2 control;
        ISimpleAudioVolume volume;
        IAudioMeterInformation meter;

        public Session(string instanceId, long order, int pid, bool isSystem, bool multiProcess, ProcInfo proc)
        {
            InstanceId = instanceId;
            Order = order;
            Pid = pid;
            IsSystem = isSystem;
            MultiProcess = multiProcess;
            Proc = proc;
            string[] parts = instanceId.Split('|');
            if (parts.Length > 1) CoreAudio.TryTrailingGuid(parts[1], out SourceGuid);
        }

        // Takes the session's COM object from the latest enumeration.
        public void Attach(IAudioSessionControl2 c)
        {
            if (ReferenceEquals(c, control))
            {
                // The same object listed twice: drop the extra reference only.
                try { Marshal.ReleaseComObject(c); } catch { }
                return;
            }
            Detach();
            control = c;
            volume = c as ISimpleAudioVolume;
            meter = c as IAudioMeterInformation;
        }

        // Releases the COM object completely, down to its last reference (see Mixer.PollSessions).
        public void Detach()
        {
            object c = control;
            control = null;
            volume = null;
            meter = null;
            FinalRelease(c);
        }

        internal static void FinalRelease(object o)
        {
            if (o == null || !Marshal.IsComObject(o)) return;
            try { Marshal.FinalReleaseComObject(o); } catch { }
        }

        // Re-reads state, grouping, name and icon. Sets Gone when the session has ended.
        public void Refresh()
        {
            if (Gone) return;
            if (control == null) { Gone = true; return; }
            try
            {
                int state;
                if (control.GetState(out state) != 0 || state == CoreAudio.AudioSessionStateExpired) { Gone = true; return; }
                State = state;
                // A shared session outlives the process that made it; Windows expires it when the last one leaves.
                int pid;
                if (control.GetProcessId(out pid) == CoreAudio.AUDCLNT_S_NO_SINGLE_PROCESS) MultiProcess = true;
                if (Proc != null && !MultiProcess && !Proc.Alive) { Gone = true; return; }
                Guid g;
                if (control.GetGroupingParam(out g) == 0) SaidGrouping = g;
                string s;
                DisplayName = control.GetDisplayName(out s) == 0 ? Names.Resolve(s) : "";
                IconPath = control.GetIconPath(out s) == 0 && s != null ? s.Trim() : "";
            }
            catch (InvalidComObjectException) { Gone = true; }
            catch (COMException) { Gone = true; }
        }

        // Level and mute. False when they cannot be read (the session is ending); the window then
        // keeps showing the last values instead of dropping to 0.
        public bool Read(out float level, out bool mute)
        {
            level = 0f;
            mute = false;
            if (Gone || volume == null) return false;
            try { return volume.GetMasterVolume(out level) == 0 && volume.GetMute(out mute) == 0; }
            catch (Exception) { return false; }
        }

        // The mixer's own volume of a locked device, on this session's channel volumes.
        public void ApplyGain(float g)
        {
            if (!Gone && control != null) DeviceGains.Apply(control, g);
        }

        public float Peak
        {
            get
            {
                float p;
                try { return !Gone && meter != null && meter.GetPeakValue(out p) == 0 ? p : 0f; }
                catch (Exception) { return 0f; }
            }
        }

        public void SetVolume(float level)
        {
            Guid ctx = Mixer.EventContext;
            try { if (!Gone && volume != null) volume.SetMasterVolume(Clamp(level), ref ctx); }
            catch (Exception) { }
        }

        public void SetMute(bool mute)
        {
            Guid ctx = Mixer.EventContext;
            try { if (!Gone && volume != null) volume.SetMute(mute, ref ctx); }
            catch (Exception) { }
        }

        internal static float Clamp(float v) { return v < 0f ? 0f : v > 1f ? 1f : v; }

        public void Dispose()
        {
            Gone = true;
            Detach();
        }
    }

    // One slider: every session that shares a grouping GUID, as in the Windows mixer.
    // Its level and mute are those of its oldest session; changes go to all of them.
    public sealed class AppGroup
    {
        public readonly string Key;
        public readonly List<Session> Sessions = new List<Session>();
        public string Name = "";
        public string BaseName = "";     // the app's own name, before roles, renaming and numbering
        public string Role = "";         // "sounds" or "voice" when the name says what it plays (Mixer.NameRoles)
        public string Original = "";     // the name the mixer would show; differs from Name when renamed
        public bool Hidden;              // hidden by the user (Mixer.HideKey); the window leaves it out
        public string Detail = "";       // tooltip text
        public string IconSource = "";   // for IconCache
        public bool IsSystem;

        public AppGroup(string key) { Key = key; }

        // The oldest session that can be read, preferring one that names itself: in a channel merged
        // from an app and a controller of it (whatsapp volume mixer watcher), the named sessions
        // are the ones the controller keeps at its level.
        public bool Read(out float level, out bool mute)
        {
            foreach (Session s in Sessions) if (s.DisplayName.Length > 0 && s.Read(out level, out mute)) return true;
            foreach (Session s in Sessions) if (s.Read(out level, out mute)) return true;
            level = 0f;
            mute = false;
            return false;
        }

        public float Peak
        {
            get
            {
                float max = 0f;
                foreach (Session s in Sessions) { float p = s.Peak; if (p > max) max = p; }
                return max;
            }
        }

        public void SetVolume(float level) { foreach (Session s in Sessions) s.SetVolume(level); }
        public void SetMute(bool mute) { foreach (Session s in Sessions) s.SetMute(mute); }
    }

    public sealed class Mixer : IDisposable
    {
        // Passed with every change this mixer makes, so apps can tell it apart from their own.
        public static readonly Guid EventContext = new Guid("3f1b7c52-0d4e-4c8a-9a51-6b2e8f0c7d19");

        public const string SystemKey = "system-sounds";

        readonly IMMDeviceEnumerator enumerator;
        readonly ProcCache procs = new ProcCache();
        readonly Dictionary<string, Session> sessions = new Dictionary<string, Session>();
        readonly HashSet<string> ignored = new HashSet<string>();   // sessions of exited processes
        readonly Dictionary<string, long> firstSeen = new Dictionary<string, long>();   // kept across device switches
        readonly Dictionary<string, Guid> settled = new Dictionary<string, Guid>();     // SettleGroupings' choice, kept the same way
        long nextOrder;
        readonly Dictionary<Guid, bool> inputDevice = new Dictionary<Guid, bool>();   // CoreAudio.IsInputDevice, cached

        IMMDevice device;
        IAudioEndpointVolume endpointVolume;
        IAudioMeterInformation endpointMeter;
        IAudioSessionManager2 sessionManager;

        public List<DeviceInfo> Devices = new List<DeviceInfo>();
        public DeviceInfo Device;            // the device shown; null when there is none
        public string DefaultId = "";
        public bool FollowDefault = true;    // false once the user picks a device other than the default
        // Windows cannot change the shown device's level (a 0 dB to 0 dB range); its slider is
        // then the mixer's own volume for it (Gains).
        public bool MasterLocked;
        public readonly DeviceGains Gains = new DeviceGains();
        // Tests: a device to treat as locked, so the mixer's own volume can be tested on any device.
        public static string ForceLocked;
        readonly Dictionary<string, bool> locked = new Dictionary<string, bool>();   // per device id, read once
        public List<AppGroup> Groups = new List<AppGroup>();

        // Only lists one device's channels now and then (Scan): never gives a locked device the
        // mixer's own volume, which the window's mixer does.
        readonly bool scanOnly;

        public Mixer() : this(false) { }

        public Mixer(bool scanOnly)
        {
            this.scanOnly = scanOnly;
            enumerator = CoreAudio.CreateEnumerator();
        }

        // The channels on one device right now, named as the window names them. CloseScan lets go
        // of the device again.
        public List<AppGroup> Scan(string id)
        {
            if (Device == null || Device.Id != id || endpointVolume == null)
            {
                Devices = new List<DeviceInfo> { new DeviceInfo { Id = id } };
                Open(id);
            }
            else PollSessions();
            return Groups;
        }

        public void CloseScan()
        {
            CloseDevice();
            Device = null;
        }

        // An app as AppLevels knows it: its own name and what it plays, the part of NameKey after
        // "name.". Null for System Sounds and for sessions whose process is not known.
        public static string AppKey(AppGroup g)
        {
            if (g.IsSystem || !g.Sessions.Exists(delegate(Session s) { return s.Proc != null; })) return null;
            return NameKey(g).Substring("name.".Length);
        }

        // Re-reads the device list and the default device; opens a different device when the
        // shown one is gone or the default changed while following it. Returns true when
        // anything the window shows about devices changed.
        public bool PollDevices()
        {
            List<DeviceInfo> list = new List<DeviceInfo>();
            foreach (IMMDevice d in CoreAudio.ActiveRenderDevices(enumerator))
            {
                try
                {
                    DeviceInfo info = new DeviceInfo();
                    info.Id = CoreAudio.DeviceId(d);
                    info.Description = CoreAudio.StringProp(d, CoreAudio.DeviceDescKey);
                    info.Name = CoreAudio.StringProp(d, CoreAudio.FriendlyNameKey);
                    if (info.Name.Length == 0) info.Name = info.Description.Length > 0 ? info.Description : "Unnamed device";
                    if (info.Description.Length == 0) info.Description = info.Name;
                    info.IconPath = CoreAudio.StringProp(d, CoreAudio.IconPathKey);
                    if (info.Id.Length > 0) list.Add(info);
                    if (info.Id.Length > 0 && !locked.ContainsKey(info.Id)) locked[info.Id] = IsLocked(d);
                }
                finally { CoreAudio.Release(d); }
            }
            list.Sort(delegate(DeviceInfo a, DeviceInfo b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });

            SyncGains(list);

            string def = CoreAudio.DefaultRenderId(enumerator);
            bool changed = def != DefaultId || !SameDevices(list, Devices);
            DefaultId = def;
            Devices = list;

            string want;
            if (!FollowDefault && Device != null && Find(Device.Id) != null) want = Device.Id;
            else
            {
                FollowDefault = true;   // also when the picked device is gone
                want = Find(def) != null ? def : (list.Count > 0 ? list[0].Id : "");
            }

            bool reopen = want.Length > 0 ? Device == null || want != Device.Id || endpointVolume == null : Device != null;
            if (reopen)
            {
                Open(want);
                changed = true;
            }
            else if (Device != null)
            {
                Device = Find(want);   // its names may have changed
            }
            return changed;
        }

        // Some devices (headsets with their own volume dial) report a 0 dB to 0 dB range: Windows
        // keeps their level at 100% whatever is set.
        static bool IsLocked(IMMDevice d)
        {
            IAudioEndpointVolume v = CoreAudio.Activate<IAudioEndpointVolume>(d);
            if (v == null) return false;
            try
            {
                float minDb, maxDb, stepDb;
                return v.GetVolumeRange(out minDb, out maxDb, out stepDb) == 0 && maxDb - minDb < 0.01f;
            }
            finally { CoreAudio.Release(v); }
        }

        bool Locked(string id)
        {
            bool b;
            return id == ForceLocked || (locked.TryGetValue(id, out b) && b);
        }

        // Keeps the mixer's own volume on every locked device in the list.
        void SyncGains(List<DeviceInfo> list)
        {
            List<string> ids = new List<string>();
            foreach (DeviceInfo d in list) if (Locked(d.Id)) ids.Add(d.Id);
            try { Gains.Sync(enumerator, ids); }
            catch (Exception ex) { Log.Write(ex); }
        }

        // For the window while hidden: the locked devices' watch is kept up (a device that was
        // unplugged and comes back is watched again) and every session gets its level again.
        public void RefreshGains()
        {
            List<DeviceInfo> list = new List<DeviceInfo>();
            foreach (IMMDevice d in CoreAudio.ActiveRenderDevices(enumerator))
            {
                try
                {
                    DeviceInfo info = new DeviceInfo();
                    info.Id = CoreAudio.DeviceId(d);
                    if (info.Id.Length > 0 && !locked.ContainsKey(info.Id)) locked[info.Id] = IsLocked(d);
                    list.Add(info);
                }
                finally { CoreAudio.Release(d); }
            }
            SyncGains(list);
            Gains.ApplyAll();
        }

        // The user picked a device in the list.
        public void Select(string id)
        {
            if (Find(id) == null) return;
            FollowDefault = id == DefaultId;
            if (Device == null || Device.Id != id) Open(id);
        }

        public DeviceInfo Find(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            foreach (DeviceInfo d in Devices) if (d.Id == id) return d;
            return null;
        }

        static bool SameDevices(List<DeviceInfo> a, List<DeviceInfo> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (a[i].Id != b[i].Id || a[i].Name != b[i].Name || a[i].Description != b[i].Description || a[i].IconPath != b[i].IconPath)
                    return false;
            return true;
        }

        void Open(string id)
        {
            CloseDevice();
            Device = Find(id);
            if (Device == null) return;
            IMMDevice d;
            if (enumerator.GetDevice(id, out d) != 0 || d == null) { Device = null; return; }
            device = d;
            endpointVolume = CoreAudio.Activate<IAudioEndpointVolume>(d);
            endpointMeter = CoreAudio.Activate<IAudioMeterInformation>(d);
            sessionManager = CoreAudio.Activate<IAudioSessionManager2>(d);
            if (endpointVolume == null) { CloseDevice(); Device = null; return; }
            MasterLocked = !scanOnly && Locked(id);
            if (MasterLocked) SyncGains(Devices);
            PollSessions();
        }

        void CloseDevice()
        {
            foreach (Session s in sessions.Values) s.Dispose();
            sessions.Clear();
            ignored.Clear();
            Groups = new List<AppGroup>();
            CoreAudio.Release(sessionManager);
            CoreAudio.Release(endpointMeter);
            CoreAudio.Release(endpointVolume);
            CoreAudio.Release(device);
            sessionManager = null;
            endpointMeter = null;
            endpointVolume = null;
            device = null;
            MasterLocked = false;
        }

        // Re-reads the device's sessions and rebuilds Groups. Returns true when the set or order
        // of sliders changed (names, icons and levels are re-read by the window anyway).
        //
        // Every session's COM object is released completely before enumerating again. Enumeration
        // hands back the same object for a session each time, and audioses.dll keeps a native block
        // (about 850 bytes) for every hand-out until that object's last reference goes. Keeping the
        // objects from one poll to the next would leak that much per session per poll.
        //
        // When Windows cannot list the sessions (a device going away), the sliders stay as they
        // are; the device poll then moves to another device.
        public bool PollSessions()
        {
            if (sessionManager == null) return false;
            string before = Signature();
            // Released before asking for the list, so no reference survives from one poll to the next.
            foreach (Session s in sessions.Values) s.Detach();
            HashSet<string> seen = new HashSet<string>();
            IAudioSessionEnumerator se;
            int n;
            if (sessionManager.GetSessionEnumerator(out se) != 0 || se == null) return false;
            try
            {
                if (se.GetCount(out n) != 0) return false;
                for (int i = 0; i < n; i++)
                {
                    object o;
                    if (se.GetSession(i, out o) != 0 || o == null) continue;
                    if (!Adopt(o, seen)) Session.FinalRelease(o);
                }
            }
            finally { CoreAudio.Release(se); }

            List<string> drop = new List<string>();
            foreach (KeyValuePair<string, Session> kv in sessions)
            {
                if (!seen.Contains(kv.Key)) { drop.Add(kv.Key); continue; }
                kv.Value.Refresh();
                if (kv.Value.Gone) { drop.Add(kv.Key); ignored.Add(kv.Key); }
            }
            foreach (string id in drop)
            {
                sessions[id].Dispose();
                sessions.Remove(id);
            }
            ignored.IntersectWith(seen);
            SettleGroupings();

            HashSet<int> pids = new HashSet<int>();
            foreach (Session s in sessions.Values) pids.Add(s.Pid);
            procs.Prune(pids);

            // An app may set its own channel volumes; the locked device's level is put back each poll.
            if (MasterLocked && Device != null && Gains.IsSet(Device.Id))
            {
                float g = Gains.Get(Device.Id);
                foreach (Session s in sessions.Values) s.ApplyGain(g);
            }

            Groups = BuildGroups();
            return Signature() != before;
        }

        // A session's grouping GUID says which slider it is on, and an app or another program may
        // change it. claude-chime (a tool that keeps one "Claude" slider) gives all of Claude's
        // sessions its own GUID every second; Claude's audio service then gives its session a new
        // GUID of its own, about a second later, again and again. Taken as it comes, that session
        // would leave and join the Claude slider every second, and the rows would jump.
        // So a session joins a GUID that other sessions have at once, but leaves for one no other
        // session has only once it has kept it for LeaveAfterMs.
        public static int LeaveAfterMs = 5000;

        void SettleGroupings()
        {
            Dictionary<Guid, int> count = new Dictionary<Guid, int>();
            foreach (Session s in sessions.Values)
            {
                if (s.SaidGrouping == Guid.Empty) continue;
                int n;
                count.TryGetValue(s.SaidGrouping, out n);
                count[s.SaidGrouping] = n + 1;
            }
            int now = Environment.TickCount;
            foreach (Session s in sessions.Values)
            {
                Guid said = s.SaidGrouping;
                int shared;
                count.TryGetValue(said, out shared);
                Guid before;
                if (!s.GroupingSettled && settled.TryGetValue(s.InstanceId, out before))
                {
                    // Seen before this device switch: it goes on where it was.
                    s.Grouping = before;
                    s.GroupingSettled = true;
                    s.PendingGrouping = before;
                    s.PendingSince = now;
                }
                if (!s.GroupingSettled || said == s.Grouping || (said != Guid.Empty && shared >= 2))
                {
                    s.Grouping = said;
                    s.GroupingSettled = true;
                    s.PendingGrouping = said;
                    s.PendingSince = now;
                }
                else if (said != s.PendingGrouping)
                {
                    s.PendingGrouping = said;
                    s.PendingSince = now;
                }
                else if (unchecked(now - s.PendingSince) >= LeaveAfterMs) s.Grouping = said;
                if (settled.Count >= 4096 && !settled.ContainsKey(s.InstanceId)) settled.Clear();   // bound it, as firstSeen
                settled[s.InstanceId] = s.Grouping;
            }
        }

        // Gives a freshly enumerated session object to its Session, creating one for a new session.
        // Returns false when the caller should release the object: the session is ignored or not usable.
        bool Adopt(object o, HashSet<string> seen)
        {
            IAudioSessionControl2 c = o as IAudioSessionControl2;
            if (c == null) return false;
            string id;
            if (c.GetSessionInstanceIdentifier(out id) != 0 || string.IsNullOrEmpty(id)) return false;
            seen.Add(id);
            Session known;
            if (sessions.TryGetValue(id, out known))
            {
                known.Attach(c);
                return true;
            }
            if (ignored.Contains(id)) return false;
            int state, pid;
            if (c.GetState(out state) != 0 || state == CoreAudio.AudioSessionStateExpired) return false;
            // A session shared by several processes answers with a success code other than S_OK.
            // One made for sharing says so in its id from the start ("...%b#" where a PID would be),
            // even while only one process uses it.
            int hr = c.GetProcessId(out pid);
            if (hr < 0) pid = 0;
            bool multi = hr == CoreAudio.AUDCLNT_S_NO_SINGLE_PROCESS || id.EndsWith("%b#", StringComparison.Ordinal);
            bool isSystem = c.IsSystemSoundsSession() == 0;
            ProcInfo proc = isSystem || pid == 0 ? null : procs.Get(pid);
            if (proc != null && !multi && !proc.Alive) { ignored.Add(id); return false; }
            long order;
            if (!firstSeen.TryGetValue(id, out order))
            {
                if (firstSeen.Count >= 4096) firstSeen.Clear();   // bound it; only the order of old sliders is lost
                order = nextOrder++;
                firstSeen[id] = order;
            }
            Session s = new Session(id, order, pid, isSystem, multi, proc);
            s.Attach(c);
            sessions[id] = s;
            return true;
        }

        List<AppGroup> BuildGroups()
        {
            List<Session> ordered = new List<Session>(sessions.Values);
            ordered.Sort(delegate(Session a, Session b) { return a.Order.CompareTo(b.Order); });

            Dictionary<string, AppGroup> byKey = new Dictionary<string, AppGroup>();
            List<AppGroup> result = new List<AppGroup>();
            foreach (Session s in ordered)
            {
                if (s.Gone || HiddenInput(s)) continue;
                string key = s.IsSystem ? SystemKey : s.Grouping != Guid.Empty ? s.Grouping.ToString() : s.InstanceId;
                AppGroup g;
                if (!byKey.TryGetValue(key, out g))
                {
                    g = new AppGroup(key);
                    g.IsSystem = s.IsSystem;
                    byKey[key] = g;
                    result.Add(g);
                }
                g.Sessions.Add(s);
            }

            // System Sounds first, then the apps in the order they first appeared.
            result.Sort(delegate(AppGroup a, AppGroup b)
            {
                if (a.IsSystem != b.IsSystem) return a.IsSystem ? -1 : 1;
                return a.Sessions[0].Order.CompareTo(b.Sessions[0].Order);
            });

            foreach (AppGroup g in result) Describe(g);
            MergeHelpers(result);
            foreach (AppGroup g in result) g.BaseName = g.Name;
            NameRoles(result);
            foreach (AppGroup g in result) ApplyCustomName(g);
            foreach (AppGroup g in result) g.Hidden = IsHidden(g);
            ApplySavedOrder(result);
            KeepRolesTogether(result);

            Dictionary<string, int> nameCount = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
            foreach (AppGroup g in result)
            {
                int n;
                nameCount.TryGetValue(g.Name, out n);
                nameCount[g.Name] = n + 1;
                if (n > 0) g.Name = g.Name + " (" + (n + 1) + ")";   // two mpv windows: "mpv", "mpv (2)"
            }
            return result;
        }

        // Windows playing an input device: "Listen to this device", or a Bluetooth hands-free call.
        // Windows keeps such a session after the listening stops, so it is shown only while it plays.
        public bool PlaysInput(Session s)
        {
            if (s.SourceGuid == Guid.Empty) return false;
            bool input;
            if (!inputDevice.TryGetValue(s.SourceGuid, out input))
            {
                if (inputDevice.Count >= 256) inputDevice.Clear();
                inputDevice[s.SourceGuid] = input = CoreAudio.IsInputDevice(s.SourceGuid);
            }
            return input;
        }

        bool HiddenInput(Session s) { return PlaysInput(s) && s.State != CoreAudio.AudioSessionStateActive; }

        // One app, two channels: same name, and one channel's process started the other's (directly
        // or further down). WhatsApp Desktop's own session belongs to WhatsApp.Root.exe, while its
        // sound and the watcher's "WhatsApp" slider share another grouping GUID with the WebView2
        // helper WhatsApp.Root.exe started. Different apps, or two copies of one app (two mpv
        // windows), are never in such a line, so they stay apart.
        static void MergeHelpers(List<AppGroup> groups)
        {
            for (int i = 0; i < groups.Count; i++)
                for (int j = i + 1; j < groups.Count; j++)
                {
                    AppGroup a = groups[i], b = groups[j];
                    if (a.IsSystem || b.IsSystem || !string.Equals(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase) || !Related(a, b)) continue;
                    a.Sessions.AddRange(b.Sessions);
                    a.Sessions.Sort(delegate(Session x, Session y) { return x.Order.CompareTo(y.Order); });
                    Describe(a);
                    groups.RemoveAt(j);
                    j--;
                }
        }

        // Channels that share a name are told apart by what their process plays, when that is known
        // (ProcInfo.Role): Discord's two become "Discord (notifications & media)" and "Discord
        // (voice)". The rest are numbered afterwards: "mpv", "mpv (2)".
        // An app with a voice process keeps its role names also when alone: Discord's sounds outside
        // a call stay "Discord (notifications & media)", and keep that channel's place, name and
        // hiding. Discord is known to have one (VoiceApps); any other app once seen with one is kept
        // in settings.txt ("voice.<app name>=1").
        public const string SoundsLabel = "notifications & media";

        // Apps known to have a voice process, so their channels are named by role from the start,
        // before the mixer has seen a call. Only names: nothing shows for an app that isn't running.
        static readonly string[] VoiceApps = { "Discord", "Discord PTB", "Discord Canary" };

        static bool KnownVoiceApp(string name)
        {
            foreach (string v in VoiceApps) if (string.Equals(v, name, StringComparison.CurrentCultureIgnoreCase)) return true;
            return Settings.Get(VoiceKey(name)) != null;
        }

        static void NameRoles(List<AppGroup> groups)
        {
            Dictionary<string, int> count = new Dictionary<string, int>(StringComparer.CurrentCultureIgnoreCase);
            foreach (AppGroup g in groups)
            {
                int n;
                count.TryGetValue(g.Name, out n);
                count[g.Name] = n + 1;
            }
            Dictionary<AppGroup, string> roles = new Dictionary<AppGroup, string>();
            HashSet<string> withVoice = new HashSet<string>(StringComparer.CurrentCultureIgnoreCase);
            foreach (AppGroup g in groups)
            {
                if (g.IsSystem) continue;
                bool known = KnownVoiceApp(g.Name);
                if (count[g.Name] < 2 && !known) continue;
                string role = "";
                foreach (Session s in g.Sessions)
                    if (s.Proc != null && (role = s.Proc.Role()).Length > 0) break;
                roles[g] = role;
                if (role == "voice" || known) withVoice.Add(g.Name);
                if (role == "voice") Settings.Set(VoiceKey(g.Name), "1");
            }
            // Next to a voice process, the audio service plays the app's notifications and media
            // (Discord's message and call sounds, videos and audio in chats), so it is labelled that
            // way. NameKey still says "sounds".
            foreach (KeyValuePair<AppGroup, string> kv in roles)
            {
                if (kv.Value.Length == 0) continue;
                string label = kv.Value == "sounds" && withVoice.Contains(kv.Key.Name) ? SoundsLabel : kv.Value;
                kv.Key.Name = kv.Key.Name + " (" + label + ")";
                kv.Key.Role = kv.Value;
            }
        }

        // Channels of one app told apart by role go together, sounds (notifications & media) first,
        // then voice, wherever the first of them is. This is for channels not in the saved order:
        // once you drag one, the saved order decides, for good.
        static void KeepRolesTogether(List<AppGroup> groups)
        {
            List<string> saved = SavedOrder();
            Dictionary<string, List<AppGroup>> byApp = new Dictionary<string, List<AppGroup>>(StringComparer.CurrentCultureIgnoreCase);
            foreach (AppGroup g in groups)
            {
                if (g.Role.Length == 0) continue;
                List<AppGroup> l;
                if (!byApp.TryGetValue(g.BaseName, out l)) byApp[g.BaseName] = l = new List<AppGroup>();
                l.Add(g);
            }
            foreach (List<AppGroup> members in byApp.Values)
            {
                if (members.Count < 2) continue;
                // The one they gather at: the first with a saved place, else the first shown.
                AppGroup anchor = members.Find(delegate(AppGroup g) { return saved.Contains(OrderKey(g)); }) ?? members[0];
                foreach (AppGroup g in members)
                {
                    if (g == anchor || saved.Contains(OrderKey(g))) continue;
                    groups.Remove(g);
                    int at = groups.IndexOf(anchor);
                    groups.Insert(RoleRank(g.Role) < RoleRank(anchor.Role) ? at : at + 1, g);
                }
            }
        }

        static int RoleRank(string role) { return role == "sounds" ? 0 : role == "voice" ? 1 : 2; }

        static string VoiceKey(string appName) { return "voice." + appName.Replace("=", "_"); }

        // ---- names the user gave ----
        // Kept in settings.txt as "name.<app name>|<role>=<name>": the app's own name (its exe's
        // description, a Store package's name, or the name it gave its session) and what its process
        // plays (ProcInfo.Role, "" for most apps). Neither depends on the app's folder or version,
        // so a name survives updates. Two copies of one app (two mpv windows) share it, and are then
        // numbered as before.

        public static string NameKey(AppGroup g)
        {
            if (g.IsSystem) return "name.system-sounds";
            return "name." + g.BaseName.Replace("=", "_") + "|" + RoleOf(g);
        }

        static string RoleOf(AppGroup g)
        {
            foreach (Session s in g.Sessions)
                if (s.Proc != null)
                {
                    string role = s.Proc.Role();
                    if (role.Length > 0) return role;
                }
            return "";
        }

        // ---- the user's order ----
        // Kept in settings.txt as "order": the channels' order keys, tab-separated. A channel in the
        // list takes its place there; the others follow in the order they appeared, so a new app
        // goes at the end. The key is the name the mixer gives the app before a rename and
        // numbering ("Discord (voice)"), which stays the same across restarts and updates.

        public static string OrderKey(AppGroup g) { return g.IsSystem ? "system-sounds" : g.Original; }

        public static List<string> SavedOrder()
        {
            string v = Settings.Get("order");
            List<string> keys = v == null ? new List<string>() : new List<string>(v.Split(new char[] { '\t' }, StringSplitOptions.RemoveEmptyEntries));
            // Before 2026-11-10 the sounds channel next to voice was "<app> (notifications)"; its
            // place moves to the new name, and the list is saved that way.
            const string old = " (notifications)";
            bool moved = false;
            for (int i = 0; i < keys.Count; i++)
                if (keys[i].EndsWith(old, StringComparison.Ordinal))
                {
                    keys[i] = keys[i].Substring(0, keys[i].Length - old.Length) + " (" + SoundsLabel + ")";
                    moved = true;
                }
            if (moved) Settings.Set("order", string.Join("\t", keys.ToArray()));
            return keys;
        }

        static void ApplySavedOrder(List<AppGroup> groups)
        {
            List<string> saved = SavedOrder();
            if (saved.Count == 0) return;
            Dictionary<AppGroup, int> rank = new Dictionary<AppGroup, int>();
            for (int i = 0; i < groups.Count; i++)
            {
                int at = saved.IndexOf(OrderKey(groups[i]));
                rank[groups[i]] = (at >= 0 ? at : saved.Count + i) * 1000 + i;   // the old order breaks ties
            }
            groups.Sort(delegate(AppGroup a, AppGroup b) { return rank[a].CompareTo(rank[b]); });
        }

        // Hidden channels are kept the same way as names: "hide.<app name>|<role>=1".
        public static string HideKey(AppGroup g) { return "hide." + NameKey(g).Substring("name.".Length); }

        static bool IsHidden(AppGroup g)
        {
            if (!g.IsSystem && !Settings.HasPrefix("hide." + g.BaseName.Replace("=", "_") + "|")) return false;
            return Settings.Get(HideKey(g)) != null;
        }

        static void ApplyCustomName(AppGroup g)
        {
            g.Original = g.Name;
            // Roles are only looked up for apps that have a name given (see ProcInfo.Role's cost).
            if (!g.IsSystem && !Settings.HasPrefix("name." + g.BaseName.Replace("=", "_") + "|")) return;
            string custom = Settings.Get(NameKey(g));
            if (string.IsNullOrEmpty(custom)) return;
            g.Name = custom;
            g.Detail = custom + "\n(renamed from " + g.Original + ")\n" + g.Detail.Substring(g.Detail.IndexOf('\n') + 1);
        }

        static bool Related(AppGroup a, AppGroup b)
        {
            foreach (Session x in a.Sessions)
                foreach (Session y in b.Sessions)
                    if (x.Proc != null && y.Proc != null && x.Pid != y.Pid &&
                        (y.Proc.Ancestors().Contains(x.Pid) || x.Proc.Ancestors().Contains(y.Pid)))
                        return true;
            return false;
        }

        // Name: the first display name an app set, else its exe's description.
        // Icon: the first icon path an app set, else its exe's icon.
        static void Describe(AppGroup g)
        {
            string name = "", icon = "", exe = "";
            List<string> lines = new List<string>();
            foreach (Session s in g.Sessions)
            {
                if (name.Length == 0 && s.DisplayName.Length > 0) name = s.DisplayName;
                if (icon.Length == 0 && s.IconPath.Length > 0) icon = s.IconPath;
                if (s.Proc != null && exe.Length == 0 && s.Proc.ExePath.Length > 0) exe = s.Proc.ExePath;
                string line = s.IsSystem ? "Windows system sounds"
                    : s.Pid == 0 ? "Unknown process"
                    : (s.Proc != null && s.Proc.ExePath.Length > 0 ? s.Proc.ExePath : "PID " + s.Pid) + "  (PID " + s.Pid +
                      (s.MultiProcess ? ", shared with other processes" : "") + ")";
                if (s.Proc != null && !s.IsSystem && s.Pid != 0)
                {
                    // What it runs (python.exe's script) and what started it.
                    string args = s.Proc.Arguments;
                    if (args.Length > 200) args = args.Substring(0, 200) + "...";
                    if (args.Length > 0) line += "\n    Runs: " + args;
                    if (s.Proc.ParentPath.Length > 0)
                        line += "\n    Started by: " + s.Proc.ParentPath + "  (PID " + s.Proc.ParentPid + ")";
                }
                if (!lines.Contains(line)) lines.Add(line);
            }
            if (name.Length == 0)
            {
                Session first = g.Sessions[0];
                name = g.IsSystem ? "System Sounds" : first.Proc != null ? first.Proc.Description : "Unknown app";
            }
            g.Name = name;
            g.IconSource = icon.Length > 0 ? icon : "exe:" + exe;
            if (g.IsSystem && icon.Length == 0) g.IconSource = @"%SystemRoot%\System32\AudioSrv.Dll,-203";
            g.Detail = name + "\n" + string.Join("\n", lines.ToArray());
        }

        string Signature()
        {
            List<string> keys = new List<string>();
            foreach (AppGroup g in Groups) keys.Add(g.Key);
            return string.Join("|", keys.ToArray());
        }

        // The shown device's own level and mute. False when they cannot be read (the device is
        // going away); the window then keeps the last values until the device list catches up.
        public bool ReadMaster(out float level, out bool mute)
        {
            level = 0f;
            mute = false;
            if (endpointVolume == null) return false;
            if (MasterLocked && Device != null)
            {
                level = Gains.Get(Device.Id);
                try { return endpointVolume.GetMute(out mute) == 0; }
                catch (Exception) { return false; }
            }
            try { return endpointVolume.GetMasterVolumeLevelScalar(out level) == 0 && endpointVolume.GetMute(out mute) == 0; }
            catch (Exception) { return false; }
        }

        public float MasterPeak
        {
            get
            {
                float p;
                try { return endpointMeter != null && endpointMeter.GetPeakValue(out p) == 0 ? p : 0f; }
                catch (Exception) { return 0f; }
            }
        }

        public bool HasDevice { get { return endpointVolume != null; } }

        public void SetMasterVolume(float level)
        {
            if (MasterLocked && Device != null)
            {
                Gains.Set(Device.Id, level);
                return;
            }
            Guid ctx = EventContext;
            try { if (endpointVolume != null) endpointVolume.SetMasterVolumeLevelScalar(Session.Clamp(level), ref ctx); }
            catch (Exception) { }
        }

        public void SetMasterMute(bool mute)
        {
            Guid ctx = EventContext;
            try { if (endpointVolume != null) endpointVolume.SetMute(mute, ref ctx); }
            catch (Exception) { }
        }

        public void Dispose()
        {
            CloseDevice();
            procs.Dispose();
            Gains.Dispose();
            CoreAudio.Release(enumerator);
        }
    }

    // Windows attaches a process's WASAPI loopback capture stream (AUDCLNT_STREAMFLAGS_LOOPBACK)
    // to that process's session on the render endpoint, so IAudioMeterInformation.GetPeakValue()
    // returns max(renderPeak, endpointPeak). Discord's voice process (AEC / Screen Share) and
    // recorders like ShadowPlay therefore mirror whatever else is playing on the device.
    // This filter suppresses a session's peak when it mirrors the endpoint peak and the other
    // unmuted apps already explain that endpoint peak.
    public sealed class LoopbackFilter
    {
        public sealed class Sample
        {
            public string Key;
            public bool Voice;       // Role == "voice" (e.g. Discord voice: opens loopback for AEC)
            public float Peak;       // raw session peak (0-1)
            public float Level;      // session volume (0-1)
            public bool Muted;
        }

        const float PeakEps = 0.0005f;
        const float ExplainEps = 0.005f;
        const int LearnTicks = 3;
        const int BreakTicks = 2;       // consecutive non-mirroring ticks needed while mirroring background audio
        const int MirrorHoldTicks = 15; // ~0.5 s after last confirmed mirror

        readonly HashSet<string> learned = new HashSet<string>();
        readonly Dictionary<string, int> hits = new Dictionary<string, int>();
        readonly Dictionary<string, int> mirrorHold = new Dictionary<string, int>();
        readonly Dictionary<string, int> breakCount = new Dictionary<string, int>();
        string deviceId = "";
        float prevEp;
        float prevNonLoopTotal;

        public void Reset(string device)
        {
            deviceId = device ?? "";
            learned.Clear();
            hits.Clear();
            mirrorHold.Clear();
            breakCount.Clear();
            prevEp = 0f;
            prevNonLoopTotal = 0f;
        }

        static bool SamePeak(float a, float b) { return b > 0.0001f && Math.Abs(a - b) <= PeakEps; }

        public float[] Filter(string device, float epBefore, float epAfter, float gain, IList<Sample> samples)
        {
            if ((device ?? "") != deviceId) Reset(device);
            int n = samples.Count;
            float[] result = new float[n];
            bool[] matches = new bool[n];
            bool[] isLoop = new bool[n];
            float[] contrib = new float[n];
            float nonMatchingTotal = 0f;
            for (int i = 0; i < n; i++)
            {
                Sample s = samples[i];
                result[i] = s.Peak;
                matches[i] = SamePeak(s.Peak, epBefore) || SamePeak(s.Peak, epAfter) || SamePeak(s.Peak, prevEp);
                isLoop[i] = s.Voice || learned.Contains(s.Key);
                contrib[i] = s.Muted ? 0f : s.Peak * s.Level * gain;
                if (!matches[i] && !isLoop[i]) nonMatchingTotal += contrib[i];
            }

            // Learn non-voice loopback sessions (e.g. ShadowPlay, OBS) when they mirror the endpoint
            // peak for LearnTicks consecutive ticks while other non-matching sessions explain it.
            float epMax = Math.Max(epBefore, epAfter);
            if (epMax > 0.0001f)
            {
                for (int i = 0; i < n; i++)
                {
                    Sample s = samples[i];
                    if (isLoop[i]) continue;
                    if (matches[i] && nonMatchingTotal >= epMax - ExplainEps)
                    {
                        int h;
                        hits.TryGetValue(s.Key, out h);
                        h++;
                        hits[s.Key] = h;
                        if (h >= LearnTicks)
                        {
                            if (learned.Count >= 256) learned.Clear();
                            learned.Add(s.Key);
                            isLoop[i] = true;
                        }
                    }
                    else
                    {
                        hits.Remove(s.Key);
                    }
                }
            }

            float nonLoopTotal = 0f;
            for (int i = 0; i < n; i++)
                if (!isLoop[i]) nonLoopTotal += contrib[i];

            float explain = Math.Max(nonLoopTotal, prevNonLoopTotal);
            for (int i = 0; i < n; i++)
            {
                if (!isLoop[i]) continue;
                Sample s = samples[i];
                float pk = s.Peak;
                int hold;
                mirrorHold.TryGetValue(s.Key, out hold);
                if (pk <= 0.0001f)
                {
                    breakCount.Remove(s.Key);
                    if (hold > 0) mirrorHold[s.Key] = hold - 1;
                    continue;
                }
                bool mirrored = false;
                if (matches[i])
                {
                    float matchedEp = SamePeak(pk, epAfter) ? epAfter : SamePeak(pk, epBefore) ? epBefore : prevEp;
                    mirrored = explain >= matchedEp - ExplainEps;
                }
                if (mirrored)
                {
                    result[i] = 0f;
                    mirrorHold[s.Key] = MirrorHoldTicks;
                    breakCount.Remove(s.Key);
                }
                else if (hold > 0 && explain > 0.0001f)
                {
                    // Loopback's 10 ms packet can lag one poll tick behind ep on dynamic audio;
                    // require BreakTicks consecutive non-mirroring ticks before showing voice.
                    int b;
                    breakCount.TryGetValue(s.Key, out b);
                    b++;
                    breakCount[s.Key] = b;
                    if (b < BreakTicks) result[i] = 0f;
                    else mirrorHold.Remove(s.Key);
                }
                else
                {
                    breakCount.Remove(s.Key);
                    if (hold > 0) mirrorHold[s.Key] = hold - 1;
                }
            }

            prevEp = epAfter;
            prevNonLoopTotal = nonLoopTotal;
            return result;
        }
    }
}
