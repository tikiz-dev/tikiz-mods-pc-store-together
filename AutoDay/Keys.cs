using System;
using BepInEx.Configuration;
using PcStore.Frontend;
using PcStore.Player;
using PcStore.Shop;
using PcStore.World;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Controls;
using Tikiz.Common;
using static Tikiz.Common.Lang;

namespace Tikiz.AutoDay
{
    // Plus and minus change the speed of the clock, a small note in the middle of the screen shows the new one
    public sealed partial class Plugin
    {
        private ConfigEntry<Key> faster, slower;
        private ConfigEntry<bool> mainKeys;
        private Canvas note;
        private TMP_Text noteText;
        private float noteUntil;

        private void InitKeys()
        {
            faster = Config.Entry("Day", "KeyFaster", Key.NumpadPlus, "Uhr schneller", "Clock faster");
            slower = Config.Entry("Day", "KeySlower", Key.NumpadMinus, "Uhr langsamer", "Clock slower");
            mainKeys = Config.Entry("Day", "MainPlusMinus", true, "Auch Plus und Minus der Tastatur", "Main plus and minus too", help: "Auch Plus und Minus neben den Buchstaben ändern das Tempo.|Plus and minus next to the letters work too.");
        }

        private static bool Typing()
        {
            GameObject g = EventSystem.current != null ? EventSystem.current.currentSelectedGameObject : null;
            return g != null && g.GetComponent<TMP_InputField>() != null;
        }

        private void Keys()
        {
            if (note != null && Time.unscaledTime >= noteUntil) Hide();
            Keyboard k = Keyboard.current;
            if (k == null || !k.anyKey.wasPressedThisFrame) return;
            try
            {
                int step = (faster.Value != Key.None && k[faster.Value].wasPressedThisFrame) ? 1 : (slower.Value != Key.None && k[slower.Value].wasPressedThisFrame) ? -1 : 0;
                if (step == 0 && mainKeys.Value) step = Printed(k);
                if (step == 0 || Clock() == null || SettingsPanel.BlocksInput || PricePanel.ModalOpen || Typing()) return;
                PlayerController p = StoreCareer.Instance.LocalPlayer;
                if (p == null || p.InCardEntry || (p.UiCaptured && !p.InBenchMode)) return;
                int i = Array.IndexOf(Speeds, speed.Value);
                if (i < 0) i = Array.IndexOf(Speeds, Normal);
                i = Mathf.Clamp(i + step, 0, Speeds.Length - 1);
                speed.Value = Speeds[i];
                Say(T("Tempo der Uhr: ", "Speed of the clock: ") + speed.Value + (speed.Value == Normal ? T(" (normal)", " (normal)") : ""));
            }
            catch (Exception e) { L.LogWarning("Keys: " + e.Message); }
        }

        // What is printed on the key, so it fits every keyboard. Without a plus of its own (US) the = key counts.
        private static int Printed(Keyboard k)
        {
            bool plus = false, equals = false, minus = false, own = false;
            foreach (KeyControl c in k.allKeys)
            {
                if (c == null || (c.keyCode >= Key.NumpadEnter && c.keyCode <= Key.Numpad9)) continue;
                string t = c.displayName;
                if (t == "+") { own = true; plus |= c.wasPressedThisFrame; }
                else if (t == "=") equals |= c.wasPressedThisFrame;
                else if (t == "-") minus |= c.wasPressedThisFrame;
            }
            return plus || (equals && !own) ? 1 : minus ? -1 : 0;
        }

        private void Say(string t)
        {
            if (note == null)
            {
                note = StoreUi.Canvas("Tikiz clock note", 107);
                RectTransform box = StoreUi.Rect("Box", note.transform, new Vector2(0.5f, 1f), new Vector2(0.5f, 1f), new Vector2(380f, 56f), new Vector2(0f, -150f));
                StoreUi.Surface(box, new Color(0.025f, 0.03f, 0.04f, 0.78f));
                noteText = StoreUi.Text("Text", box, "", 22, true);
                StoreUi.Fill(noteText.rectTransform, 12f, 4f, 12f, 4f);
                noteText.alignment = TextAlignmentOptions.Center; noteText.textWrappingMode = TextWrappingModes.NoWrap;
            }
            noteText.text = t;
            noteUntil = Time.unscaledTime + 1.8f;
        }

        private void Hide() { if (note != null) Destroy(note.gameObject); note = null; noteText = null; }
    }
}
