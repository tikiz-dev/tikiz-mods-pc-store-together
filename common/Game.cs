using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore.Bench;
using PcStore.Interaction;
using PcStore.Localization;
using PcStore.Parts;
using PcStore.Shop;
using UnityEngine;

namespace Tikiz.Common
{
    internal static class Lang
    {
        // German if the game runs in German, English for every other language.
        internal static string T(string german, string english)
        {
            string code = Loc.CurrentCode;
            return code != null && code.StartsWith("de", StringComparison.OrdinalIgnoreCase) ? german : english;
        }

        // Config entry with a German and an English label for the settings tab.
        internal static ConfigEntry<V> Entry<V>(this ConfigFile file, string section, string key, V value, string de, string en, AcceptableValueBase range = null, object extra = null)
        {
            object[] tags = extra == null ? new object[] { "de:" + de, "en:" + en } : new object[] { "de:" + de, "en:" + en, extra };
            return file.Bind(section, key, value, new ConfigDescription(en, range, tags));
        }

        internal static ConfigEntry<V> Hidden<V>(this ConfigFile file, string section, string key, V value, string text)
        {
            return file.Bind(section, key, value, new ConfigDescription(text, null, "hidden"));
        }
    }

    // State shared between the separate mods. Only framework types, so every DLL can read it.
    internal static class Shared
    {
        // Parts an unfinished repair is waiting for, by job. Written by the bench autopilot, read by the office clerk.
        internal static Dictionary<int, int[]> Needs
        {
            get
            {
                var d = AppDomain.CurrentDomain.GetData("tikiz.needs") as Dictionary<int, int[]>;
                if (d == null) { d = new Dictionary<int, int[]>(); AppDomain.CurrentDomain.SetData("tikiz.needs", d); }
                return d;
            }
        }

        internal static HashSet<object> Busy
        {
            get
            {
                var s = AppDomain.CurrentDomain.GetData("tikiz.busy") as HashSet<object>;
                if (s == null) { s = new HashSet<object>(); AppDomain.CurrentDomain.SetData("tikiz.busy", s); }
                return s;
            }
        }
    }

    internal static class Game
    {
        private static readonly AccessTools.FieldRef<BenchInteractor, PcAssembly> Machine = AccessTools.FieldRefAccess<BenchInteractor, PcAssembly>("assembly");
        private static BenchInteractor bench;
        private static float nextFind;

        internal static bool Host(PcAssembly a) { return a != null && a.Object != null && a.Object.IsValid && a.IsDocumentReady && a.HasStateAuthority; }

        // The PC on the bench the player is using right now
        internal static PcAssembly Current()
        {
            if (bench == null || !bench.isActiveAndEnabled)
            {
                bench = null;
                if (Time.unscaledTime < nextFind) return null;
                nextFind = Time.unscaledTime + 0.5f;
                foreach (BenchInteractor b in UnityEngine.Object.FindObjectsByType<BenchInteractor>(FindObjectsInactive.Exclude))
                    if (b.isActiveAndEnabled) { bench = b; break; }
                if (bench == null) return null;
            }
            PcAssembly a = Machine(bench);
            return Host(a) ? a : null;
        }

        internal static string KeyText(UnityEngine.InputSystem.Key k) { string t = k.ToString(); if (t == "NumpadPlus") return "Num +"; if (t == "NumpadMinus") return "Num -"; return t.StartsWith("Digit") ? t.Substring(5) : t.StartsWith("Numpad") ? "Num " + t.Substring(6) : t; }

        internal static string Cut(string t, int n) { return t.Length <= n ? t : t.Substring(0, n - 1).TrimEnd() + "…"; }

        internal static string Money(long cents) { return CommerceText.Money(cents); }

        internal static bool Server(ShopProgress s) { return s != null && s.Object != null && s.Object.IsValid && s.IsReady && s.HasStateAuthority && !s.FreeBuildActive; }

        internal static string Label(PcAssembly a, SlotInfo s)
        {
            PartDefinition d = a.GetInstalledIn(s.Id);
            return d != null ? Kind(s.Category) + ": " + d.displayName : Kind(s.Category);
        }

        internal static string Kind(PartCategory c)
        {
            switch (c)
            {
                case PartCategory.Motherboard: return Lang.T("Mainboard", "Motherboard");
                case PartCategory.Cpu: return "CPU";
                case PartCategory.CpuCooler: return Lang.T("Kühler", "Cooler");
                case PartCategory.Ram: return "RAM";
                case PartCategory.Gpu: return Lang.T("Grafikkarte", "Graphics card");
                case PartCategory.Psu: return Lang.T("Netzteil", "Power supply");
                case PartCategory.Storage: return Lang.T("Laufwerk", "Drive");
                case PartCategory.CaseFan: return Lang.T("Lüfter", "Fan");
                case PartCategory.CasePanel: return Lang.T("Gehäusedeckel", "Case panel");
                case PartCategory.Usb: return Lang.T("USB-Stick", "USB stick");
                default: return c.ToString();
            }
        }

        // Slot that has to be emptied before this one, -1 = none
        internal static int Before(PcAssembly a, SlotInfo s)
        {
            foreach (int b in s.BlockedByIds) if (a.GetInstalledPartId(b) != 0) return b;
            foreach (SlotInfo o in a.Slots)
            {
                if (o.Id == s.Id || a.GetInstalledPartId(o.Id) == 0) continue;
                if (o.HostSlotId == s.Id) return o.Id;
                if (Array.IndexOf(o.PrereqIds, s.Id) >= 0) return o.Id;
            }
            return -1;
        }

        internal static bool AnyStandoff(PcAssembly a, SlotInfo s)
        {
            for (int k = 0; k < s.PreFastenerCount; k++) if (a.GetFastenerProgress(s.Id, k, FastenerPhase.PreInstall) > 0f) return true;
            return false;
        }

        internal static string Why(string reason)
        {
            if (reason == "Power it down first.") return Lang.T("Bitte zuerst den PC ausschalten.", "Power the PC down first.");
            if (reason == "Put it on a bench first.") return Lang.T("Der PC muss auf einer Werkbank stehen.", "The PC has to be on a workbench.");
            return string.IsNullOrEmpty(reason) ? Lang.T("Das geht gerade nicht.", "Not possible right now.") : reason;
        }
    }
}
