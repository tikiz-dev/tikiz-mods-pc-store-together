using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Configuration;
using HarmonyLib;
using PcStore;
using PcStore.Bench;
using PcStore.Player;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.AI;
using Tikiz.Common;

namespace Tikiz.BranchManager
{
    // The figure in the shop. Built from the game's own body like cashier and stock assistant, walks on the game's own paths.
    // What it carries stays where it is for the game until it arrives, only the picture moves along. So every save on the way is valid.
    public sealed partial class Plugin
    {
        private ConfigEntry<bool> woman;
        private static readonly MethodInfo Colliders = AccessTools.Method(typeof(CarriedObject), "SetCollidersEnabled");
        private GameObject body;
        private Animator anim;
        private NavMeshAgent agent;
        private Transform anchor;
        private CarryPoseApplier poser;
        private CarriedObject load;
        private Vector3 face;
        private bool facing, arrived;

        private void InitFigure(Harmony h)
        {
            woman = Config.Entry("Figure", "Woman", true, "Figur: Frau (aus: Mann)", "Figure: woman (off: man)");
            woman.SettingChanged += delegate { Dismiss(); };
            try
            {
                h.Patch(AccessTools.Method(typeof(PcMobility), "Render"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeRender)));
                h.Patch(AccessTools.Method(typeof(StockBoxMobility), "Render"), prefix: new HarmonyMethod(typeof(Plugin), nameof(BeforeRender)));
                h.Patch(AccessTools.PropertyGetter(typeof(PcMobility), "RepairSavePosition"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterSavePosition)));
                h.Patch(AccessTools.Method(typeof(StockBox), "CaptureCarton"), postfix: new HarmonyMethod(typeof(Plugin), nameof(AfterCarton)));
                canCarry = true;
            }
            catch (Exception e) { L.LogWarning("Carrying not possible: " + e.Message); }
        }

        private bool canCarry;

        private static bool BeforeRender(CarriedObject __instance) { return I == null || I.load != __instance; }

        private static void AfterSavePosition(PcMobility __instance, ref Vector3 __result) { if (I != null && I.load == __instance) __result = __instance.UncarriedPosition; }

        private static void AfterCarton(StockBox __instance, SavedCarton __result)
        {
            if (I == null || I.load == null || __result == null || I.load.gameObject != __instance.gameObject) return;
            __result.position = I.load.UncarriedPosition; __result.rotation = I.load.UncarriedRotation;
        }

        // ---------------------------------------------------------------- Body
        private bool Figure()
        {
            if (body != null) return agent != null && agent.enabled && agent.isOnNavMesh;
            CustomerSpawner people = SceneLookup.First<CustomerSpawner>();
            GameObject model = people != null ? people.BodyFor(woman.Value) : null;
            if (model == null) return false;
            Vector3 start = people.transform.position + people.transform.right * 1.7f;
            if (NavMesh.SamplePosition(start, out NavMeshHit hit, 3f, -1)) start = hit.position;
            body = Instantiate(model, start, Quaternion.identity);
            body.name = "Tikiz branch manager";
            foreach (Collider c in body.GetComponentsInChildren<Collider>(true)) Destroy(c);
            CustomerAppearance look = body.GetComponent<CustomerAppearance>();
            if (look != null)
            {
                WardrobeLook w = StaffCast.At(woman.Value ? 1 : 0);
                w.Body = woman.Value ? 1 : 0; w.Face = woman.Value ? 0 : 1; w.Hair = woman.Value ? 11 : 4; w.HairColour = woman.Value ? 1 : 0; w.TopColour = 1; w.Glasses = 1; w.Beard = 0;
                look.ApplyStaff(w);
            }
            anim = body.GetComponent<Animator>();
            if (anim != null) { anim.runtimeAnimatorController = people.BodyAnimator; anim.applyRootMotion = false; }
            CharacterLocomotion.BindNpc(anim);
            anchor = new GameObject("Carry anchor").transform;
            anchor.SetParent(body.transform, false);
            if (!PlayerController.AttachCarryAnchorToHand(anim, anchor)) { Destroy(anchor.gameObject); anchor = null; }
            if (engine != null) engine.hand = anchor != null ? anchor : body.transform;
            if (!body.TryGetComponent(out poser)) poser = body.AddComponent<CarryPoseApplier>();
            poser.BindAvatar(anim);
            agent = body.AddComponent<NavMeshAgent>();
            agent.enabled = false;
            agent.radius = 0.25f; agent.height = 1.7f; agent.speed = 1.9f; agent.angularSpeed = 540f; agent.stoppingDistance = 0.08f;
            agent.updateRotation = false; agent.obstacleAvoidanceType = ObstacleAvoidanceType.NoObstacleAvoidance;
            if (NavMesh.SamplePosition(body.transform.position, out hit, 2f, -1)) { body.transform.position = hit.position; agent.enabled = true; }
            L.LogInfo("Figure at " + body.transform.position);
            return agent.enabled && agent.isOnNavMesh;
        }

        private void Dismiss()
        {
            PutDown();
            if (body != null) Destroy(body);
            body = null; anim = null; agent = null; anchor = null; poser = null;
        }

        // An expansion of the shop can take the floor away
        private void Recover()
        {
            if (body == null || agent == null || (agent.enabled && agent.isOnNavMesh)) return;
            if (NavMesh.SamplePosition(body.transform.position, out NavMeshHit hit, 4f, -1)) { agent.enabled = false; body.transform.position = hit.position; agent.enabled = true; }
        }

        private void LateUpdate()
        {
            if (body == null || !body.activeSelf) return;
            try
            {
                Vector3 v = agent != null && agent.enabled && agent.isOnNavMesh ? agent.velocity : Vector3.zero;
                v.y = 0f;
                if (v.sqrMagnitude > 0.02f) Turn(v, 540f);
                else if (facing) { Vector3 to = face - body.transform.position; to.y = 0f; if (to.sqrMagnitude > 0.001f) Turn(to, 360f); }
                if (load != null && (load.Object == null || !load.Object.IsValid || load.IsCarried)) load = null;
                CarryPose pose = load != null ? load.Pose : null;
                if (poser != null) poser.StaffPose = pose;
                Hands(load == null && v.sqrMagnitude < 0.02f && (handsOn || (atDesk && task.Count == 0)));
                if (load == null) return;
                bool hand = pose != null && pose.itemSpace == CarryPose.ItemSpace.HandAnchor;
                Matrix4x4 m = pose == null || (hand && anchor == null)
                    ? body.transform.localToWorldMatrix * Matrix4x4.Translate(new Vector3(0f, 0.95f, 0.42f))
                    : (hand ? anchor.localToWorldMatrix : body.transform.localToWorldMatrix) * Matrix4x4.TRS(pose.itemLocalPosition, Quaternion.Euler(pose.itemLocalEuler), Vector3.one);
                load.transform.SetPositionAndRotation(m.GetPosition(), m.rotation);
            }
            catch (Exception e) { L.LogWarning("Figure: " + e.Message); PutDown(); }
        }

        // Both arms forward, the hands move a little: typing at the computer, working at the bench
        private bool handsOn;
        private float handsWeight;

        private void Hands(bool on)
        {
            handsWeight = Mathf.MoveTowards(handsWeight, on ? 1f : 0f, Time.deltaTime * 2.5f);
            if (handsWeight <= 0f || anim == null || !anim.isHuman) return;
            float quick = handsOn ? 3.2f : 9f, swing = handsOn ? 9f : 3.5f;
            Arm(HumanBodyBones.RightUpperArm, HumanBodyBones.RightLowerArm, 1f, Mathf.Sin(Time.time * quick) * swing, handsOn ? 42f : 24f);
            Arm(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm, -1f, Mathf.Sin(Time.time * quick * 0.83f + 1.7f) * swing, handsOn ? 42f : 24f);
        }

        private void Arm(HumanBodyBones upper, HumanBodyBones lower, float side, float move, float lift)
        {
            Transform u = anim.GetBoneTransform(upper), l = anim.GetBoneTransform(lower);
            if (u == null || l == null) return;
            Vector3 right = body.transform.right;
            u.rotation = Quaternion.AngleAxis(-(lift + move * 0.3f) * handsWeight, right) * u.rotation;
            l.rotation = Quaternion.AngleAxis(side * -14f * handsWeight, body.transform.up) * Quaternion.AngleAxis(-(62f + move) * handsWeight, right) * l.rotation;
        }

        private void Turn(Vector3 to, float speed) { body.transform.rotation = Quaternion.RotateTowards(body.transform.rotation, Quaternion.LookRotation(to), speed * Time.deltaTime); }

        // ---------------------------------------------------------------- Carrying
        private bool PickUp(CarriedObject o)
        {
            if (!canCarry || o == null || o.Object == null || !o.Object.IsValid || !o.HasStateAuthority || o.IsCarried || o.IsFalling) return false;
            load = o;
            try { Colliders.Invoke(o, new object[] { false }); } catch (Exception) { }
            return true;
        }

        // Back to where the game says it is, or to the place it has just been given
        private void PutDown()
        {
            CarriedObject o = load;
            load = null;
            if (poser != null) poser.StaffPose = null;
            if (o == null || o.Object == null || !o.Object.IsValid) return;
            try { Colliders.Invoke(o, new object[] { true }); o.transform.SetPositionAndRotation(o.UncarriedPosition, o.UncarriedRotation); } catch (Exception) { }
        }

        // ---------------------------------------------------------------- Walking
        private readonly NavMeshPath[] paths = { null };

        private bool Route(Vector3 to, out float length)
        {
            length = 0f;
            if (paths[0] == null) paths[0] = new NavMeshPath();
            NavMeshPath p = paths[0];
            if (!agent.CalculatePath(to, p) || p.status != NavMeshPathStatus.PathComplete) return false;
            Vector3[] c = p.corners;
            for (int i = 1; i < c.Length; i++) length += Vector3.Distance(c[i - 1], c[i]);
            return true;
        }

        // A free spot next to something, reachable, without a wall in between
        private bool Spot(Vector3 target, Transform own, out Vector3 spot)
        {
            spot = Vector3.zero;
            float best = float.MaxValue;
            float floor = body.transform.position.y;
            foreach (float r in new[] { 0.65f, 0.85f, 1.05f, 1.3f, 1.7f, 2.1f })
            {
                for (int i = 0; i < 12; i++)
                {
                    float w = i * Mathf.PI / 6f;
                    var p = new Vector3(target.x + Mathf.Sin(w) * r, floor, target.z + Mathf.Cos(w) * r);
                    if (!NavMesh.SamplePosition(p, out NavMeshHit hit, 0.35f, -1)) continue;
                    if (!WorkerReach.Clear(hit.position, target, own) || !Route(hit.position, out float n) || n >= best) continue;
                    best = n; spot = hit.position;
                }
                if (best < float.MaxValue) return true;
            }
            return false;
        }

        private IEnumerator Walk(Vector3 to, Vector3 look)
        {
            arrived = false; facing = false;
            for (int tries = 0; tries < 3; tries++)
            {
                if (!Figure() || !NavMesh.SamplePosition(to, out NavMeshHit hit, 0.8f, -1) || !Route(hit.position, out float n)) { Recover(); yield return 0.5f; continue; }
                agent.SetPath(paths[0]);
                float end = Time.time + 6f + n / agent.speed * 2f, still = 0f;
                while (Time.time < end && still < 2.5f)
                {
                    if (agent == null || !agent.enabled || !agent.isOnNavMesh) break;
                    if (!agent.pathPending && agent.remainingDistance <= 0.15f) { arrived = true; break; }
                    still = agent.velocity.sqrMagnitude < 0.01f ? still + Time.deltaTime : 0f;
                    yield return null;
                }
                if (agent != null && agent.enabled && agent.isOnNavMesh) agent.ResetPath();
                if (arrived) break;
            }
            face = look; facing = true;
            if (arrived) yield return 0.45f;
        }

        private IEnumerator WalkTo(Vector3 target, Transform own)
        {
            arrived = false;
            if (!Figure()) yield break;
            if (!Spot(target, own, out Vector3 spot)) { if (doing.Length > 0) L.LogInfo("No way to " + target + " (" + doing + ")"); yield break; }
            yield return Walk(spot, target);
        }
    }
}
