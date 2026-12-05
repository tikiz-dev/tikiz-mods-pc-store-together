using UnityEngine;

namespace Tikiz.Common
{
    // Which of our mods is using a box trolley right now. A marker object on the trolley itself, so every mod sees it,
    // whichever assembly it lives in. Nothing is saved: after a load every trolley is free again.
    public static class TrolleyClaim
    {
        private const string Prefix = "tikiz.trolley.busy:";

        // Somebody else (another of our mods) has it
        public static bool Busy(Component trolley, string me)
        {
            if (trolley == null) return false;
            foreach (Transform c in trolley.transform)
                if (c != null && c.name.StartsWith(Prefix, System.StringComparison.Ordinal) && c.name != Prefix + me) return true;
            return false;
        }

        public static void Claim(Component trolley, string me)
        {
            if (trolley == null || trolley.transform.Find(Prefix + me) != null) return;
            var g = new GameObject(Prefix + me);
            g.transform.SetParent(trolley.transform, false);
        }

        public static void Release(Component trolley, string me)
        {
            if (trolley == null) return;
            Transform c = trolley.transform.Find(Prefix + me);
            if (c == null) return;
            c.name = "tikiz.trolley.free";
            Object.Destroy(c.gameObject);
        }
    }
}
