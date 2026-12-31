// Dust is blown off like by hand: same jet, same sound, same time per part, also with the air compressor.
using System;
using System.Collections;
using HarmonyLib;
using PcStore.Audio;
using PcStore.Bench;
using PcStore.Interaction;
using PcStore.Shop;
using PcStore.Parts;
using UnityEngine;
using static Tikiz.Common.Lang;

namespace Tikiz.BenchAutopilot
{
    public sealed partial class Plugin
    {
        private partial class Rebuild
        {
            private GameObject tool;
            private AirDusterSpray jet;
            private AudioSource hiss;

            // Same formula as the game's BenchInteractor.SecondsToClean
            private static float SecondsToClean(PcAssemblyView view, int key)
            {
                if (view == null || !view.TryGetAimVolume(key, out Matrix4x4 f, out Bounds b)) return 3f;
                float scale = (f.MultiplyVector(Vector3.right).magnitude + f.MultiplyVector(Vector3.up).magnitude + f.MultiplyVector(Vector3.forward).magnitude) / 3f;
                return Mathf.Clamp(1.2f + 6f * b.size.magnitude * scale, 1.6f, 5.5f);
            }

            protected IEnumerator Blow(int key)
            {
                PcAssemblyView view = A.GetComponentInChildren<PcAssemblyView>();
                bool strong = CareerBalance.AirCompressorOwned(A.WorkshopLedger);
                float rate = 255f / SecondsToClean(view, key) * (strong ? 2.5f : 1f);
                // By hand the nozzle has to be moved to the next part first
                for (float until = Time.time + (p.byHand.Value ? 0.6f : 0f); Time.time < until;) { Jet(view, key, strong, false); yield return null; }
                float unsent = 0f, flush = 0f, end = Time.time + 20f;
                while (A.GetDust(key) > 0 && Time.time < end)
                {
                    if (!A.ValidateBlowDust(key, Me, out string why)) throw new Halt(T("Staub: ", "Dust: ") + Clear(why));
                    float amount = rate * Time.deltaTime;
                    unsent += amount; flush += Time.deltaTime;
                    bool clean = view != null && view.BlowDustLocally(key, amount) <= 0f;
                    if (clean) { A.RequestBlowDust(key, 255); unsent = 0f; flush = 0f; }
                    else if (flush >= 0.2f && unsent >= 1f) { int whole = Mathf.FloorToInt(unsent); unsent -= whole; flush = 0f; A.RequestBlowDust(key, whole); }
                    Jet(view, key, strong, true);
                    if (clean) { yield return Until(() => A.GetDust(key) == 0, 1.5f, null); break; }
                    yield return null;
                }
                if (jet != null) jet.Stop();
            }

            private void Jet(PcAssemblyView view, int key, bool strong, bool blowing)
            {
                try
                {
                    Camera eye = Viewer();
                    Transform own = p.HandOf != null ? p.HandOf(A) : p.hand, cam = own != null ? own : eye != null ? eye.transform : null;
                    if (cam == null || view == null || !view.TryGetAimVolume(key, out Matrix4x4 f, out Bounds b)) return;
                    if (tool == null)
                    {
                        tool = new GameObject("Tikiz air duster");
                        tool.transform.SetParent(A.transform, false);
                        jet = AirDusterSpray.Create(tool.transform);
                        GameSoundSet[] sets = Resources.FindObjectsOfTypeAll<GameSoundSet>();
                        foreach (GameSoundSet set in sets)
                        {
                            if (set == null || set.airDusterLoop == null) continue;
                            hiss = AudioSources.EnsureChild(tool.transform, "Air Duster Audio", set.GroupFor(AudioBus.Ui), true, true, 1.5f, 9f);
                            set.PlayLoop(hiss, set.airDusterLoop);
                            hiss.pitch = strong ? 0.82f : 1f;
                            break;
                        }
                    }
                    // Small sweeps over the part, like a hand would move
                    Vector3 aim = b.center + Vector3.Scale(b.extents, new Vector3(Mathf.Sin(Time.time * 2.3f), Mathf.Sin(Time.time * 3.1f), Mathf.Sin(Time.time * 1.7f)) * 0.55f);
                    Vector3 target = f.MultiplyPoint3x4(aim), from = cam.position;
                    var ray = new Ray(from, (target - from).normalized);
                    Matrix4x4 back = f.inverse;
                    var local = new Ray(back.MultiplyPoint3x4(from), back.MultiplyVector(ray.direction));
                    if (b.IntersectRay(local, out float at)) target = f.MultiplyPoint3x4(local.origin + local.direction * at);
                    if (jet != null) jet.Spray(cam, ray, target, blowing, strong);
                }
                catch (Exception e) { L.LogWarning("Air duster: " + e.Message); }
            }

            // The camera that really draws the screen: at the bench it is not the main camera
            private static Camera Viewer()
            {
                Camera best = null;
                foreach (Camera c in Camera.allCameras)
                    if (c != null && c.isActiveAndEnabled && c.targetTexture == null && c.cullingMask != 0 && !c.orthographic && (best == null || c.depth > best.depth)) best = c;
                return best != null ? best : Camera.main;
            }

            private void Quiet()
            {
                EndHold();
                if (hiss != null) hiss.Stop();
                if (jet != null) jet.Stop();
                if (tool != null) UnityEngine.Object.Destroy(tool, 1.2f);
                tool = null; jet = null; hiss = null;
            }
        }
    }
}
