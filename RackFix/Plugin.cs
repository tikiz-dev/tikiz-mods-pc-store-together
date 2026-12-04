using System;
using System.Collections.Generic;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using PcStore;
using PcStore.Parts;
using PcStore.Player;
using PcStore.World;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.RackFix
{
    // Fixes for the storage racks that hold cartons, and one for the shop since game 1.4.0.
    // 1. A rack whose bays are all taken could not be picked up: the game only offers that on an empty bay. Now holding E packs the rack wherever you aim at it, a short press still takes the carton.
    // 2. Aiming at the board of a bay ended up in the bay below: the game follows the line of sight past the board to the middle of the rack. Now the board that is hit counts.
    [BepInPlugin("tikiz.rackfix", "Tikiz Rack Fix", "1.4.0.1")]
    public sealed class Plugin : BaseUnityPlugin
    {
        private static ManualLogSource L;
        private static Plugin I;
        private static ConfigEntry<bool> aim, hold, trace, street;
        private static readonly List<GameObject> hidden = new List<GameObject>();
        private const float TapSeconds = 0.45f;

        private static readonly AccessTools.FieldRef<FirstPersonInteractor, CarriedObject> Carried = AccessTools.FieldRefAccess<FirstPersonInteractor, CarriedObject>("carried");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, CarriedObject> PickTarget = AccessTools.FieldRefAccess<FirstPersonInteractor, CarriedObject>("pickTarget");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, StockBoxMobility> RackBox = AccessTools.FieldRefAccess<FirstPersonInteractor, StockBoxMobility>("stockRackBox");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, ShelfView> RackHover = AccessTools.FieldRefAccess<FirstPersonInteractor, ShelfView>("stockRackHover");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, int> RackSlot = AccessTools.FieldRefAccess<FirstPersonInteractor, int>("stockRackSlot");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, ShelfUnit> ShelfPick = AccessTools.FieldRefAccess<FirstPersonInteractor, ShelfUnit>("shelfPickTarget");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, bool> ShelfPickValid = AccessTools.FieldRefAccess<FirstPersonInteractor, bool>("shelfPickValid");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, bool> Holding = AccessTools.FieldRefAccess<FirstPersonInteractor, bool>("holdingShelf");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, ShelfUnit> HeldShelf = AccessTools.FieldRefAccess<FirstPersonInteractor, ShelfUnit>("heldShelf");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, float> HoldTimer = AccessTools.FieldRefAccess<FirstPersonInteractor, float>("shelfHoldTimer");
        private static readonly AccessTools.FieldRef<FirstPersonInteractor, PlayerController> Player = AccessTools.FieldRefAccess<FirstPersonInteractor, PlayerController>("player");

        // What the game is looking at while it resolves the rack under the crosshair
        private static bool aiming;
        private static Ray aimRay;
        private static Transform aimHit;
        private static float aimDistance;
        // The carton a short press of E takes, while holding E would pack its rack
        private static StockBoxMobility tapBox;
        private static ShelfUnit tapRack;
        private static int tapFrame;
        private static string said = "";
        private static readonly RaycastHit[] hits = new RaycastHit[24];

        private void Awake()
        {
            L = Logger; I = this;
            hold = Config.Entry("Racks", "HoldToPack", true, "Volles Regal aufnehmen", "Pick up a full rack", help: "E halten nimmt das Lagerregal auf, auch wenn du auf einen Karton zielst. E kurz drücken nimmt wie gewohnt den Karton.|Holding E picks up the storage rack even while you aim at a carton. A short press of E takes the carton as usual.");
            aim = Config.Entry("Racks", "AimAtBay", true, "Fach genau treffen", "Hit the bay you aim at", help: "Zielst du auf den Boden eines Fachs, zählt dieses Fach und nicht das darunter.|When you aim at the board of a bay, that bay counts and not the one below.");
            trace = Config.Hidden("Debug", "Trace", false, "Writes to the log what the crosshair hits on a storage rack.");
            var h = new Harmony("tikiz.rackfix");
            try
            {
                h.Patch(AccessTools.Method(typeof(FirstPersonInteractor), "ResolveAimedRack"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeAimed)), finalizer: new HarmonyMethod(typeof(Plugin), nameof(AfterAimed)));
                h.Patch(AccessTools.Method(typeof(FirstPersonInteractor), "ResolveStockRackHover"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeRack)), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterRack)));
            }
            catch (Exception e) { L.LogWarning("Aiming at racks stays as in the game: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(FirstPersonInteractor), "UpdateShelfHold"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeHold)), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterHold))); }
            catch (Exception e) { L.LogWarning("Picking up full racks not possible: " + e.Message); }
            street = Config.Entry("Shop", "HideStreetInside", true, "Straßenreste im Laden ausblenden", "Hide street leftovers inside", help: "Seit dem Spiel-Update 1.4.0 bleiben beim Vergrößern des Ladens Kanaldeckel und Parkplatz-Markierungen im Laden liegen. Die werden ausgeblendet.|Since game update 1.4.0, manhole covers and parking lot markings stay inside when the shop grows. They are hidden.");
            try { h.Patch(AccessTools.Method(typeof(PcStore.Shop.PremisesExpansion), "Apply", new[] { typeof(int), typeof(int), typeof(int), typeof(int), typeof(bool) }), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterExpansion))); }
            catch (Exception e) { L.LogWarning("Street leftovers stay as in the game: " + e.Message); }
            street.SettingChanged += delegate { OnSwitch(true); };
            SettingsTab.Install(this, L);
            L.LogInfo("Tikiz Rack Fix ready");
        }

        private static bool On { get { return I != null && I.enabled; } }

        // 3. Since game 1.4.0 the shop can grow towards the street, but street props stay where they were and end up on the shop floor.
        // Only flat street props by name, and only where the game itself says "indoors", so nothing of the shop is touched.
        private static void AfterExpansion(PcStore.Shop.PremisesExpansion __instance)
        {
            try
            {
                foreach (GameObject g in hidden) if (g != null && !g.activeSelf) g.SetActive(true);
                hidden.Clear();
                if (!On || !street.Value || __instance == null) return;
                foreach (Transform t in UnityEngine.Object.FindObjectsOfType<Transform>())
                {
                    if (t == null) continue;
                    string n = t.name;
                    if (!n.StartsWith("AS_Manhole_Covers", StringComparison.Ordinal) && !n.StartsWith("AS_Line_", StringComparison.Ordinal)) continue;
                    if (!__instance.ContainsIndoor(t.position)) continue;
                    t.gameObject.SetActive(false);
                    hidden.Add(t.gameObject);
                }
                if (hidden.Count > 0) L.LogInfo("Hidden street props inside the shop: " + hidden.Count);
            }
            catch (Exception e) { L.LogWarning("Street props: " + e.Message); }
        }

        private void OnSwitch(bool on)
        {
            PcStore.Shop.PremisesExpansion p = UnityEngine.Object.FindObjectOfType<PcStore.Shop.PremisesExpansion>();
            if (p != null) AfterExpansion(p);
        }

        private static void BeforeAimed(Ray ray, Transform hit, float hitDistance)
        {
            aiming = true; aimRay = ray; aimHit = hit; aimDistance = hitDistance;
        }

        private static Exception AfterAimed(Exception __exception) { aiming = false; return __exception; }

        // The game picks the bay nearest to the point it is given. So the point is moved to the middle of the bay that is really meant.
        private static void BeforeRack(ShelfView view, CarriedObject candidate, ref Vector3 hit)
        {
            if (!On || !aim.Value || !aiming || view == null || view.Shelf == null) return;
            try
            {
                ShelfDefinition def = view.Shelf.Definition;
                if (def == null || !def.cartonStorage || def.SlotCount == 0) return;
                // The crosshair is on a carton of this rack: its bay it is, as in the game
                if (candidate is StockBoxMobility box && box.IsOnStorageRack) return;
                Transform t = view.transform;
                var local = new Ray(t.InverseTransformPoint(aimRay.origin), t.InverseTransformVector(aimRay.direction));
                if (!new Bounds(def.colliderCenter, def.colliderSize).IntersectRay(local, out float enter)) return;
                float plane = Mathf.Abs(local.direction.z) > 0.0001f ? (def.slots[0].localPosition.z - local.origin.z) / local.direction.z : enter;
                float far = Mathf.Max(enter, plane);
                // A part of the rack itself is in the way: the point on it counts, and the game must not look on past it
                bool own = aimHit != null && aimDistance < far && aimHit.GetComponentInParent<ShelfView>() == view;
                Vector3 p = local.GetPoint(own ? aimDistance : far);
                // The top of a board belongs to the bay above it, its underside to the bay below
                float give = 0f;
                if (own)
                {
                    int n = Physics.RaycastNonAlloc(aimRay, hits, aimDistance + 0.03f, -1, QueryTriggerInteraction.Collide);
                    for (int i = 0; i < n; i++)
                    {
                        if (hits[i].transform != aimHit || Mathf.Abs(hits[i].distance - aimDistance) > 0.03f) continue;
                        give = hits[i].normal.y > 0.7f ? 0.05f : hits[i].normal.y < -0.7f ? -0.05f : 0f;
                        break;
                    }
                }
                int slot = Bay(def, p, give);
                ShelfDefinition.Slot s = def.slots[slot];
                hit = t.TransformPoint(new Vector3(s.localPosition.x, s.localPosition.y + s.volumeSize.y * 0.5f, p.z));
                if (trace.Value) Say("rack " + view.Shelf.InstanceId + " bay " + slot + (give > 0f ? " board top" : give < 0f ? " board underside" : own ? " rack" : " through") + " at " + aimDistance.ToString("0.00") + " far " + far.ToString("0.00") + " local " + p.ToString("0.00"));
            }
            catch (Exception e) { if (trace.Value) Say("aim: " + e.Message); }
        }

        // The column nearest to the point, and in it the highest bay whose board lies at or below the point
        private static int Bay(ShelfDefinition def, Vector3 p, float give)
        {
            float nearest = float.MaxValue;
            for (int i = 0; i < def.SlotCount; i++) nearest = Mathf.Min(nearest, Mathf.Abs(p.x - def.slots[i].localPosition.x));
            int pick = -1, low = -1;
            for (int i = 0; i < def.SlotCount; i++)
            {
                Vector3 s = def.slots[i].localPosition;
                if (Mathf.Abs(p.x - s.x) > nearest + 0.02f) continue;
                if (low < 0 || s.y < def.slots[low].localPosition.y - 0.001f) low = i;
                if (s.y <= p.y + give && (pick < 0 || s.y > def.slots[pick].localPosition.y + 0.001f)) pick = i;
            }
            return pick >= 0 ? pick : low;
        }

        // A carton is under the crosshair and the hands are empty: besides taking it, its rack can be packed by holding E
        private static void AfterRack(FirstPersonInteractor __instance, bool __result)
        {
            if (!__result || !On || !hold.Value) return;
            try
            {
                if (Carried(__instance) != null || ShelfPick(__instance) != null) return;
                StockBoxMobility box = RackBox(__instance);
                ShelfView view = RackHover(__instance);
                if (box == null || view == null || view.Shelf == null || PickTarget(__instance) != box) return;
                ShelfSpawner spawner = SceneLookup.First<ShelfSpawner>();
                PlayerController player = Player(__instance);
                if (spawner == null || player == null || player.Runner == null) return;
                if (!spawner.ValidateRevert(view.Shelf, player.Runner.LocalPlayer, out string why)) { if (trace.Value) Say("rack " + view.Shelf.InstanceId + " cannot be packed: " + why); return; }
                ShelfPick(__instance) = view.Shelf;
                ShelfPickValid(__instance) = true;
                tapBox = box; tapRack = view.Shelf; tapFrame = Time.frameCount;
            }
            catch (Exception e) { if (trace.Value) Say("hold: " + e.Message); }
        }

        private struct Before
        {
            public bool Held;
            public ShelfUnit Rack;
            public float Timer;
        }

        private static void BeforeHold(FirstPersonInteractor __instance, out Before __state)
        {
            __state = new Before { Held = Holding(__instance), Rack = HeldShelf(__instance), Timer = HoldTimer(__instance) };
        }

        // E was let go again quickly: that was a press, and a press takes the carton
        private static void AfterHold(FirstPersonInteractor __instance, bool interactHeld, Before __state)
        {
            if (interactHeld || !__state.Held || __state.Rack == null || __state.Rack != tapRack || tapBox == null) return;
            try
            {
                StockBoxMobility box = tapBox;
                tapBox = null; tapRack = null;
                if (!On || !hold.Value || __state.Timer >= TapSeconds || Time.frameCount - tapFrame > 3 || Carried(__instance) != null) return;
                PlayerController player = Player(__instance);
                if (box == null || player == null || player.Runner == null) return;
                if (box.ValidatePickUp(player.Runner.LocalPlayer, out _)) box.RequestPickUp();
            }
            catch (Exception e) { if (trace.Value) Say("press: " + e.Message); }
        }

        private static void Say(string t)
        {
            if (t == said) return;
            said = t;
            L.LogInfo(t);
        }

        // For finding out how a rack is built: only with Trace on
        private float dumpNext;
        private readonly HashSet<int> dumped = new HashSet<int>();

        private void Update()
        {
            if (!trace.Value || Time.unscaledTime < dumpNext) return;
            dumpNext = Time.unscaledTime + 5f;
            try
            {
                foreach (ShelfUnit u in ShelfUnit.All())
                {
                    if (u == null || !u.IsDocumentReady || u.Definition == null || !u.Definition.cartonStorage || !dumped.Add(u.InstanceId)) continue;
                    int boxes = 0;
                    for (int i = 0; i < u.Definition.SlotCount; i++) if (StockBoxMobility.OnStorageRack(u.InstanceId, i) != null) boxes++;
                    L.LogInfo("Rack " + u.InstanceId + " at " + u.transform.position.ToString("0.00") + " yaw " + u.transform.eulerAngles.y.ToString("0") + " cartons " + boxes + " of " + u.Definition.SlotCount);
                    if (dumped.Count > 1) continue;
                    ShelfDefinition d = u.Definition;
                    L.LogInfo("Rack kind " + d.shelfId + " collider " + d.colliderCenter.ToString("0.00") + " " + d.colliderSize.ToString("0.00") + " boards " + d.boardCount + " per board " + d.slotsPerBoard + " deep " + d.rowsDeep);
                    for (int i = 0; i < d.SlotCount; i++) L.LogInfo("  bay " + i + " at " + d.slots[i].localPosition.ToString("0.00") + " size " + d.slots[i].volumeSize.ToString("0.00"));
                    foreach (Collider c in u.GetComponentsInChildren<Collider>()) L.LogInfo("  collider " + c.name + " " + c.GetType().Name + " " + c.bounds.center.ToString("0.00") + " " + c.bounds.size.ToString("0.00") + (c.isTrigger ? " trigger" : ""));
                }
            }
            catch (Exception e) { dumpNext = Time.unscaledTime + 60f; L.LogWarning("Trace: " + e.Message); }
        }
    }
}
