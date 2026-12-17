// Levels for apps that aren't playing. An app that only plays now and then (a notification sound)
// is only on the mixer while it plays, too briefly to set. So the mixer remembers every app it has
// met, and a level set for one while it isn't playing (its greyed row) is saved: the app gets that
// level every time it starts playing again, on any device, also while the window is in the tray.
// Moving the slider of an app that has a saved level, while it plays, changes the saved level too.
//
// An app is known by Mixer.AppKey: its own name and what it plays ("Discord|voice"), as names and
// hiding are, so the level holds across restarts and app updates. Kept in settings.txt:
//   app.<key>=<level>\t<name>\t<icon>\t<seen>  an app the mixer has met: its last known level ("-"
//                                              when not known), the name it had on the mixer, its
//                                              icon source, UTC ticks when last seen playing
//   level.<key>=0.30                           its saved level
using System;
using System.Collections.Generic;
using System.Globalization;

namespace BarkBarkMixer
{
    public static class AppLevels
    {
        public sealed class Known
        {
            public string Key = "", Name = "", Icon = "";
            public float Level = -1f;   // -1: not known
            public long Seen;           // UTC ticks when last seen playing (0: unknown)
        }

        const string AppPrefix = "app.", LevelPrefix = "level.";
        static long lastTick;

        static long Now()
        {
            long t = DateTime.UtcNow.Ticks;
            if (t <= lastTick) t = lastTick + 1;
            return lastTick = t;
        }

        public static bool TryGet(string key, out float level)
        {
            level = -1f;
            string v = Settings.Get(LevelPrefix + key);
            if (v == null || !float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out level)) return false;
            level = Session.Clamp(level);
            return true;
        }

        public static bool Has(string key) { float l; return TryGet(key, out l); }

        public static void Set(string key, float level)
        {
            if (string.IsNullOrEmpty(key)) return;
            Settings.Set(LevelPrefix + key, Session.Clamp(level).ToString("0.00", CultureInfo.InvariantCulture));
        }

        // Forgets the app and its saved level.
        public static void Forget(string key)
        {
            Settings.Remove(LevelPrefix + key);
            Settings.Remove(AppPrefix + key);
        }

        public static Known Get(string key)
        {
            string v = Settings.Get(AppPrefix + key);
            return v == null ? null : Parse(key, v);
        }

        // Every app met, most recently seen first (then by name).
        public static List<Known> All()
        {
            List<Known> list = new List<Known>();
            foreach (KeyValuePair<string, string> kv in Settings.WithPrefix(AppPrefix))
                list.Add(Parse(kv.Key.Substring(AppPrefix.Length), kv.Value));
            list.Sort(delegate(Known a, Known b)
            {
                int c = b.Seen.CompareTo(a.Seen);
                return c != 0 ? c : string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            return list;
        }

        static Known Parse(string key, string v)
        {
            string[] p = v.Split('\t');
            Known k = new Known { Key = key };
            float l;
            if (p.Length > 0 && float.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out l)) k.Level = Session.Clamp(l);
            k.Name = p.Length > 1 && p[1].Length > 0 ? p[1] : key.Split('|')[0];
            k.Icon = p.Length > 2 ? p[2] : "";
            long seen;
            if (p.Length > 3 && long.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out seen)) k.Seen = seen;
            return k;
        }

        // Notes an app the mixer met, with its name and icon; level -1 keeps the one noted before.
        // touch updates when it was last seen (false avoids rewriting settings.txt while it keeps playing).
        // Written only when something changed.
        public static void Remember(string key, string name, string icon, float level, bool touch)
        {
            if (string.IsNullOrEmpty(key)) return;
            Known old = Get(key);
            if (level < 0 && old != null) level = old.Level;
            long seen = touch || old == null ? Now() : old.Seen;
            // settings.txt trims values, so nothing may start or end with a tab: "-" is "not known".
            string lv = level < 0 ? "-" : Session.Clamp(level).ToString("0.00", CultureInfo.InvariantCulture);
            Settings.Set(AppPrefix + key, lv + "\t" + Clean(name) + "\t" + Clean(icon) + "\t" + seen.ToString(CultureInfo.InvariantCulture));
        }

        public static void Remember(string key, string name, string icon, float level)
        {
            Remember(key, name, icon, level, true);
        }

        // Notes an app's last level, when the app is known.
        public static void RememberLevel(string key, float level)
        {
            Known k = Get(key);
            if (k != null) Remember(key, k.Name, k.Icon, level, true);
        }

        static string Clean(string s) { return (s ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ').Trim(); }

        // The level a row of the app shows while it isn't playing: its saved level, else the last
        // one known, else 100%.
        public static float Shown(string key)
        {
            float l;
            if (TryGet(key, out l)) return l;
            Known k = Get(key);
            return k != null && k.Level >= 0 ? k.Level : 1f;
        }
    }
}
