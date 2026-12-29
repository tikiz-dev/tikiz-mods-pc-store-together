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

        // Game 1.6.0: stock assistants with the trolley skill use the box trolleys themselves
        private static readonly System.Reflection.FieldInfo Run = HarmonyLib.AccessTools.Field(typeof(PcStore.Shop.StoreCashier), "runTrolley");

        public static bool GameStaff(PcStore.World.BoxTrolley trolley)
        {
            if (trolley == null) return false;
            if (trolley.IsStaffPushed) return true;
            PcStore.Shop.StoreCareer c = PcStore.Shop.StoreCareer.Instance;
            if (c == null || Run == null) return false;
            for (int i = 0; i < 2; i++)
            {
                PcStore.Shop.StoreCashier s = i == 0 ? c.Cashier : c.Staff(1);
                if (s != null && Run.GetValue(s) as PcStore.World.BoxTrolley == trolley) return true;
            }
            return false;
        }

        // The other way round: the game's assistants leave a trolley alone that one of our mods is using
        public static void GuardFromStaff(HarmonyLib.Harmony h)
        {
            h.Patch(HarmonyLib.AccessTools.Method(typeof(PcStore.World.BoxTrolley), "StaffMayTake"), postfix: new HarmonyLib.HarmonyMethod(typeof(TrolleyClaim), nameof(AfterMayTake)));
        }

        private static void AfterMayTake(PcStore.World.BoxTrolley __instance, ref bool __result) { if (__result && Busy(__instance, "")) __result = false; }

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
