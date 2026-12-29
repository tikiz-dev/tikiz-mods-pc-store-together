using System;
using System.Collections.Generic;
using BepInEx.Configuration;
using UnityEngine;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.BranchManager
{
    // What the money goes to first. A post that cannot pay for what it needs keeps that amount back from the posts below it.
    public sealed partial class Plugin
    {
        private const string RankDefault = "jobs,business,bought,own,buy,stock";
        private static readonly string[] Posts = RankDefault.Split(',');
        private ConfigEntry<string> rank;
        private readonly Dictionary<string, long> held = new Dictionary<string, long>();
        private readonly Dictionary<string, float> tryNext = new Dictionary<string, float>();
        private string rankRead;
        private string[] rankNow;

        private void InitMoney()
        {
            rank = Config.Entry("Money", "Order", RankDefault, "Wofür zuerst Geld ausgegeben wird", "What money is spent on first", null, "order", group: "2|Geld|Money", help: "Was oben steht, wird zuerst bezahlt. Reicht das Geld für einen Posten nicht, wird es dafür zurückgehalten, und was darunter steht, bekommt nur den Rest. Mit der Maus ziehen oder mit den Pfeilen verschieben.|What is on top is paid first. If the money is not enough for one of them, it is kept back for it, and what stands below only gets the rest. Drag with the mouse or move with the arrows.", names: "jobs=Teile für Kundenaufträge/Parts for customer jobs;business=Ware für Firmenbestellungen/Stock for business orders;bought=Teile für angekaufte PCs/Parts for bought PCs;own=Teile für selbst gebaute PCs/Parts for PCs built for sale;buy=PCs und Teile ankaufen/Buying PCs and parts;stock=Ware für die Regale/Stock for the shelves");
        }

        // The order from the settings, with everything in it exactly once
        private string[] Rank()
        {
            if (rankNow != null && rankRead == rank.Value) return rankNow;
            var l = new List<string>();
            foreach (string p in rank.Value.Split(',')) { string k = p.Trim(); if (Array.IndexOf(Posts, k) >= 0 && !l.Contains(k)) l.Add(k); }
            // a post that is new since the last version goes where it stands by default
            for (int i = 0; i < Posts.Length; i++) if (!l.Contains(Posts[i])) l.Insert(Math.Min(i, l.Count), Posts[i]);
            string clean = string.Join(",", l.ToArray());
            if (clean != rank.Value) rank.Value = clean;
            rankRead = rank.Value;
            return rankNow = l.ToArray();
        }

        private long Kept(string post) { held.TryGetValue(post, out long n); return n; }

        private long KeptAll { get { long n = 0L; foreach (long v in held.Values) n += v; return n; } }

        // Money that is kept back for what comes before this post
        private long Ahead(string post)
        {
            long n = 0L;
            foreach (string p in Rank()) { if (p == post) break; n += Kept(p); }
            return n;
        }

        private bool Throttled(string post) { return tryNext.TryGetValue(post, out float t) && Time.time < t; }

        private bool DoMoney()
        {
            foreach (string p in Rank())
            {
                bool did = p == "jobs" ? DoJobParts() : p == "business" ? DoBusinessStock() : p == "bought" ? DoBoughtParts() : p == "own" ? DoOwnParts() : p == "buy" ? DoTrade() : DoStock();
                if (did) return true;
            }
            return false;
        }
    }
}