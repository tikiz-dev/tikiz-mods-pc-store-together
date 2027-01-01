using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using BepInEx;
using PcStore;
using PcStore.Audio;
using PcStore.Economy;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.StockManager
{
    // Reserve, prices and lost sales, one small text file per career slot
    internal static class Store
    {
        internal static int Reserve = 1, Percent = 10;
        private static readonly Dictionary<int, int> own = new Dictionary<int, int>();
        internal static readonly Dictionary<string, int> Lost = new Dictionary<string, int>();
        private static int slot = -1;
        private static bool dirty;
        private static float saveAt;

        private static string FilePath(int s) { return Path.Combine(Paths.ConfigPath, "tikiz.stockmanager.slot" + s + ".txt"); }

        internal static int Day { get { StoreCareer c = StoreCareer.Instance; return c != null && c.Clock != null && c.Clock.Object != null && c.Clock.Object.IsValid ? c.Clock.Day : 0; } }

        internal static int ReserveOf(int part) { return own.TryGetValue(part, out int n) ? n : Reserve; }

        internal static void SetReserve(int part, int n)
        {
            n = Mathf.Clamp(n, 0, 9);
            if (n == Reserve) own.Remove(part); else own[part] = n;
            Touch();
        }

        internal static void SetAll(int n) { Reserve = Mathf.Clamp(n, 0, 9); own.Clear(); Touch(); }

        internal static void SetPercent(int n) { Percent = Mathf.Clamp(n, -50, 100); Touch(); }

        internal static void Miss(SaleMiss reason, int category, int part, int units)
        {
            string key = Day + " " + (int)reason + " " + category + " " + part;
            Lost.TryGetValue(key, out int n);
            Lost[key] = n + units;
            Touch();
        }

        private static void Touch() { dirty = true; saveAt = Time.unscaledTime + 5f; }

        internal static void Tick()
        {
            StoreCareer c = StoreCareer.Instance;
            int now = c != null && Stock.Ready ? c.ActiveSlot : -1;
            if (now != slot) { Save(); slot = now; Load(); }
            if (dirty && Time.unscaledTime >= saveAt) Save();
        }

        // Switched off: what is open is saved, and at the next Tick the file of the shop that is loaded then is read
        internal static void Leave() { Save(); slot = -1; }

        private static void Load()
        {
            own.Clear(); Lost.Clear(); Reserve = 1; Percent = 10; dirty = false;
            if (slot < 0) return;
            try
            {
                foreach (string line in SlotFile.Read(FilePath(slot), Plugin.L))
                {
                    string[] f = line.Split(' ');
                    if (f.Length == 2 && f[0] == "reserve") Reserve = int.Parse(f[1]);
                    else if (f.Length == 2 && f[0] == "percent") Percent = int.Parse(f[1]);
                    else if (f.Length == 3 && f[0] == "own") own[int.Parse(f[1])] = int.Parse(f[2]);
                    else if (f.Length == 6 && f[0] == "lost") Lost[f[1] + " " + f[2] + " " + f[3] + " " + f[4]] = int.Parse(f[5]);
                }
            }
            catch (Exception e) { Plugin.L.LogWarning("Settings file: " + e.Message); }
        }

        internal static void Save()
        {
            if (!dirty || slot < 0) return;
            dirty = false;
            try
            {
                var b = new StringBuilder();
                b.AppendLine("reserve " + Reserve); b.AppendLine("percent " + Percent);
                foreach (KeyValuePair<int, int> o in own) b.AppendLine("own " + o.Key + " " + o.Value);
                int today = Day;
                // The last seven days. Days after today come from a save that was not kept.
                foreach (KeyValuePair<string, int> l in new List<KeyValuePair<string, int>>(Lost))
                {
                    int day = int.Parse(l.Key.Substring(0, l.Key.IndexOf(' ')));
                    if (today > 0 && (day <= today - 7 || day > today)) Lost.Remove(l.Key); else b.AppendLine("lost " + l.Key + " " + l.Value);
                }
                SlotFile.Write(FilePath(slot), b.ToString());
            }
            catch (Exception e) { Plugin.L.LogWarning("Settings file: " + e.Message); }
        }
    }
}
