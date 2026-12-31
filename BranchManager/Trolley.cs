using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore;
using PcStore.Bench;
using PcStore.Parts;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.AI;
using Tikiz.Common;
using static Tikiz.Common.Lang;
using static Tikiz.Common.Game;

namespace Tikiz.BranchManager
{
    // The box trolley of the game: up to five cartons in one go. It is moved with the game's own calls, so where it stands and what rides on it is valid in every save.
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> useTrolley;
        private static readonly FieldInfo Carve = AccessTools.Field(typeof(BoxTrolley), "navigation");
        private BoxTrolley pushing;
        // Where a trolley stood before she took it, until she has brought it back
        private readonly Dictionary<int, KeyValuePair<Vector3, float>> homes = new Dictionary<int, KeyValuePair<Vector3, float>>();
        private readonly List<StockBoxMobility> riders = new List<StockBoxMobility>();

        private void InitTrolley(Harmony h)
        {
            useTrolley = Config.Entry("Workshop", "Trolley", true, "Wagen benutzen", "Use the box trolley", group: "6|Werkstatt|Workshop", help: "Holt ab zwei Kartons mit dem Wagen, je nach Fähigkeit bis zu fünf auf einmal.|Fetches two or more cartons with the trolley, up to five at once depending on her skill.", needs: "Parcels");
            try { TrolleyClaim.GuardFromStaff(h); }
            catch (Exception e) { L.LogWarning("Trolley of the stock assistants: " + e.Message); }
            try { h.Patch(AccessTools.Method(typeof(BoxTrolley), "MasterSanity"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeSanity))); }
            catch (Exception e) { L.LogWarning("Trolley: " + e.Message); }
            Application.onBeforeRender += Grip;
        }

        // ---------------------------------------------------------------- Hands on the handle
        // The same as the stock helpers of Tikiz Smart Helpers: the trolley's push pose for the arms, then the game's own grip IK
        // puts both hands onto the grips. The IK component stays switched off and is solved here, right before the frame is drawn
        // (after the animation and every LateUpdate), so no other mod that patches the grip IK gets in the way.
        private static readonly MethodInfo GripBones = AccessTools.Method(typeof(PcStore.Player.PushGripIk), "Bones");
        private static readonly MethodInfo GripSkinning = AccessTools.Method(typeof(PcStore.Player.PushGripIk), "ConfigureSkinning");
        private static readonly MethodInfo GripSolve = AccessTools.Method(typeof(PcStore.Player.PushGripIk), "Solve");
        private static readonly FieldInfo GripSkinned = AccessTools.Field(typeof(PcStore.Player.PushGripIk), "skinningConfigured");
        private static readonly FieldInfo GripLeft = AccessTools.Field(typeof(PcStore.Player.PushGripIk), "left");
        private static readonly FieldInfo GripRight = AccessTools.Field(typeof(PcStore.Player.PushGripIk), "right");
        // Solve reads the finger angle from the trolley it holds, so the IK has to know which one
        private static readonly FieldInfo GripActive = AccessTools.Field(typeof(PcStore.Player.PushGripIk), "active");
        private PcStore.Player.PushGripIk grip;
        private BoxTrolley gripOn;
        private float gripWeight;
        private bool gripTold;

        private void Grip()
        {
            try
            {
                if (body == null || anim == null || !body.activeSelf) { gripWeight = 0f; gripOn = null; return; }
                bool want = pushing != null && pushing.Ready && load == null;
                gripWeight = Mathf.MoveTowards(gripWeight, want ? 1f : 0f, Time.deltaTime / 0.15f);
                if (want) gripOn = pushing;
                if (gripWeight <= 0f || gripOn == null || !gripOn.Ready) { gripOn = null; return; }
                if (grip == null || grip.gameObject != body)
                {
                    grip = body.GetComponent<PcStore.Player.PushGripIk>() ?? body.AddComponent<PcStore.Player.PushGripIk>();
                    grip.BindAvatar(anim);
                    grip.enabled = false;
                }
                if (!(bool)GripBones.Invoke(grip, null) || !gripOn.TryGetGrips(out Vector3 l, out Vector3 r, out Quaternion frame)) return;
                if (!(bool)GripSkinned.GetValue(grip)) GripSkinning.Invoke(grip, null);
                GripActive.SetValue(grip, gripOn);
                float b = gripWeight * gripWeight * (3f - 2f * gripWeight);
                GripSolve.Invoke(grip, new object[] { GripLeft.GetValue(grip), -1f, l, frame, b });
                GripSolve.Invoke(grip, new object[] { GripRight.GetValue(grip), 1f, r, frame, b });
            }
            catch (Exception e) { if (!gripTold) { gripTold = true; L.LogWarning("Hands on the trolley: " + (e.InnerException ?? e)); } }
        }

        // The trolley's own push pose if it has arm bones in it, otherwise the pose of carrying a carton in front (arms forward)
        private static PcStore.Player.CarryPose cartonPose;

        private static PcStore.Player.CarryPose PushPose(BoxTrolley t)
        {
            var own = t.Pose;
            if (own != null && own.boneRotations != null && own.boneRotations.Length > 0) return own;
            if (cartonPose == null)
                foreach (CarriedObject o in CarriedObject.All())
                {
                    if (!(o is StockBoxMobility m) || m.Box == null || m.Box.IsPackage) continue;
                    var p = m.Pose;
                    if (p != null && p.boneRotations != null && p.boneRotations.Length > 0) { cartonPose = p; break; }
                }
            return cartonPose;
        }

        // In a narrow aisle the game would take it for lost and put it outside
        private static bool BeforeSanity(BoxTrolley __instance) { return I == null || I.pushing != __instance; }

        private static bool Usable(BoxTrolley t) { return t != null && t.Ready && t.Object != null && t.Object.IsValid && t.HasStateAuthority && !t.IsCarried && !t.IsFalling && !TrolleyClaim.Busy(t, "manager") && !TrolleyClaim.GameStaff(t); }

        // Called every frame after the figure has moved
        private void Push()
        {
            if (pushing == null) return;
            if (!Usable(pushing) || body == null) { LetGo(); return; }
            var nav = Carve.GetValue(pushing) as NavMeshObstacle;
            if (nav != null && nav.enabled) nav.enabled = false;
            pushing.PoseForRoot(body.transform.position, body.transform.eulerAngles.y, out Vector3 p, out Quaternion r);
            pushing.MasterMoveTo(p, r.eulerAngles.y);
        }

        private void LetGo()
        {
            BoxTrolley t = pushing;
            pushing = null;
            if (t == null) return;
            TrolleyClaim.Release(t, "manager");
            if (agent != null) agent.speed = WalkSpeed;
            // Only back at its place it blocks the way again like any trolley. Anywhere else nobody gets stuck behind it.
            bool home = !homes.TryGetValue(t.TrolleyIndex, out KeyValuePair<Vector3, float> h) || (t.UncarriedPosition - h.Key).sqrMagnitude < 0.25f;
            try { var nav = Carve.GetValue(t) as NavMeshObstacle; if (nav != null && Usable(t)) nav.enabled = home; } catch (Exception) { }
            if (!home) L.LogInfo("Trolley left on the way, it does not block anybody and goes back next");
        }

        private readonly Dictionary<int, int> backTries = new Dictionary<int, int>();

        // A trolley she has taken and not brought back yet
        private bool TrolleyAway(out BoxTrolley trolley, out WorkshopRack rack)
        {
            trolley = null; rack = null;
            if (homes.Count == 0 || pushing != null || !figureReady) return false;
            foreach (BoxTrolley t in SceneSet<BoxTrolley>.Active)
            {
                if (!Usable(t) || !homes.ContainsKey(t.TrolleyIndex) || Later(Key(t))) continue;
                rack = Rack();
                if (rack == null) return false;
                trolley = t;
                return true;
            }
            return false;
        }

        // Cartons and cases, not the single small parts
        private bool Bulky(StockBoxMobility m, ShopProgress s)
        {
            StockBox box = m != null ? m.GetComponent<StockBox>() : null;
            return box != null && !Small(box) && !m.IsCarried && !m.IsFalling && !m.IsRiding && !m.IsOnStorageRack && !m.IsPackedInRack && !m.IsStaffCarried && !Later(Key(m)) && ForWorkshop(box, s) && !Helped(m, box);
        }

        private static bool Emptied(StockBoxMobility m)
        {
            StockBox box = m != null ? m.GetComponent<StockBox>() : null;
            // (18.12.2026, bug report by Hallonune: decoration and furniture come as flat-pack kits, StockBox.ShelfKitId or
            // CheckoutKitId, with Count 0. They counted as empty cartons and went from the trolley to the bin.)
            return box != null && box.IsDocumentReady && !box.IsPackage && !box.IsComponentParcel && !box.IsFlatPack && box.Count <= 0;
        }

        // A tour that was broken off, or a new one if it is worth it
        private bool Tour(ShopProgress s, out BoxTrolley trolley)
        {
            trolley = null;
            if (!useTrolley.Value || !figureReady) return false;
            if (TrolleyMost < 2 && homes.Count == 0) return false;   // has not learned it yet
            foreach (int gone in new List<int>(homes.Keys)) { BoxTrolley t = BoxTrolley.Find(gone); if (t == null || t.IsCarried) homes.Remove(gone); }
            foreach (BoxTrolley t in SceneSet<BoxTrolley>.Active)
                if (Usable(t) && homes.ContainsKey(t.TrolleyIndex) && !Later(Key(t))) { trolley = t; return true; }
            foreach (BoxTrolley t in SceneSet<BoxTrolley>.Active)
                if (Usable(t) && !Later(Key(t)) && t.RiderCount > 0 && Loaded(t, s)) { trolley = t; return true; }
            int bulky = 0;
            foreach (StockBoxMobility m in SceneBoxes()) if (Bulky(m, s)) bulky++;
            if (bulky < 2) return false;
            float best = float.MaxValue;
            foreach (BoxTrolley t in SceneSet<BoxTrolley>.Active)
            {
                if (!Usable(t) || Later(Key(t)) || t.RiderCount > 0) continue;
                t.StandSpot(out Vector3 feet, out _);
                if (!NavMesh.SamplePosition(feet, out NavMeshHit hit, 0.6f, -1) || !Route(hit.position, out float way) || way >= best) continue;
                best = way; trolley = t;
            }
            return trolley != null;
        }

        // Only workshop cartons and empty ones ride on it, nothing of the player's
        private bool Loaded(BoxTrolley t, ShopProgress s)
        {
            t.Riders(riders);
            if (riders.Count == 0) return false;
            foreach (StockBoxMobility m in riders)
            {
                StockBox box = m != null ? m.GetComponent<StockBox>() : null;
                if (box == null || !(Emptied(m) || ForWorkshop(box, s))) return false;
            }
            return true;
        }

        // With a trolley in front she stops further away
        private IEnumerator PushTo(Vector3 target, Transform own)
        {
            arrived = false;
            if (!Figure()) yield break;
            float floor = body.transform.position.y, best = float.MaxValue;
            Vector3 spot = Vector3.zero;
            foreach (float r in new[] { 1.5f, 1.8f, 2.2f, 2.7f })
            {
                for (int i = 0; i < 16; i++)
                {
                    float w = i * Mathf.PI / 8f;
                    var p = new Vector3(target.x + Mathf.Sin(w) * r, floor, target.z + Mathf.Cos(w) * r);
                    if (!NavMesh.SamplePosition(p, out NavMeshHit hit, 0.35f, -1) || !WorkerReach.Clear(hit.position, target, own) || !Route(hit.position, out float n) || n >= best) continue;
                    best = n; spot = hit.position;
                }
                if (best < float.MaxValue) break;
            }
            if (best == float.MaxValue) { L.LogInfo("No way with the trolley to " + target); yield break; }
            yield return Walk(spot, target);
        }

        private IEnumerator Haul(BoxTrolley t, WorkshopRack rack)
        {
            int id = t.TrolleyIndex;
            NotNow(Key(t), 25f);
            Steps(T("holt den Wagen", "gets the trolley"), T("schiebt ihn zu den Kartons", "pushes it to the cartons"), T("lädt auf", "loads it"), T("schiebt ihn ins Werkstattlager", "pushes it to the workshop storage"), T("räumt ein", "stores the parts"), T("bringt die Kartons zum Müll", "takes the cartons to the bin"), T("stellt den Wagen zurück", "puts the trolley back"));
            t.StandSpot(out Vector3 feet, out float yaw);
            yield return Walk(feet, t.UncarriedPosition);
            if (!arrived || !Usable(t)) { L.LogInfo("Trolley not reached"); if (homes.Remove(id)) NotNow(Key(t), 120f); else NotNow(Key(t), 60f); yield break; }
            if (!homes.ContainsKey(id)) homes[id] = new KeyValuePair<Vector3, float>(t.UncarriedPosition, t.UncarriedRotation.eulerAngles.y);
            pushing = t;
            TrolleyClaim.Claim(t, "manager");
            t.Riders(riders);
            bool more = false;
            foreach (StockBoxMobility m in SceneBoxes()) if (Bulky(m, Shop)) { more = true; break; }
            if (t.RiderCount < TrolleyMost && more)
            {
                // Load: the nearest first, then everything around it, also onto what is already on it
                stepAt = 1;
                taskEnd = Time.time + 180f;
                StockBoxMobility first = null;
                foreach (StockBoxMobility m in SceneBoxes())
                    if (Bulky(m, Shop) && (first == null || (m.transform.position - body.transform.position).sqrMagnitude < (first.transform.position - body.transform.position).sqrMagnitude)) first = m;
                if (first != null)
                {
                    yield return PushTo(first.transform.position, first.transform);
                    if (pushing != t) yield break;
                    stepAt = 2;
                    if (arrived)
                    {
                        var near = new List<StockBoxMobility>();
                        foreach (StockBoxMobility m in SceneBoxes()) if (Bulky(m, Shop) && (m.transform.position - body.transform.position).sqrMagnitude < 30f) near.Add(m);
                        // The big ones at the bottom
                        near.Sort((a, b) => Volume(b).CompareTo(Volume(a)));
                        foreach (StockBoxMobility m in near)
                        {
                            if (pushing != t || t.RiderCount >= TrolleyMost) break;
                            if (!Bulky(m, Shop) || !t.MasterSeatRestoredRider(m)) continue;
                            yield return 0.9f;
                        }
                    }
                    t.Riders(riders);
                    L.LogInfo("Trolley loaded with " + riders.Count);
                }
            }
            if (pushing != t) yield break;
            t.Riders(riders);
            bool full = false;
            foreach (StockBoxMobility m in riders) if (!Emptied(m)) full = true;
            if (full)
            {
                stepAt = 3;
                taskEnd = Time.time + 180f;
                yield return PushTo(rack.transform.position, rack.transform);
                if (pushing != t) yield break;
                if (!arrived) L.LogInfo("Workshop storage not reached with the trolley, it goes back with the cartons");
                stepAt = 4;
                int units = 0, cartons = 0;
                for (int i = arrived ? riders.Count - 1 : -1; i >= 0; i--)
                {
                    StockBoxMobility m = riders[i];
                    StockBox box = m != null ? m.GetComponent<StockBox>() : null;
                    if (box == null || !m.IsRiding || !box.IsDocumentReady || Emptied(m)) continue;
                    yield return 0.6f;
                    if (pushing != t) yield break;
                    if (box.IsPackage) { int n = box.Count; if (ForWorkshopNow(box)) { units += n; cartons++; } }
                    else if (box.MasterDepositParcel(Shop, out int n, out string why)) { units += n; cartons++; if (trash.Value) box.MasterKeepAsCarton(); }
                    else L.LogInfo("Parcel refused: " + why);
                }
                if (units > 0) Did(T("Mit dem Wagen eingelagert: ", "Stored with the trolley: ") + cartons + (cartons == 1 ? T(" Karton, ", " carton, ") : T(" Kartons, ", " cartons, ")) + units + (units == 1 ? T(" Teil", " part") : T(" Teile", " parts")), 2 * cartons);
            }
            // All empty cartons at once
            t.Riders(riders);
            riders.RemoveAll(m => !Emptied(m));
            if (riders.Count > 0)
            {
                stepAt = 5;
                taskEnd = Time.time + 180f;
                Bin bin = null;
                foreach (Bin b in SceneSet<Bin>.Active)
                    if (b != null && (bin == null || (b.transform.position - body.transform.position).sqrMagnitude < (bin.transform.position - body.transform.position).sqrMagnitude)) bin = b;
                if (bin != null) { yield return PushTo(bin.transform.position, bin.transform); if (pushing != t) yield break; }
                int gone = 0;
                foreach (StockBoxMobility m in riders.ToArray())
                {
                    if (m == null || !m.IsRiding || !Emptied(m)) continue;
                    yield return 0.3f;
                    if (pushing != t) yield break;
                    if (bin != null && arrived) bin.PlayConsumed();
                    Shop.Runner.Despawn(m.Object);
                    gone++;
                }
                L.LogInfo("Empty cartons from the trolley: " + gone + (bin != null && arrived ? "" : ", bin not reached"));
            }
            // Back to its place
            stepAt = 6;
            taskEnd = Time.time + 180f;
            if (homes.TryGetValue(id, out KeyValuePair<Vector3, float> home))
            {
                t.StandSpotFor(home.Key, home.Value, out Vector3 stand);
                arrived = false;
                if (NavMesh.SamplePosition(stand, out NavMeshHit hit, 0.8f, -1)) yield return Walk(hit.position, home.Key);
                if (pushing != t) yield break;
                if (arrived && Usable(t))
                {
                    t.MasterMoveTo(home.Key, home.Value);
                    LetGo();
                    homes.Remove(id); backTries.Remove(id);
                }
                else
                {
                    backTries.TryGetValue(id, out int n);
                    backTries[id] = ++n;
                    if (n >= 3) { L.LogInfo("Trolley stays where it is, its place cannot be reached"); LetGo(); homes.Remove(id); backTries.Remove(id); }
                    else { L.LogInfo("Trolley place not reached, again in a moment"); LetGo(); NotNow(Key(t), 20f); yield break; }
                }
            }
            LetGo();
            NotNow(Key(t), 5f);
        }

        private static float Volume(StockBoxMobility m) { return BoxTrolley.RiderBounds(m, out Bounds b) ? b.size.x * b.size.y * b.size.z : 0f; }
    }
}