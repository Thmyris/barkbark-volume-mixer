// The mixer's own volume for an output device whose level Windows cannot change (the Arctis Nova
// Pro Wireless reports a range of 0 dB to 0 dB). It works like a device volume: the apps' own
// levels and numbers stay as they are, here, in the Windows mixer and in tools that sync app
// levels. It is applied through every session's channel volumes (IChannelAudioVolume), which
// multiply with the app's level (ISimpleAudioVolume) but are separate from it. A new session gets
// it the moment Windows creates it (a session notification), before it plays.
// A device whose level was never set (in this copy's settings.txt) is left alone, so a second copy
// of the program (the tests run one) never puts a level back to 100%.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Runtime.InteropServices;

namespace BarkBarkMixer
{
    public sealed class DeviceGains : IDisposable
    {
        sealed class Watch
        {
            public IMMDevice Device;
            public IAudioSessionManager2 Manager;
            public Notifier Notify;
        }

        readonly Dictionary<string, Watch> watched = new Dictionary<string, Watch>();

        // 0-1; 1 when never set. Kept in settings.txt as "gain.<device id>".
        public float Get(string id)
        {
            float g = Stored(id);
            return g < 0 ? 1f : g;
        }

        // -1 when never set.
        static float Stored(string id)
        {
            string v = Settings.Get("gain." + id);
            float g;
            return v != null && float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out g) ? Session.Clamp(g) : -1f;
        }

        public bool IsSet(string id) { return Stored(id) >= 0; }

        public void Set(string id, float g)
        {
            g = Session.Clamp(g);
            Settings.Set("gain." + id, g.ToString("0.00", CultureInfo.InvariantCulture));
            Watch w;
            if (!watched.TryGetValue(id, out w)) return;
            w.Notify.Gain = g;
            ApplyAll(w.Manager, g);
        }

        // True when some watched device is turned down, so the watch is worth keeping up while
        // the window is hidden.
        public bool AnyDown
        {
            get
            {
                foreach (Watch w in watched.Values) if (w.Notify.Gain >= 0 && w.Notify.Gain < 0.999f) return true;
                return false;
            }
        }

        // Watches exactly these devices: registers for new sessions on each one it did not watch
        // yet and gives its sessions the device's level now; drops the others.
        public void Sync(IMMDeviceEnumerator en, ICollection<string> ids)
        {
            foreach (string id in new List<string>(watched.Keys))
                if (!ids.Contains(id)) Drop(id);
            foreach (string id in ids)
            {
                if (watched.ContainsKey(id)) continue;
                IMMDevice d;
                if (en.GetDevice(id, out d) != 0 || d == null) continue;
                IAudioSessionManager2 mgr = CoreAudio.Activate<IAudioSessionManager2>(d);
                if (mgr == null) { CoreAudio.Release(d); continue; }
                Watch w = new Watch { Device = d, Manager = mgr, Notify = new Notifier(Stored(id)) };
                try { mgr.RegisterSessionNotification(w.Notify); }
                catch (Exception ex) { Log.Write(ex); }
                watched[id] = w;
                ApplyAll(mgr, w.Notify.Gain);   // enumerating after registering also starts the notifications
            }
        }

        // Gives every session on the watched devices their device's level again (an app may have
        // changed its own channel volumes).
        public void ApplyAll()
        {
            foreach (Watch w in watched.Values) ApplyAll(w.Manager, w.Notify.Gain);
        }

        static void ApplyAll(IAudioSessionManager2 mgr, float g)
        {
            if (g < 0) return;   // never set
            IAudioSessionEnumerator se;
            if (mgr.GetSessionEnumerator(out se) != 0 || se == null) return;
            try
            {
                int n;
                if (se.GetCount(out n) != 0) return;
                for (int i = 0; i < n; i++)
                {
                    object o;
                    if (se.GetSession(i, out o) != 0 || o == null) continue;
                    Apply(o, g);
                    Session.FinalRelease(o);   // no reference may outlive the enumeration (see Mixer.PollSessions)
                }
            }
            finally { CoreAudio.Release(se); }
        }

        // Sets every channel of the session to g, when one differs.
        internal static void Apply(object session, float g)
        {
            IChannelAudioVolume c = session as IChannelAudioVolume;
            if (c == null) return;
            try
            {
                uint n;
                if (c.GetChannelCount(out n) != 0 || n == 0 || n > 64) return;
                float[] v = new float[n];
                if (c.GetAllVolumes(n, v) != 0) return;
                bool same = true;
                foreach (float x in v) same &= Math.Abs(x - g) < 0.0005f;
                if (same) return;
                for (int i = 0; i < n; i++) v[i] = g;
                Guid ctx = Mixer.EventContext;
                c.SetAllVolumes(n, v, ref ctx);
            }
            catch (Exception) { }   // the session is ending
        }

        void Drop(string id)
        {
            Watch w = watched[id];
            watched.Remove(id);
            try { w.Manager.UnregisterSessionNotification(w.Notify); } catch { }
            CoreAudio.Release(w.Manager);
            CoreAudio.Release(w.Device);
        }

        public void Dispose()
        {
            foreach (string id in new List<string>(watched.Keys)) Drop(id);
        }

        // Windows calls this on its own thread when a session is created on the device.
        [ComVisible(true)]
        sealed class Notifier : IAudioSessionNotification
        {
            volatile float gain;   // -1: never set, leave sessions alone
            public Notifier(float g) { gain = g; }
            public float Gain { get { return gain; } set { gain = value; } }

            public int OnSessionCreated(object session)
            {
                try { if (gain >= 0) Apply(session, gain); }
                // One reference, not all: another watcher (SessionWatch) may hold this wrapper right now.
                finally { CoreAudio.Release(session); }
                return 0;
            }
        }
    }
}
