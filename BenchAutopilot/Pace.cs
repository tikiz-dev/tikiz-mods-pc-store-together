// The same time as by hand: the circle that fills while the mouse is held, read from the game, and almost no pause in between.
using System.Collections;
using System.Reflection;
using HarmonyLib;
using PcStore.Bench;
using PcStore.Interaction;
using PcStore.Parts;
using UnityEngine;

namespace Tikiz.BenchAutopilot
{
    public sealed partial class Plugin
    {
        private float holdPart, holdScrew;
        // 1 is the time by hand. The branch manager gets quicker with her skill, the autopilot stays at 1.
        internal static float HandTime = 1f;

        private void ReadHold()
        {
            if (holdPart > 0f) return;
            holdPart = 1.1f; holdScrew = 0.7f;
            FieldInfo part = AccessTools.Field(typeof(BenchInteractor), "holdDuration"), screw = AccessTools.Field(typeof(BenchInteractor), "screwHoldDuration");
            foreach (BenchInteractor b in Resources.FindObjectsOfTypeAll<BenchInteractor>())
            {
                if (b == null || part == null || screw == null) continue;
                holdPart = Mathf.Clamp((float)part.GetValue(b), 0.1f, 5f);
                holdScrew = Mathf.Clamp((float)screw.GetValue(b), 0.1f, 5f);
                break;
            }
            L.LogInfo("By hand: " + holdPart.ToString("0.00") + " s per part, " + holdScrew.ToString("0.00") + " s per screw");
        }

        private partial class Rebuild
        {
            private PcAssemblyView turning;

            protected float PartGap { get { return p.byHand.Value ? 0.12f : p.partTime.Value * HandTime; } }
            protected float ScrewGap { get { return p.byHand.Value ? 0.08f : p.screwTime.Value * HandTime; } }

            protected IEnumerator Hold()
            {
                if (!p.byHand.Value) yield break;
                p.ReadHold();
                yield return Pause(p.holdPart * HandTime);
            }

            // The screw turns while it is held, a half loosened one takes only the rest
            protected IEnumerator HoldScrew(int slot, int index, FastenerPhase phase, bool fit, float now)
            {
                if (!p.byHand.Value) yield break;
                p.ReadHold();
                PcAssemblyView v = A.GetComponentInChildren<PcAssemblyView>();
                float goal = fit ? 1f : 0f;
                while (now != goal)
                {
                    now = Mathf.MoveTowards(now, goal, Time.deltaTime / (p.holdScrew * HandTime));
                    if (v != null) { v.SetFastenerPreview(slot, index, phase, now); turning = v; }
                    yield return null;
                }
            }

            protected void EndHold()
            {
                if (turning != null) turning.ClearFastenerPreview();
                turning = null;
            }
        }
    }
}
