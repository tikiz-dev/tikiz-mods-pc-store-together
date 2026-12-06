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

        internal const string InfoUrl = "https://tikiz.dev/berichte";
        private const string UploadUrl = "https://tikiz.dev/api/report";

        internal static string Write(List<PluginInfo> mods) { return Save(Build(mods)); }

        // kind: "Bug" oder "Suggestion" (vom Formular), Titel und Beschreibung stehen dann ganz oben. Das Protokoll geht immer mit.
        internal static string Build(List<PluginInfo> mods, string kind = null, string title = null, string desc = null, string user = null, string about = null)
        {
            var s = new StringBuilder();
            if (kind != null)
            {
                s.AppendLine("Type: " + kind);
                if (!string.IsNullOrEmpty(about)) s.AppendLine("Mods: " + about);
                s.AppendLine("User: " + (string.IsNullOrEmpty(user) ? "(none)" : user.Trim().Replace("\n", " ")));
                s.AppendLine("Title: " + (string.IsNullOrEmpty(title) ? "(none)" : title.Trim().Replace("\n", " ")));
                s.AppendLine("Description:");
                s.AppendLine(string.IsNullOrEmpty(desc) ? "(none)" : desc.Trim());
                s.AppendLine();
            }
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
            List<string> lines = Log();
            int from = Math.Max(0, lines.Count - 3000);
            if (from > 0) s.AppendLine("  (" + from + " earlier lines left out)");
            for (int i = from; i < lines.Count; i++) s.AppendLine(lines[i]);
            return Clean(s.ToString());
        }

        internal static string Save(string text)
        {
            string name = "Tikiz-Report-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".txt";
            // On the desktop nobody has to search for it. If that is not possible, the file goes next to the game as before.
            try
            {
                string desk = Desktop();
                if (desk.Length > 0) { string onDesk = Path.Combine(desk, name); File.WriteAllText(onDesk, text, new UTF8Encoding(false)); return onDesk; }
            }
            catch (Exception) { }
            string dir = Path.Combine(Paths.BepInExRootPath, "Tikiz-Reports");
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, name);
            File.WriteAllText(path, text, new UTF8Encoding(false));
            return path;
        }

        private static List<string> Log()
        {
            var lines = new List<string>();
            try
            {
                using (var f = new FileStream(Path.Combine(Paths.BepInExRootPath, "LogOutput.log"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (var rd = new StreamReader(f, Encoding.UTF8)) { string l; while ((l = rd.ReadLine()) != null) lines.Add(l); }
            }
            catch (Exception e) { lines.Add("Log not readable: " + e.Message); }
            return lines;
        }

        // The short version fits into a comment: the player only pastes it. "about" may be null when no mod was picked.
        internal static string Short(PluginInfo about)
        {
            var s = new StringBuilder();
            s.AppendLine("Tikiz report" + (about == null ? "" : ": " + about.Metadata.Name + " " + about.Metadata.Version));
            s.AppendLine("Game " + Application.version + ", BepInEx " + typeof(BaseUnityPlugin).Assembly.GetName().Version + ", language " + PcStore.Localization.Loc.CurrentCode + ", " + SystemInfo.operatingSystem);
            var mine = new List<string>(); var other = new List<string>();
            foreach (PluginInfo p in BepInEx.Bootstrap.Chainloader.PluginInfos.Values)
                (p.Metadata.GUID.StartsWith("tikiz.", StringComparison.Ordinal) ? mine : other).Add(p.Metadata.Name.Replace("Tikiz ", "") + " " + p.Metadata.Version);
            s.AppendLine("Tikiz mods: " + string.Join(", ", mine.ToArray()));
            s.AppendLine("Other mods: " + (other.Count == 0 ? "none" : string.Join(", ", other.ToArray())));
            var bad = new List<string>();
            foreach (string l in Log())
                if (l.StartsWith("[Error", StringComparison.Ordinal) || l.StartsWith("[Fatal", StringComparison.Ordinal) || l.Contains("Exception")) bad.Add(l.Length > 220 ? l.Substring(0, 220) : l);
            s.AppendLine("Last errors in the log: " + (bad.Count == 0 ? "none" : bad.Count + " in total, the last ones:"));
            for (int i = Math.Max(0, bad.Count - 6); i < bad.Count; i++) s.AppendLine("  " + bad[i]);
            s.AppendLine().Append("What happened / Was ist passiert: ");
            return Clean(s.ToString());
        }

        // Sends the report to tikiz.dev, only ever after the player's click. done gets the code, or null and a reason. Runs on the main thread.
        internal static void Upload(string text, PluginInfo about, Action<string, string> done)
        {
            try
            {
                string mod = about == null ? "tikiz.settings" : about.Metadata.GUID, v = about == null ? "0" : about.Metadata.Version.ToString();
                string url = UploadUrl + "?game=pcstore&mod=" + Uri.EscapeDataString(mod) + "&v=" + Uri.EscapeDataString(v)
                    + "&gv=" + Uri.EscapeDataString(Keep(Application.version, " ", 40)) + "&lang=" + Uri.EscapeDataString(Keep(PcStore.Localization.Loc.CurrentCode, "", 10));
                byte[] body = Fit(text, 950000);
                var req = new UnityEngine.Networking.UnityWebRequest(url, "POST");
                req.uploadHandler = new UnityEngine.Networking.UploadHandlerRaw(body) { contentType = "text/plain; charset=utf-8" };
                req.downloadHandler = new UnityEngine.Networking.DownloadHandlerBuffer();
                req.SetRequestHeader("Content-Type", "text/plain; charset=utf-8");
                req.SetRequestHeader("User-Agent", "TikizMods/" + v);
                req.timeout = 15;
                req.SendWebRequest().completed += delegate
                {
                    string code = null, why;
                    try
                    {
                        string answer = req.downloadHandler != null ? req.downloadHandler.text ?? "" : "";
                        var m = System.Text.RegularExpressions.Regex.Match(answer, "\"code\"\\s*:\\s*\"([A-Z0-9]{5,6})\"");
                        if (req.responseCode == 200 && m.Success) { code = m.Groups[1].Value; why = ""; }
                        else why = req.responseCode > 0 ? "HTTP " + req.responseCode : (req.error ?? "no answer");
                    }
                    catch (Exception e) { why = e.Message; }
                    finally { req.Dispose(); }
                    done(code, why);
                };
            }
            catch (Exception e) { done(null, e.Message); }
        }

        // Only letters, digits, dots, dashes (and what extra allows), so the server never refuses the address
        private static string Keep(string t, string extra, int max)
        {
            var s = new StringBuilder();
            foreach (char c in t ?? "") if (s.Length < max && (char.IsLetterOrDigit(c) && c < 128 || c == '.' || c == '-' || c == '_' || extra.IndexOf(c) >= 0)) s.Append(c);
            return s.Length == 0 ? "unknown" : s.ToString();
        }

        // Keeps the head of the report and as much of the end of the log as fits
        private static byte[] Fit(string text, int max)
        {
            var enc = new UTF8Encoding(false);
            byte[] all = enc.GetBytes(text);
            if (all.Length <= max) return all;
            int cut = text.IndexOf("\nLog:", StringComparison.Ordinal);
            string head = (cut < 0 ? "" : text.Substring(0, cut + 5)) + "\n  (log shortened to fit)\n";
            string tail = text.Substring(cut < 0 ? 0 : cut + 5);
            while (tail.Length > 0 && enc.GetByteCount(head) + enc.GetByteCount(tail) > max) tail = tail.Substring(Math.Max(1, tail.Length / 10));
            return enc.GetBytes(head + tail);
        }

        internal static bool Copy(string text)
        {
            try { GUIUtility.systemCopyBuffer = text; return true; } catch (Exception) { return false; }
        }

        // Comment page of the mod on Nexus: every player who downloaded there already has an account
        internal static string NexusUrl(PluginInfo about)
        {
            int id;
            switch (about == null ? "" : about.Metadata.GUID)
            {
                case "tikiz.benchautopilot": id = 18; break;
                case "tikiz.stockmanager": id = 19; break;
                case "tikiz.crate": id = 21; break;
                case "tikiz.autoday": id = 22; break;
                case "tikiz.screwhelper": id = 23; break;
                case "tikiz.realnames": id = 24; break;
                case "tikiz.quicksell": id = 25; break;
                case "tikiz.racksigns": id = 26; break;
                case "tikiz.skipintro": id = 27; break;
                case "tikiz.rackfix": id = 30; break;
                case "tikiz.smarthelpers": id = 31; break;
                case "tikiz.tablet": id = 32; break;
                default: id = 20; break;
            }
            return "https://www.nexusmods.com/pcstoretogether/mods/" + id + "?tab=posts";
        }

        // The form on GitHub with mod and game version already filled in
        internal static string GitHubUrl(PluginInfo about, string code)
        {
            string url = "https://github.com/tikiz-dev/tikiz-mods-pc-store-together/issues/new?template=problem.yml&version=" + Uri.EscapeDataString(Application.version);
            if (about != null) url += "&mod=" + Uri.EscapeDataString(about.Metadata.Name);
            return code == null ? url : url + "&report=" + Uri.EscapeDataString("Report code " + code);
        }

        private static string Desktop()
        {
            string d = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            return !string.IsNullOrEmpty(d) && Directory.Exists(d) ? d : "";
        }

        internal static bool OnDesktop(string path)
        {
            string d = Desktop();
            return d.Length > 0 && string.Equals(Path.GetDirectoryName(path), d, StringComparison.OrdinalIgnoreCase);
        }

        internal static void Show(string path)
        {
            try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + path + "\""); } catch (Exception) { }
        }
    }
}
