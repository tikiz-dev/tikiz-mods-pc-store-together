using System;
using PcStore.Shop;
using PcStore.World;
using UnityEngine;
using UnityEngine.UI;

namespace Tikiz.Crate
{
    // Own picture of the crate (white, 128 x 128, tinted where it is shown)
    internal static class Icon
    {
        private const string Png = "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";
        private static Sprite sprite;

        internal static Sprite Crate
        {
            get
            {
                if (sprite != null) return sprite;
                var t = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = "Tikiz crate", hideFlags = HideFlags.HideAndDontSave, wrapMode = TextureWrapMode.Clamp };
                if (!ImageConversion.LoadImage(t, Convert.FromBase64String(Png))) return null;
                t.filterMode = FilterMode.Trilinear;
                sprite = Sprite.Create(t, new Rect(0f, 0f, t.width, t.height), new Vector2(0.5f, 0.5f), 100f);
                sprite.name = "Tikiz crate"; sprite.hideFlags = HideFlags.HideAndDontSave;
                return sprite;
            }
        }

        // The card in the store improvements: own crate instead of the trolley
        internal static void Card(StoreManagementApp app)
        {
            if (Crate == null) return;
            foreach (RectTransform card in app.GetComponentsInChildren<RectTransform>(true))
            {
                if (card.name != "Tikiz crate") continue;
                var old = card.GetComponentInChildren<ManagementIllustration>(true);
                if (old == null) continue;
                foreach (Transform child in old.transform) child.gameObject.SetActive(false);
                old.preserveAspect = false;
                ShopPage.Round(old, ShopPage.PaperWell);
                RectTransform r = StoreUi.Rect("Crate", old.transform, new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(72f, 72f), Vector2.zero);
                Image i = r.gameObject.AddComponent<Image>();
                i.sprite = Crate; i.color = ShopPage.Text; i.preserveAspect = true; i.raycastTarget = false;
                r.gameObject.layer = old.gameObject.layer;
            }
        }
    }
}