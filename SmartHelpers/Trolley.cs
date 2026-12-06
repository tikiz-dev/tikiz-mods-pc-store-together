using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.AI;
using Tikiz.Common;

namespace Tikiz.SmartHelpers
{
    // The stock helper takes the box trolley for a delivery of several cartons: he fetches a free trolley, loads up to five closed cartons,
    // pushes it to the storage racks, lets go of it there and carries the cartons one by one into their bays, then pushes the trolley back
    // to where it stood. While he is on such a tour the game's own helper logic rests. All moves go through the game's own calls.
    public sealed partial class Plugin
    {
        private static ConfigEntry<bool> useTrolley;
        private const string Me = "helpers";

        private static readonly AccessTools.FieldRef<StoreCashier, GameObject> Body = AccessTools.FieldRefAccess<StoreCashier, GameObject>("assistantBody");
        private static readonly AccessTools.FieldRef<StoreCashier, NavMeshAgent> Agent = AccessTools.FieldRefAccess<StoreCashier, NavMeshAgent>("assistantAgent");
        private static readonly AccessTools.FieldRef<StoreCashier, StockBoxMobility> Carton = AccessTools.FieldRefAccess<StoreCashier, StockBoxMobility>("assistantCarton");
        private static readonly PropertyInfo Stage = AccessTools.Property(typeof(StoreCashier), "AssistantStage");
        private static readonly PropertyInfo Working = AccessTools.Property(typeof(StoreCashier), "AssistantWorking");
        private static readonly PropertyInfo StaffSetOf = AccessTools.Property(typeof(StoreCashier), "StaffSet");
        private static readonly MethodInfo SetPos = AccessTools.PropertySetter(typeof(StoreCashier), "AssistantPosition");
        private static readonly MethodInfo SetRot = AccessTools.PropertySetter(typeof(StoreCashier), "AssistantRotation");
        private static readonly MethodInfo ChooseBay = AccessTools.Method(typeof(StoreCashier), "AssistantChooseBay");
        private static readonly MethodInfo Scan = AccessTools.Method(typeof(StoreCashier), "AssistantScanCartons");
        private static readonly MethodInfo ShopStock = AccessTools.Method(typeof(StoreCashier), "IsShopStock");
        private static readonly MethodInfo Idle = AccessTools.Method(typeof(StoreCashier), "AssistantIdle");
        private static readonly FieldInfo TrolleyNav = AccessTools.Field(typeof(BoxTrolley), "navigation");
        private static readonly PropertyInfo RidingTrolley = AccessTools.Property(typeof(StockBoxMobility), "RidingTrolley");
        private static readonly PropertyInfo RidingSlot = AccessTools.Property(typeof(StockBoxMobility), "RidingSlot");
        private static readonly MethodInfo NoteRiding = AccessTools.Method(typeof(StockBoxMobility), "NoteRiding");

        private enum Step { ToTrolley, ToCartons, Loading, ToRacks, ToRider, ToBay, BackToTrolley, Home }

        private sealed class Tour
        {
            public StoreCashier who; public BoxTrolley t; public Step step;
            public Vector3 home; public float homeYaw, speed;
            public float legEnd, actAt, tourEnd;
            public bool pushing, walking;
            public StockBoxMobility held; public ShelfUnit rack; public int bay = -1;
            public PcStore.Player.PushGripIk ik;
            public int loaded, stored;
            public readonly HashSet<int> refused = new HashSet<int>();
        }

        private static readonly Dictionary<StoreCashier, Tour> tours = new Dictionary<StoreCashier, Tour>();
        private static readonly Dictionary<StoreCashier, float> nextLook = new Dictionary<StoreCashier, float>();
        private static readonly HashSet<StoreCashier> freeBefore = new HashSet<StoreCashier>();
        private static readonly List<StockBoxMobility> riders = new List<StockBoxMobility>();

