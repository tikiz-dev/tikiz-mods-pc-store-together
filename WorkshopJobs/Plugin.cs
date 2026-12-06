using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.WorkshopJobs
{
    // Repair jobs without the branch manager: how many at a time (the game allows benches plus players, so 2 with one bench),
    // how many new ones per day, and customers who collect their finished PC even after closing time.
    [BepInPlugin("tikiz.workshopjobs", "Tikiz Workshop Jobs", "1.4.0.2")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private static Plugin I;
        private static ConfigEntry<string> atOnce, perDay;
        private static readonly AccessTools.FieldRef<ShopProgress, int> Due = AccessTools.FieldRefAccess<ShopProgress, int>("enquiryDue");
        private static readonly System.Reflection.PropertyInfo Play = AccessTools.Property(typeof(ShopProgress), "PlaySeconds");
        private static ConfigEntry<bool> lateCollect, autoAccept;
        private static readonly AccessTools.FieldRef<ShopProgress, CustomerSpawner> Spawner = AccessTools.FieldRefAccess<ShopProgress, CustomerSpawner>("repairSpawner");

        private void Awake()
        {
            I = this; L = Logger;
            Func<string[]> many = () => new[] { "game", "3", "4", "5", "6", "8", "10", "12", "16" };
            Func<string[]> daily = () => new[] { "game", "1", "2", "3", "4", "5", "6", "8", "10", "12", "16", "20" };
            atOnce = Config.Entry("Jobs", "AtOnce", "game", "Aufträge gleichzeitig", "Jobs at a time", null, many,
                help: "Das Spiel erlaubt Werkbänke plus Spieler, höchstens 8: allein mit einer Werkbank 2, mit drei Werkbänken 4. Fertige PCs, die auf Abholung warten, zählen nicht mit. Hier stellst du mehr ein, eine Werkbank brauchst du weiterhin.|The game allows workbenches plus players, at most 8: solo with one bench 2, with three benches 4. Finished PCs waiting for collection do not count. Set more here, you still need a workbench.",
                names: "game=Wie im Spiel/Like the game");
            perDay = Config.Entry("Jobs", "PerDay", "game", "Neue Aufträge pro Tag", "New jobs per day", null, daily,
                help: "So viele neue Auftragsangebote kommen an einem Tag. Das Spiel schickt bei offenem Laden nur alle 1 bis 2 Minuten eines, das sind etwa 6 am Tag. Stellst du mehr ein, kommen die Angebote entsprechend schneller, gleichmäßig über den Tag verteilt. Stellst du weniger ein, ist nach dieser Zahl Schluss. Die Zahl gleichzeitig gilt weiter.|This many new job offers arrive in one day. While the shop is open the game sends one only every 1 to 2 minutes, about 6 a day. Set more and the offers come faster to match, spread evenly over the day. Set fewer and they stop at that number. The number at a time still applies.",
                names: "game=Wie im Spiel/Like the game");
            autoAccept = Config.Entry("Jobs", "AutoAccept", false, "Aufträge automatisch annehmen", "Accept jobs automatically",
                help: "Jedes Angebot in der Mail wird sofort angenommen, solange Platz in der Werkstatt ist. Das gilt für alle Arten, auch Wunsch-PCs, bei denen das Material gleich bezahlt wird. Lern-Aufträge nimmst du weiter selbst an. Mit der Filialleitung spart das ihren Weg ins Büro.|Every offer in the mail is accepted at once as long as the workshop has room. That goes for every kind, custom PCs too, where the materials are paid right away. Lesson jobs stay yours to accept. With the branch manager this saves her walk to the office.");
            lateCollect = Config.Entry("Collect", "AfterClosing", true, "Abholen nach Ladenschluss", "Collection after closing",
                help: "Kunden holen fertige PCs auch ab, wenn der Laden schon zu ist, bis du den Tag beendest. Solange einer unterwegs ist, lässt sich der Tag erst nach dem Bezahlen beenden.|Customers collect finished PCs even when the shop is already closed, until you end the day. While one is on the way, the day can only be ended after they have paid.");
            var h = new Harmony("tikiz.workshopjobs");
            try { h.Patch(AccessTools.PropertyGetter(typeof(ShopProgress), "WorkshopCapacity"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterCapacity))); }
            catch (Exception e) { L.LogWarning("Jobs at a time not possible: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(ShopProgress), "MasterOfferService"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeOffer))); }
            catch (Exception e) { L.LogWarning("Jobs per day not possible: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(ShopProgress), "TickServiceOffers"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterOffers))); }
            catch (Exception e) { L.LogWarning("Faster offers not possible: " + e.Message); }
            try
            {
                h.Patch(AccessTools.Method(typeof(ShopProgress), "TickRepairs"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterTickRepairs)));
                foreach (string m in new[] { "TurnBackAtClosedDoors", "TickRepairVisitor" })
                    h.Patch(AccessTools.Method(typeof(Customer), m), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeCustomer)), finalizer: new HarmonyMethod(typeof(Plugin), nameof(EndCustomer)));
                h.Patch(AccessTools.PropertyGetter(typeof(CustomerSpawner), "AcceptingRetailCustomers"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterAccepting)));
            }
            catch (Exception e) { L.LogWarning("Collection after closing not possible: " + e.Message); }
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Workshop Jobs ready");
        }

        private static bool On { get { return I != null && I.enabled; } }

        private static int Number(string t) { int n = 0; foreach (char c in t) { if (c < '0' || c > '9') break; n = n * 10 + (c - '0'); } return n; }

        // ---------------------------------------------------------------- Jobs at a time
        // No bench stays no jobs. Whatever else raises it (the branch manager) is kept if it is higher.
        private static int toldCap;

        private static void AfterCapacity(ref int __result)
        {
            if (!On || __result <= 0) return;
            int n = Number(atOnce.Value);
            if (n > __result) { if (n != toldCap) { toldCap = n; L.LogInfo("Jobs at a time: " + n + " (game " + __result + ")"); } __result = n; }
        }

        // ---------------------------------------------------------------- Accept automatically
        // The same two calls the mail app makes when you press "accept"; the game checks room, licences and parts itself.
        private static readonly List<RepairJob> offers = new List<RepairJob>();
        private float nextAccept;

        private void Update()
        {
            if (!autoAccept.Value || Time.unscaledTime < nextAccept) return;
            nextAccept = Time.unscaledTime + 1.5f;
            try
            {
                StoreCareer c = StoreCareer.Instance;
                ShopProgress s = c != null ? c.Shop : null;
                if (s == null || s.Object == null || !s.Object.IsValid || !s.HasStateAuthority || s.FreeBuildActive) return;
                s.CopyRepairs(offers);
                for (int i = offers.Count - 1; i >= 0; i--)   // the oldest first
                {
                    RepairJob j = offers[i];
                    if (j.Status != RepairStatus.Offered || j.WalkIn || j.Beginner != 0) continue;
                    if (!s.ValidateRepairAction(j.Id, 0, s.Runner.LocalPlayer, out _)) continue;
                    s.RequestRepairAction(j.Id, 0);
                    L.LogInfo("Job " + j.Id + " accepted automatically (" + j.Kind + ")");
                    return;   // one at a time, the next one in a moment
                }
            }
            catch (Exception e) { nextAccept = Time.unscaledTime + 30f; L.LogWarning("Accept automatically: " + e.Message); }
        }

        // ---------------------------------------------------------------- Jobs per day
        private static readonly List<RepairJob> jobs = new List<RepairJob>();

        private static bool BeforeOffer(ShopProgress __instance, bool beginner, ref bool __result)
        {
            try
            {
                int limit = Number(perDay.Value);
                if (!On || limit <= 0 || beginner) return true;
                StoreCareer c = StoreCareer.Instance;
                if (c == null || c.Clock == null) return true;
                int day = c.Clock.Day, today = 0;
                __instance.CopyRepairs(jobs);
                foreach (RepairJob j in jobs) if (!j.WalkIn && RepairRules.Day(j.OfferedAt) == day) today++;
                if (today < limit) return true;
                __result = false;
                return false;
            }
            catch (Exception) { return true; }
        }

        // ---------------------------------------------------------------- Pace of the offers
        // The game draws the moment of the next offer (enquiryDue, in seconds of play) 60 to 120 seconds ahead, which makes
        // about 6 offers in a day. With more jobs per day chosen the wait is cut so that this many fit into the open day,
        // spread evenly; the game then makes the offer itself, with all its own rules. No extra setting for the player.
        private static int toldPace;

        private static void AfterOffers(ShopProgress __instance)
        {
            try
            {
                int limit = Number(perDay.Value);
                if (!On || limit <= 0 || !__instance.HasStateAuthority) return;
                StoreCareer c = StoreCareer.Instance;
                if (c == null || c.Clock == null) return;
                int max = Mathf.Max(5, Mathf.RoundToInt(c.Clock.OpenDuration / limit));
                if (max >= 120) return;   // the game is fast enough for this many
                int due = Due(__instance);
                if (due < 0) return;
                int play = (int)Play.GetValue(__instance, null);
                if (due - play <= max) return;
                int min = Mathf.Max(3, max * 6 / 10);
                Due(__instance) = play + UnityEngine.Random.Range(min, max + 1);
                if (toldPace != max) { toldPace = max; L.LogInfo("Offers every " + min + " to " + max + " s for " + limit + " jobs a day (game 60 to 120)"); }
            }
            catch (Exception) { }
        }
        // ---------------------------------------------------------------- Collection after closing
        // The game sends collection customers only while the shop is open. After closing this sends them as well,
        // and while one of them is busy the closed shop does not count as closed for them.
        private static float nextLate;

        private static bool Late(ShopPhase p) { return p == ShopPhase.Closing || p == ShopPhase.AfterHours; }

        private static void AfterTickRepairs(ShopProgress __instance)
        {
            if (!On || !lateCollect.Value || Time.unscaledTime < nextLate) return;
            nextLate = Time.unscaledTime + 2f;
            try
            {
                StoreCareer c = StoreCareer.Instance;
                if (c == null || c.Clock == null || !Late(c.Clock.Phase) || !__instance.HasStateAuthority || __instance.FreeBuildActive) return;
                CheckoutStation desk = __instance.RepairDesk;
                CustomerSpawner spawner = Spawner(__instance);
                if (desk == null || spawner == null) return;
                int now = __instance.RepairNow;
                __instance.CopyRepairs(jobs);
                foreach (RepairJob j in jobs)
                {
                    if (j.Status != RepairStatus.CollectionScheduled || now < j.CollectAt || Customer.RepairVisitor(j.Id) != null || __instance.CollectionTravelRemaining(j.Id) > 0f) continue;
                    if (spawner.MasterSpawnRepairVisitor(j, desk)) L.LogInfo("Collection after closing: job " + j.Id);
                }
            }
            catch (Exception e) { nextLate = Time.unscaledTime + 30f; L.LogWarning("Collection after closing: " + e.Message); }
        }

        [ThreadStatic] private static bool collector;

        private static void BeforeCustomer(Customer __instance)
        {
            collector = false;
            try
            {
                if (!On || !lateCollect.Value || __instance.RepairJobId == 0 || __instance.Home == null || __instance.Home.Shop == null) return;
                if (!__instance.Home.Shop.TryRepair(__instance.RepairJobId, out RepairJob j)) return;
                collector = j.Status == RepairStatus.CollectionScheduled || j.Status == RepairStatus.CollectionWaiting || j.Status == RepairStatus.Payment;
            }
            catch (Exception) { collector = false; }
        }

        private static Exception EndCustomer(Exception __exception) { collector = false; return __exception; }

        private static void AfterAccepting(CustomerSpawner __instance, ref bool __result)
        {
            if (__result || !collector) return;
            StoreCareer c = StoreCareer.Instance;
            if (c != null && c.Clock != null && Late(c.Clock.Phase)) __result = true;
        }
    }
}
