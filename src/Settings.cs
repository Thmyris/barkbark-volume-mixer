// settings.txt in the data folder, one "key=value" per line:
//   look=rows | look=columns     the window's look (missing means columns)
//   gain.<device id>=0.50        the mixer's own volume for a device Windows cannot set (DeviceGains)
// Read once, written whole on every change. Used from the window's thread only.
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace BetterMixer
{
    public static class Settings
    {
        static Dictionary<string, string> values;

        static string FilePath { get { return Path.Combine(MixerForm.DataDir, "settings.txt"); } }

        static Dictionary<string, string> All()
        {
            if (values != null) return values;
            values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(FilePath))
                    foreach (string line in File.ReadAllLines(FilePath))
                    {
                        int eq = line.IndexOf('=');
                        if (eq > 0) values[line.Substring(0, eq).Trim()] = line.Substring(eq + 1).Trim();
                    }
            }
            catch (Exception ex) { Log.Write(ex); }
            return values;
        }

        public static string Get(string key)
        {
            string v;
            return All().TryGetValue(key, out v) ? v : null;
        }

        public static void Set(string key, string value)
        {
            string old = Get(key);
            if (old == value) return;
            All()[key] = value;
            try
            {
                StringBuilder sb = new StringBuilder();
                foreach (KeyValuePair<string, string> kv in values) sb.Append(kv.Key).Append('=').Append(kv.Value).AppendLine();
                Directory.CreateDirectory(MixerForm.DataDir);
                File.WriteAllText(FilePath, sb.ToString());
            }
            catch (Exception ex) { Log.Write(ex); }
        }

        public static bool LoadRows() { return Get("look") == "rows"; }
        public static void SaveRows(bool rows) { Set("look", rows ? "rows" : "columns"); }
    }
}