        private void InitTrolley(Harmony h)
        {
            useTrolley = Config.Entry("Helpers", "UseTrolley", true, "Wagen benutzen", "Use the box trolley", help: "Liegen mindestens zwei Lieferkartons zum Einlagern da, holt ein Helfer einen freien Wagen und lädt bis zu fünf Kartons auf. Am Lagerregal lässt er den Wagen stehen und trägt die Kartons einzeln in ihre Fächer. Danach schiebt er den Wagen zurück, wo er stand. Ist kein Wagen frei, trägt er wie im Spiel einzeln.|If at least two delivered cartons wait to be stored, a helper fetches a free trolley and loads up to five cartons. At the storage racks he leaves the trolley standing and carries the cartons into their bays one by one. Then he pushes the trolley back to where it stood. If no trolley is free he carries one at a time, as in the game.");
            try
            {
                h.Patch(AccessTools.Method(typeof(StoreCashier), "MasterTickAssistant"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeTickAssistant)));
                h.Patch(AccessTools.Method(typeof(BoxTrolley), "MasterSanity"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeTrolleySanity)));
                h.Patch(AccessTools.Method(typeof(StoreCashier), "RenderAssistantCarton"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterRenderCarton)));
                h.Patch(AccessTools.Method(typeof(PcStore.Player.CarryPoseApplier), "LateUpdate"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforePose)));
                h.Patch(AccessTools.Method(typeof(PcStore.Player.PushGripIk), "LateUpdate"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeGrip)));
            }
            catch (Exception e) { L.LogWarning("Trolley for the helpers not possible: " + e.Message); }
        }

        // Hands on the handle: the same push pose the game gives you at the trolley
        private static readonly AccessTools.FieldRef<StoreCashier, PcStore.Player.CarryPoseApplier> Poser = AccessTools.FieldRefAccess<StoreCashier, PcStore.Player.CarryPoseApplier>("assistantPoser");

        private static void AfterRenderCarton(StoreCashier __instance)
        {
            try
            {
                if (!tours.TryGetValue(__instance, out Tour x) || !x.pushing || x.t == null) return;
                var p = Poser(__instance);
                if (p != null && x.t.Pose != null) p.StaffPose = x.t.Pose;
            }
            catch (Exception) { }
        }

        // The trolley's own push pose if it has arm bones in it, otherwise the pose of carrying a carton in front (arms forward)
        private static PcStore.Player.CarryPose cartonPose; private static bool poseLogged;
        private static PcStore.Player.CarryPose PushPose(BoxTrolley t)
        {
            var own = t.Pose;
            // the trolley's own pose leaves the arms almost hanging (for players the hands are pulled onto the grips separately);
            // carrying a carton holds the hands 0.95 m high and 0.42 m in front, where the trolley handle is (0.95 m, 0.44 m)
            bool usable = own != null && own.boneRotations != null && own.boneRotations.Length > 0;   // with the grip IK below, exactly as for players
            if (!poseLogged) { poseLogged = true; L.LogInfo("Trolley push pose: " + (own == null ? "none" : (own.boneRotations == null ? 0 : own.boneRotations.Length) + " arm bones, hands " + own.hands)); }
            if (usable) return own;
            if (cartonPose == null)
                foreach (CarriedObject o in CarriedObject.All())
                {
                    if (!(o is StockBoxMobility m) || m.Box == null || m.Box.IsPackage) continue;
                    var p = m.Pose;
                    if (p != null && p.boneRotations != null && p.boneRotations.Length > 0) { cartonPose = p; L.LogInfo("Pushing with the carton pose (" + p.boneRotations.Length + " arm bones)"); break; }
                }
            return cartonPose;
        }

        // The grip IK only works for players (it asks which trolley the player holds). For a helper's body the same steps:
        // which trolley he pushes, blend in, then the game's own two-bone solve onto both grips.
        private static readonly FieldInfo GikNet = AccessTools.Field(typeof(PcStore.Player.PushGripIk), "networkObject");
        private static readonly FieldInfo GikWeight = AccessTools.Field(typeof(PcStore.Player.PushGripIk), "weight");
        private static readonly FieldInfo GikActive = AccessTools.Field(typeof(PcStore.Player.PushGripIk), "active");
        private static readonly FieldInfo GikLeft = AccessTools.Field(typeof(PcStore.Player.PushGripIk), "left");
        private static readonly FieldInfo GikRight = AccessTools.Field(typeof(PcStore.Player.PushGripIk), "right");
        private static readonly FieldInfo GikSkin = AccessTools.Field(typeof(PcStore.Player.PushGripIk), "skinningConfigured");
        private static readonly MethodInfo GikBones = AccessTools.Method(typeof(PcStore.Player.PushGripIk), "Bones");
        private static readonly MethodInfo GikSkinning = AccessTools.Method(typeof(PcStore.Player.PushGripIk), "ConfigureSkinning");
        private static readonly MethodInfo GikSolve = AccessTools.Method(typeof(PcStore.Player.PushGripIk), "Solve");

        private static bool BeforeGrip(PcStore.Player.PushGripIk __instance)
        {
            try
            {
                if (GikNet.GetValue(__instance) as Component != null) return true;   // a player: the game does it
                BoxTrolley held = null;
                foreach (Tour x in tours.Values) if (x.ik == __instance && x.pushing && x.t != null && x.t.Ready) held = x.t;
                float w = (float)GikWeight.GetValue(__instance);
                if (held == null && w <= 0f) return false;
                w = Mathf.MoveTowards(w, held != null ? 1f : 0f, Time.deltaTime / 0.15f);
                GikWeight.SetValue(__instance, w);
                if (held != null) GikActive.SetValue(__instance, held);
                var act = GikActive.GetValue(__instance) as BoxTrolley;
                if (w <= 0f || act == null || !act.Ready) { GikActive.SetValue(__instance, null); return false; }
                if ((bool)GikBones.Invoke(__instance, null) && act.TryGetGrips(out Vector3 l, out Vector3 r, out Quaternion frame))
                {
                    if (!(bool)GikSkin.GetValue(__instance)) GikSkinning.Invoke(__instance, null);
                    float b = w * w * (3f - 2f * w);
                    GikSolve.Invoke(__instance, new object[] { GikLeft.GetValue(__instance), -1f, l, frame, b });
                    GikSolve.Invoke(__instance, new object[] { GikRight.GetValue(__instance), 1f, r, frame, b });
                }
            }
            catch (Exception e) { L.LogInfo("Grip IK: " + e.Message); }
            return false;
        }

        // Right where the arms are posed each frame: a pushing helper gets the trolley's push pose (as other players do)
        private static void BeforePose(PcStore.Player.CarryPoseApplier __instance)
        {
            if (tours.Count == 0) return;
            try
            {
                foreach (Tour x in tours.Values)
                    if (x.pushing && x.t != null && Poser(x.who) == __instance)
                    {
                        var pose = PushPose(x.t); if (pose != null) __instance.StaffPose = pose;
                        return;
                    }
            }
            catch (Exception) { }
        }

        // While a helper pushes it through a narrow aisle the game would take it for lost and put it outside
        private static bool BeforeTrolleySanity(BoxTrolley __instance)
        {
            foreach (Tour x in tours.Values) if (x.t == __instance) return false;
            return true;
        }

        private static bool BeforeTickAssistant(StoreCashier __instance)
        {
            Tour tour = null;
            try
            {
                if (tours.TryGetValue(__instance, out tour)) { Run(tour); return false; }
                if (On && useTrolley.Value && TryStart(__instance)) return false;
            }
            catch (Exception e)
            {
                L.LogWarning("Trolley tour: " + e);
                if (tour != null || tours.TryGetValue(__instance, out tour)) End(tour, "error");
            }
            return true;
        }

        private static bool Free(BoxTrolley t)
        {
            return t != null && t.Ready && t.Object != null && t.Object.IsValid && t.HasStateAuthority && !t.IsCarried && !t.IsFalling && !TrolleyClaim.Busy(t, Me);
        }

        // Closed delivered cartons on the floor that the helpers would put away and that fit on a trolley
        private static List<StockBoxMobility> Waiting()
        {
            var list = new List<StockBoxMobility>();
            int a = 0, f = 0, cl = 0, del = 0, shop = 0;
            foreach (CarriedObject o in CarriedObject.All())
            {
                if (!(o is StockBoxMobility m) || m.Object == null || !m.Object.IsValid || !m.HasStateAuthority) continue;
                a++;
                if (m.IsCarried || m.IsFalling || m.IsRiding || m.IsOnStorageRack || m.IsPackedInRack || m.IsStaffCarried) continue;
                f++;
                StockBox b = m.Box;
                if (b == null || !b.IsDocumentReady || b.Open || b.IsEmpty || b.IsPackage || b.IsComponentParcel || b.IsFlatPack || b.ContentsPartId == 0) continue;
                cl++;
                if (!(m.IsAsDelivered || moved.Value)) continue;
                del++;
                if (!(bool)ShopStock.Invoke(null, new object[] { b })) continue;
                shop++;
                if (!BoxTrolley.RiderBounds(m, out _)) continue;
                list.Add(m);
            }
            return list;
        }

        private static bool HasBay(StoreCashier c, StockBox box, out ShelfUnit rack, out int bay)
        {
            object[] a = { box, box.ContentsPartId, null, -1 };
            bool ok = (bool)ChooseBay.Invoke(c, a);
            rack = a[2] as ShelfUnit; bay = (int)a[3];
            return ok && rack != null && bay >= 0;
        }

        // Only cartons a long way from their bay ride on the trolley (a delivery outside); one already in the storage room is simply carried
        private const float FarFromBay = 7f;
        private static bool Worth(StoreCashier c, StockBoxMobility m, out float distance)
        {
            distance = 0f;
            if (!HasBay(c, m.Box, out ShelfUnit rack, out int bay)) return false;
            distance = Flat(m.transform.position, rack.transform.TransformPoint(rack.Definition.slots[bay].localPosition));
            return distance > FarFromBay;
        }

        private static void Refresh(StoreCashier c) { Scan.Invoke(c, new object[] { Time.timeAsDouble, false }); }

        // Why no tour starts, written once each time the reason changes
        private static string lastWhy = "";
        private static bool No(string why)
        {
            if (why != lastWhy) { lastWhy = why; if (why.Length > 0) L.LogInfo("No trolley tour: " + why); }
            return false;
        }

        private static bool TryStart(StoreCashier c)
        {
            if (!c.HasStateAuthority) return false;
            float now = Time.time;
            // A helper who has just finished a job looks for the next one on the very next tick (the game's "a quarter second later"
            // only counts from its last look, which is long past by then). So decide in the moment he becomes free, otherwise he is
            // already carrying the next carton by hand. While he stays idle a look five times a second is enough.
            int stage = (int)Stage.GetValue(c, null);
            bool free = (stage == 0 || stage == 4) && Carton(c) == null;
            bool wasFree = freeBefore.Contains(c);
            if (free) freeBefore.Add(c); else freeBefore.Remove(c);
            if (!free) return false;
            if (wasFree && nextLook.TryGetValue(c, out float n) && now < n) return false;
            nextLook[c] = now + 0.2f;
            if (!(bool)Working.GetValue(c, null)) return No("helper not working");
            GameObject body = Body(c); NavMeshAgent ag = Agent(c);
            if (body == null || ag == null || !body.activeInHierarchy || !ag.isOnNavMesh) return No("helper has no body or floor");
            foreach (Tour x in tours.Values) if (x.who == c) return false;
            List<StockBoxMobility> waiting = Waiting();
            if (waiting.Count < 2) return No(waiting.Count == 0 ? "" : "only one carton waits");
            // another helper is already on his way to load: only go too if there is enough left for a second load
            int fetching = 0; foreach (Tour x in tours.Values) if (x.step <= Step.Loading) fetching++;
            if (fetching > 0 && waiting.Count - BoxTrolleyRules.MaxBoxes * fetching < 2) return No("another helper is already fetching these cartons");
            Refresh(c);
            int withBay = 0; float trip = 0f; Vector3 heap = Vector3.zero;
            foreach (StockBoxMobility m in waiting)
            {
                if (!Worth(c, m, out float d)) continue;
                withBay++; trip += d; heap += m.transform.position;
            }
            if (withBay < 2) return No(waiting.Count + " cartons wait, but fewer than two are far from a free bay");
            trip /= withBay; heap /= withBay;
            BoxTrolley pick = null; float best = float.MaxValue; string trolleyWhy = "no trolley found";
            foreach (BoxTrolley t in PcStore.SceneSet<BoxTrolley>.Active)
            {
                bool taken = false; foreach (Tour x in tours.Values) if (x.t == t) taken = true;
                if (taken || !Free(t)) { trolleyWhy = "trolley " + t.TrolleyIndex + " is in use"; continue; }
                if (t.RiderCount > 0) { trolleyWhy = "trolley " + t.TrolleyIndex + " has cartons on it"; continue; }
                t.StandSpot(out Vector3 feet, out _);
                if (!NavMesh.SamplePosition(feet, out NavMeshHit hit, 1.2f, -1)) { trolleyWhy = "trolley " + t.TrolleyIndex + " stands where helpers cannot walk"; continue; }
                // a trolley further from the cartons than the cartons are from their bays is not worth the walk
                if (Flat(hit.position, heap) > trip) { trolleyWhy = "trolley " + t.TrolleyIndex + " is further away than the racks"; continue; }
                float d = (hit.position - body.transform.position).sqrMagnitude;
                if (d < best) { best = d; pick = t; }
            }
            if (pick == null) return No(trolleyWhy);
            No("");
            var tour = new Tour { who = c, t = pick, home = pick.UncarriedPosition, homeYaw = pick.UncarriedRotation.eulerAngles.y, speed = ag.speed, tourEnd = now + 300f };
            Idle.Invoke(c, new object[] { Time.timeAsDouble });
            TrolleyClaim.Claim(pick, Me);
            tours[c] = tour;
            pick.StandSpot(out Vector3 stand, out _);
            if (!Go(tour, stand)) { End(tour, "trolley not reachable"); return false; }
            L.LogInfo("Helper takes trolley " + pick.TrolleyIndex + " for " + waiting.Count + " cartons" + (wasFree ? "" : ", straight after a job"));
            return true;
        }

        // ---------------------------------------------------------------- Walking
        private static bool Go(Tour tour, Vector3 point)
        {
            NavMeshAgent ag = Agent(tour.who);
            if (ag == null || !ag.isOnNavMesh || !NavMesh.SamplePosition(point, out NavMeshHit hit, 0.8f, -1)) return false;
            var path = new NavMeshPath();
            if (!ag.CalculatePath(hit.position, path) || path.status != NavMeshPathStatus.PathComplete || !ag.SetPath(path)) return false;
            tour.walking = true; tour.legEnd = Time.time + 45f;
            return true;
        }

        private static bool Arrived(Tour tour)
        {
            NavMeshAgent ag = Agent(tour.who);
            if (ag == null) return false;
            if (ag.pathPending) return false;
            if (!ag.hasPath || ag.remainingDistance <= ag.stoppingDistance + 0.3f) { tour.walking = false; return true; }
            return false;
        }

        // With the trolley in front the helper stops further away from where he wants to be
        private static bool GoNear(Tour tour, Vector3 target)
        {
            GameObject body = Body(tour.who);
            float floor = body.transform.position.y, best = float.MaxValue; Vector3 spot = Vector3.zero;
            var path = new NavMeshPath();
            foreach (float r in new[] { 1.5f, 1.8f, 2.2f, 2.7f })
            {
                for (int i = 0; i < 16; i++)
                {
                    float w = i * Mathf.PI / 8f;
                    var p = new Vector3(target.x + Mathf.Sin(w) * r, floor, target.z + Mathf.Cos(w) * r);
                    if (!NavMesh.SamplePosition(p, out NavMeshHit hit, 0.35f, -1)) continue;
                    if (!NavMesh.CalculatePath(body.transform.position, hit.position, -1, path) || path.status != NavMeshPathStatus.PathComplete) continue;
                    float len = 0f; for (int k = 1; k < path.corners.Length; k++) len += Vector3.Distance(path.corners[k - 1], path.corners[k]);
                    if (len < best) { best = len; spot = hit.position; }
                }
                if (best < float.MaxValue) break;
            }
            return best < float.MaxValue && Go(tour, spot);
        }

        private static float Flat(Vector3 a, Vector3 b) { a.y = 0f; b.y = 0f; return Vector3.Distance(a, b); }

        // ---------------------------------------------------------------- Holding the trolley
        private static void Grab(Tour tour)
        {
            GameObject body = Body(tour.who); NavMeshAgent ag = Agent(tour.who);
            body.transform.rotation = Quaternion.Euler(0f, tour.t.UncarriedRotation.eulerAngles.y, 0f);
            try { var nav = TrolleyNav?.GetValue(tour.t) as NavMeshObstacle; if (nav != null) nav.enabled = false; } catch (Exception) { }
            ag.speed = tour.speed * 0.75f;
            // the game's own grip IK that puts your hands on the handle, on the helper's body
            try
            {
                Animator anim = body.GetComponent<Animator>() ?? body.GetComponentInChildren<Animator>();
                var ik = body.GetComponent<PcStore.Player.PushGripIk>();
                if (ik == null) { ik = body.AddComponent<PcStore.Player.PushGripIk>(); if (anim != null) ik.BindAvatar(anim); }
                tour.ik = ik;
            }
            catch (Exception e) { L.LogInfo("Grip: " + e.Message); }
            tour.pushing = true;
        }

        private static void Release(Tour tour)
        {
            if (!tour.pushing) return;
            tour.pushing = false;
            NavMeshAgent ag = Agent(tour.who);
            if (ag != null) ag.speed = tour.speed;
            try { var nav = TrolleyNav?.GetValue(tour.t) as NavMeshObstacle; if (nav != null && tour.t != null) nav.enabled = true; } catch (Exception) { }
        }

        // Every frame after the helper has moved: the trolley stays in front of his hands
        private void LateUpdate()
        {
            if (tours.Count == 0) return;
            foreach (Tour tour in new List<Tour>(tours.Values))
            {
                try
                {
                    if (!tour.pushing) continue;
                    GameObject body = Body(tour.who);
                    if (body == null || !Free(tour.t)) continue;
                    tour.t.PoseForRoot(body.transform.position, body.transform.eulerAngles.y, out Vector3 p, out Quaternion r);
                    tour.t.MasterMoveTo(p, r.eulerAngles.y);
                }
                catch (Exception e) { L.LogWarning("Pushing the trolley: " + e.Message); End(tour, "push failed"); }
            }
        }

        // ---------------------------------------------------------------- The tour
        private static void Run(Tour tour)
        {
            StoreCashier c = tour.who;
            GameObject body = Body(c); NavMeshAgent ag = Agent(c);
            if (body == null || ag == null || !body.activeInHierarchy || !(bool)Working.GetValue(c, null)) { End(tour, "helper off duty"); return; }
            if (tour.t == null || !tour.t.Ready || tour.t.IsCarried) { End(tour, "trolley taken"); return; }
            if (Time.time > tour.tourEnd) { End(tour, "took too long"); return; }
            try { SetPos?.Invoke(c, new object[] { body.transform.position }); SetRot?.Invoke(c, new object[] { body.transform.rotation }); } catch (Exception) { }
            if (tour.walking && !Arrived(tour))
            {
                if (Time.time > tour.legEnd) { End(tour, "way blocked"); }
                return;
            }
            if (Time.time < tour.actAt) return;
            switch (tour.step)
            {
                case Step.ToTrolley:
                    Grab(tour);
                    NextLoad(tour);
                    break;

                case Step.ToCartons:
                    tour.step = Step.Loading; tour.actAt = Time.time + 0.5f;
                    break;

                case Step.Loading:
                    {
                        if (tour.t.RiderCount >= BoxTrolleyRules.MaxBoxes) { ToRacks(tour); break; }
                        StockBoxMobility next = null; float near = 3.2f;
                        Refresh(c);
                        foreach (StockBoxMobility m in Waiting())
                        {
                            if (tour.refused.Contains(m.Box.BoxId)) continue;
                            float d = Flat(m.transform.position, body.transform.position);
                            if (d < near && Worth(c, m, out _)) { near = d; next = m; }
                        }
                        if (next == null) { NextLoad(tour); break; }
                        if (tour.t.MasterSeatRestoredRider(next)) tour.loaded++;
                        else tour.refused.Add(next.Box.BoxId);
                        tour.actAt = Time.time + 0.9f;
                        break;
                    }

                case Step.ToRacks:
                    // let go of the trolley here and carry the cartons one by one
                    Release(tour);
                    NextRider(tour);
                    break;

                case Step.ToRider:
                    {
                        StockBoxMobility m = tour.held;
                        if (m == null || !m.IsRiding || m.Box == null) { NextRider(tour); break; }
                        int set = (int)StaffSetOf.GetValue(c, null);
                        // off the trolley and straight into his hands, the game's own staff carry
                        m.Box.MasterCloseForStorage();
                        // the game still remembers where the carton was put on the trolley (at the pallet): first where it is now
                        m.MasterRestRiding(m.RidingSlot, m.transform.position, m.transform.rotation);
                        RidingTrolley.SetValue(m, 0, null); RidingSlot.SetValue(m, 0, null); NoteRiding?.Invoke(m, null);
                        // the game's own take checks the line of sight, and the trolley itself is in the way: the same steps without that check
                        if (!m.MasterStaffTake(set, body.transform.position) && !TakeFromTrolley(m, set)) { L.LogInfo("Carton could not be taken off the trolley"); tour.refused.Add(m.Box.BoxId); m.MasterLeaveTrolley(); NextRider(tour); break; }
                        Carton(c) = m;
                        if (!tour.rack.StaffReach(tour.bay, out Vector3 stand) || !Go(tour, stand)) { Drop(tour); NextRider(tour); break; }
                        tour.step = Step.ToBay;
                        break;
                    }

                case Step.ToBay:
                    {
                        StockBoxMobility m = tour.held;
                        if (m != null && m.IsStaffCarried)
                        {
                            if (m.MasterStaffStore(tour.rack.InstanceId, tour.bay, body.transform.position)) tour.stored++;
                            else { L.LogInfo("Bay refused the carton, it stays on the floor"); Drop(tour); }
                        }
                        Carton(c) = null; tour.held = null;
                        tour.t.StandSpot(out Vector3 back, out _);
                        if (!Go(tour, back)) { End(tour, "trolley not reachable"); break; }
                        tour.step = Step.BackToTrolley;
                        break;
                    }

                case Step.BackToTrolley:
                    NextRider(tour);
                    break;

                case Step.Home:
                    tour.t.MasterMoveTo(tour.home, tour.homeYaw);
                    End(tour, null);
                    break;
            }
        }

        // Load more if the trolley has room and more cartons wait, otherwise off to the racks (or home if nothing came on)
        private static void NextLoad(Tour tour)
        {
            if (tour.t.RiderCount < BoxTrolleyRules.MaxBoxes)
            {
                GameObject body = Body(tour.who);
                StockBoxMobility first = null; float best = float.MaxValue;
                Refresh(tour.who);
                foreach (StockBoxMobility m in Waiting())
                {
                    if (tour.refused.Contains(m.Box.BoxId) || !Worth(tour.who, m, out _)) continue;
                    float d = (m.transform.position - body.transform.position).sqrMagnitude;
                    if (d < best) { best = d; first = m; }
                }
                if (first != null)
                {
                    if (Flat(first.transform.position, body.transform.position) < 3.2f) { tour.step = Step.Loading; tour.actAt = Time.time + 0.3f; return; }
                    if (tour.loaded < BoxTrolleyRules.MaxBoxes && GoNear(tour, first.transform.position)) { tour.step = Step.ToCartons; return; }
                }
            }
            if (tour.t.RiderCount > 0) ToRacks(tour); else GoHome(tour);
        }

        // Push the trolley near the bay of the first carton on it
        private static void ToRacks(Tour tour)
        {
            Refresh(tour.who);
            StockBoxMobility top = TopRider(tour);
            if (top == null || !HasBay(tour.who, top.Box, out ShelfUnit rack, out int bay)) { DropRest(tour); GoHome(tour); return; }
            Vector3 at = rack.transform.TransformPoint(rack.Definition.slots[bay].localPosition);
            // park in the aisle in front of that bay: behind the spot where the game lets a helper stand at it,
            // so the trolley stops just short of it and the way to the bay stays free (the nearest point could be behind the rack wall)
            bool parked = false;
            if (rack.StaffReach(bay, out Vector3 stand))
            {
                Vector3 dir = stand - at; dir.y = 0f;
                if (dir.sqrMagnitude > 0.0001f) parked = Go(tour, stand + dir.normalized * 2.0f);
                if (!parked) parked = Go(tour, stand);
            }
            if (!parked && !GoNear(tour, at)) { DropRest(tour); GoHome(tour); return; }
            tour.step = Step.ToRacks;
            L.LogInfo("Trolley loaded with " + tour.t.RiderCount + ", off to the racks");
        }

        // The next carton from the top of the stack, with the bay it goes to
        private static void NextRider(Tour tour)
        {
            Refresh(tour.who);
            StockBoxMobility top = TopRider(tour);
            if (top == null) { GoHome(tour); return; }
            if (!HasBay(tour.who, top.Box, out ShelfUnit rack, out int bay))
            {
                L.LogInfo("No bay for a carton on the trolley, it is put down here");
                tour.refused.Add(top.Box.BoxId); top.MasterLeaveTrolley();
                tour.actAt = Time.time + 0.4f; tour.step = Step.BackToTrolley;
                return;
            }
            tour.held = top; tour.rack = rack; tour.bay = bay;
            tour.step = Step.ToRider; tour.actAt = Time.time + 0.6f;
        }

        private static readonly PropertyInfo StaffCarrierP = AccessTools.Property(typeof(StockBoxMobility), "StaffCarrier");
        private static readonly MethodInfo LeftRest = AccessTools.Method(typeof(StockBoxMobility), "OnLeftRestingPlace");
        private static readonly MethodInfo Colliders = AccessTools.Method(typeof(StockBoxMobility), "SetCollidersEnabled", new[] { typeof(bool) });
        private static readonly MethodInfo ListHeld = AccessTools.Method(typeof(StockBoxMobility), "ListStaffHeld", new[] { typeof(bool) });

        // What MasterStaffTake does once its checks have passed (StockBoxMobility in build 27149238)
        private static bool TakeFromTrolley(StockBoxMobility m, int set)
        {
            try
            {
                if (!m.HasStateAuthority || m.IsCarried || m.IsRiding || m.StaffCarrier != 0 || set < 1 || set > 2) return false;
                StaffCarrierP.SetValue(m, set, null);
                LeftRest.Invoke(m, null);
                Colliders.Invoke(m, new object[] { false });
                ListHeld.Invoke(m, new object[] { true });
                return m.IsStaffCarried;
            }
            catch (Exception e) { L.LogInfo("Take from trolley: " + e.Message); return false; }
        }

        private static StockBoxMobility TopRider(Tour tour)
        {
            tour.t.Riders(riders);
            for (int i = riders.Count - 1; i >= 0; i--)
            {
                StockBoxMobility m = riders[i];
                if (m != null && m.IsRiding && m.Box != null && m.Box.IsDocumentReady && !m.Box.IsEmpty && !tour.refused.Contains(m.Box.BoxId)) return m;
            }
            return null;
        }

        private static void Drop(Tour tour)
        {
            StockBoxMobility m = tour.held;
            if (m != null && m.IsStaffCarried) m.MasterStaffDrop();
            Carton(tour.who) = null; tour.held = null;
        }

        // Cartons without a bay come off the trolley here: the trolley goes back empty
        private static void DropRest(Tour tour)
        {
            tour.t.Riders(riders);
            foreach (StockBoxMobility m in riders.ToArray()) if (m != null && m.IsRiding) m.MasterLeaveTrolley();
        }

        private static void GoHome(Tour tour)
        {
            GameObject body = Body(tour.who);
            if (!tour.pushing)
            {
                // walk back to the handle first
                tour.t.StandSpot(out Vector3 grip, out _);
                if (Flat(grip, body.transform.position) > 0.5f) { if (Go(tour, grip)) { tour.step = Step.BackToTrolley; return; } End(tour, "trolley not reachable"); return; }
                Grab(tour);
            }
            tour.t.StandSpotFor(tour.home, tour.homeYaw, out Vector3 stand);
            if (!Go(tour, stand)) { End(tour, "trolley place not reachable"); return; }
            tour.step = Step.Home;
        }

        private static void End(Tour tour, string why)
        {
            if (tour == null) return;
            tours.Remove(tour.who);
            try { Drop(tour); } catch (Exception) { }
            try { Release(tour); } catch (Exception) { }
            TrolleyClaim.Release(tour.t, Me);
            try { Idle.Invoke(tour.who, new object[] { Time.timeAsDouble }); } catch (Exception) { }
            nextLook[tour.who] = Time.time + (why == null ? 3f : 30f);
            L.LogInfo("Trolley tour " + (why == null ? "done" : "ended: " + why) + ", " + tour.loaded + " loaded, " + tour.stored + " stored");
        }
    }
}
