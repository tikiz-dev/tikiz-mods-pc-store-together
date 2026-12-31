using System;
using UnityEngine;

namespace Tikiz.Common
{
    // The flexible credit of Tikiz Bank, for mods that plan with the shop's money (the branch manager).
    // Written by the bank about once a second. Without the bank, without a credit or with an old entry everything is 0.
    internal static class BankShare
    {
        private const string Key = "tikiz.bank", At = "tikiz.bank.at";

        internal static void Set(long owed, long nextDue, long weekDue)
        {
            AppDomain.CurrentDomain.SetData(Key, new[] { owed, nextDue, weekDue });
            AppDomain.CurrentDomain.SetData(At, Time.unscaledTime);
        }

        internal static void Clear() { AppDomain.CurrentDomain.SetData(Key, null); }

        private static long Get(int i)
        {
            var d = AppDomain.CurrentDomain.GetData(Key) as long[];
            object at = AppDomain.CurrentDomain.GetData(At);
            if (d == null || i >= d.Length || !(at is float)) return 0L;
            float age = Time.unscaledTime - (float)at;
            return age >= 0f && age < 10f ? Math.Max(0L, d[i]) : 0L;
        }

        // Still to be paid back, in cents
        internal static long Owed { get { return Get(0); } }

        // What the bank takes at the next change of day
        internal static long NextDue { get { return Get(1); } }

        // What it takes at the next seven changes of day together
        internal static long WeekDue { get { return Get(2); } }
    }
}
