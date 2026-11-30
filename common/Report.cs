using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using BepInEx;
using BepInEx.Configuration;
using UnityEngine;

namespace Tikiz.Common
{
    // Writes a report file on request. Nothing is ever sent by itself: the player sees the file and decides whether to attach it.
    internal static class Report
    {
        internal const string IssueUrl = "https://github.com/tikiz-dev/tikiz-mods-pc-store-together/issues/new/choose";

        private static string Clean(string t)
        {
            string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (!string.IsNullOrEmpty(home)) { t = Swap(t, home, "<user>"); t = Swap(t, home.Replace('\\', '/'), "<user>"); }
            foreach (string name in new[] { Environment.UserName, Environment.MachineName })
                if (!string.IsNullOrEmpty(name) && name.Length >= 3) t = Swap(t, name, "<user>");
            return t;
        }

        private static string Swap(string t, string a, string b)
        {
            var s = new StringBuilder(); int i = 0;
            while (true)
            {
                int j = t.IndexOf(a, i, StringComparison.OrdinalIgnoreCase);
                if (j < 0) return s.Append(t, i, t.Length - i).ToString();
                s.Append(t, i, j - i).Append(b); i = j + a.Length;
            }
        }

        internal static string Write(List<PluginInfo> mods)
        {
            var s = new StringBuilder();
            s.AppendLine("Tikiz Mods report " + DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture));
            s.AppendLine("Game " + Application.version + ", Unity " + Application.unityVersion + ", BepInEx " + typeof(BaseUnityPlugin).Assembly.GetName().Version + ", language " + PcStore.Localization.Loc.CurrentCode);
            s.AppendLine("System " + SystemInfo.operatingSystem + ", " + Screen.width + "x" + Screen.height);
            s.AppendLine().AppendLine("All loaded mods:");
            foreach (PluginInfo p in BepInEx.Bootstrap.Chainloader.PluginInfos.Values) s.AppendLine("  " + p.Metadata.Name + " " + p.Metadata.Version + " (" + p.Metadata.GUID + ")");
            foreach (PluginInfo p in mods)
            {
                s.AppendLine().AppendLine("Settings of " + p.Metadata.Name + ":");
                foreach (ConfigDefinition d in p.Instance.Config.Keys) s.AppendLine("  " + d.Section + "." + d.Key + " = " + Convert.ToString(p.Instance.Config[d].BoxedValue, CultureInfo.InvariantCulture));
            }
            s.AppendLine().AppendLine("Log:");
            var lines = new List<string>();
            try
            {
                using (var f = new FileStream(Path.Combine(Paths.BepInExRootPath, "LogOutput.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var rd = new StreamReader(f, Encoding.UTF8)) { string l; while ((l = rd.ReadLine()) != null) lines.Add(l); }
            }
            catch (Exception e) { lines.Add("Log not readable: " + e.Message); }
            int from = Math.Max(0, lines.Count - 600);
            if (from > 0) s.AppendLine("  (" + from + " earlier lines left out)");
            for (int i = from; i < lines.Count; i++) s.AppendLine(lines[i]);
            string dir = Path.Combine(Paths.BepInExRootPath, "Tikiz-Reports");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "Tikiz-Report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt");
            File.WriteAllText(path, Clean(s.ToString()), new UTF8Encoding(false));
            return path;
        }

        internal static void Show(string path)
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch (Exception) { }
        }
    }
}
