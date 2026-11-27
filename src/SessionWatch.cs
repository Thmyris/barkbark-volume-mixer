// Tells the window when an app opens an audio session on any output device, and when devices come
// or go, without polling: Windows calls in (IAudioSessionNotification, IMMNotificationClient) and
// the calls are passed to the window's thread. Used to give an app its saved level the moment it
// starts playing, also while the window is in the tray (AppLevels).
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace BarkBarkMixer
{
    public sealed class SessionWatch : IDisposable
    {
        sealed class Watch
        {
            public IMMDevice Device;
            public IAudioSessionManager2 Manager;
            public SessionNotifier Notify;
        }

        readonly IMMDeviceEnumerator enumerator;
        readonly Dictionary<string, Watch> watched = new Dictionary<string, Watch>();
        readonly DeviceNotifier devices;
        // Both are raised on Windows' threads; the caller passes them on to its own.
        readonly Action<string, string> sessionCreated;   // device id, session instance id
        bool disposed;

        public SessionWatch(Action<string, string> sessionCreated, Action devicesChanged)
        {
            this.sessionCreated = sessionCreated;
            enumerator = CoreAudio.CreateEnumerator();
            devices = new DeviceNotifier(devicesChanged);
            try { enumerator.RegisterEndpointNotificationCallback(devices); }
            catch (Exception ex) { Log.Write(ex); }
        }

        public ICollection<string> Watched { get { return watched.Keys; } }

        // Watches exactly the active output devices.
        public void Sync()
        {
            if (disposed) return;
            HashSet<string> ids = new HashSet<string>();
            foreach (IMMDevice d in CoreAudio.ActiveRenderDevices(enumerator))
            {
                try { string id = CoreAudio.DeviceId(d); if (id.Length > 0) ids.Add(id); }
                finally { CoreAudio.Release(d); }
            }
            foreach (string id in new List<string>(watched.Keys))
                if (!ids.Contains(id)) Drop(id);
            foreach (string id in ids)
            {
                if (watched.ContainsKey(id)) continue;
                IMMDevice d;
                if (enumerator.GetDevice(id, out d) != 0 || d == null) continue;
                IAudioSessionManager2 mgr = CoreAudio.Activate<IAudioSessionManager2>(d);
                if (mgr == null) { CoreAudio.Release(d); continue; }
                Watch w = new Watch { Device = d, Manager = mgr, Notify = new SessionNotifier(id, sessionCreated) };
                try { mgr.RegisterSessionNotification(w.Notify); }
                catch (Exception ex) { Log.Write(ex); }
                watched[id] = w;
                // Windows only starts the notifications once the sessions have been listed.
                IAudioSessionEnumerator se;
                if (mgr.GetSessionEnumerator(out se) == 0) CoreAudio.Release(se);
            }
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
            if (disposed) return;
            disposed = true;
            foreach (string id in new List<string>(watched.Keys)) Drop(id);
            try { enumerator.UnregisterEndpointNotificationCallback(devices); } catch { }
            CoreAudio.Release(enumerator);
        }

        [ComVisible(true)]
        sealed class SessionNotifier : IAudioSessionNotification
        {
            readonly string device;
            readonly Action<string, string> created;
            public SessionNotifier(string device, Action<string, string> created) { this.device = device; this.created = created; }

            public int OnSessionCreated(object session)
            {
                string id = null;
                try
                {
                    IAudioSessionControl2 c = session as IAudioSessionControl2;
                    if (c == null || c.GetSessionInstanceIdentifier(out id) != 0) id = null;
                }
                catch (Exception) { id = null; }
                // One reference, not all: another watcher may hold this object's wrapper right now.
                finally { if (session != null && Marshal.IsComObject(session)) try { Marshal.ReleaseComObject(session); } catch { } }
                if (!string.IsNullOrEmpty(id))
                    try { created(device, id); } catch (Exception ex) { Log.Write(ex); }
                return 0;
            }
        }

        [ComVisible(true)]
        sealed class DeviceNotifier : IMMNotificationClient
        {
            readonly Action changed;
            public DeviceNotifier(Action changed) { this.changed = changed; }
            void Raise() { try { changed(); } catch (Exception ex) { Log.Write(ex); } }
            public int OnDeviceStateChanged(string id, int state) { Raise(); return 0; }
            public int OnDeviceAdded(string id) { Raise(); return 0; }
            public int OnDeviceRemoved(string id) { Raise(); return 0; }
            public int OnDefaultDeviceChanged(int flow, int role, string id) { return 0; }
            public int OnPropertyValueChanged(string id, PropertyKey key) { return 0; }
        }
    }
}
