using System;
using System.Collections.Generic;
using System.Text;
using Fusion;
using Fusion.Sockets;
using PcStore.Shop;
using UnityEngine;
using Tikiz.Common;

namespace Tikiz.RackSigns
{
    // Co-op (reports from players, December 2026: "you can not see the rack signs the other person has assigned"). The signs live in a
    // file of the host. The host sends them, with the purposes of the shelves, to every other player through Fusion's free data channel
    // (NetworkRunner.SendReliableDataToPlayer, the game does not use it): whenever they change and when someone joins. A player who is not
    // the host shows what the host sent and never writes his own file; what he writes on a sign goes to the host, who keeps and sends it.
    // NOT tested with two players (one Steam account cannot join its own room).
    public sealed partial class Plugin
    {
        private const int Channel = 7342, FromHost = 1, ToHost = 2;
        private NetworkRunner hooked;
        private string sentState;
        private readonly HashSet<PlayerRef> sentTo = new HashSet<PlayerRef>();
        private float netNext;

        private static ShopProgress Shop { get { StoreCareer c = StoreCareer.Instance; return c != null ? c.Shop : null; } }

        // Alone or host: the file counts. In a room as a guest: the host's signs count.
        private static bool Guest
        {
            get
            {
                ShopProgress s = Shop;
                return s != null && s.Object != null && s.Object.IsValid && s.Runner != null && s.Runner.IsRunning && !s.HasStateAuthority;
            }
        }

        private void NetTick()
        {
            ShopProgress s = Shop;
            NetworkRunner r = s != null && s.Object != null && s.Object.IsValid ? s.Runner : null;
            if (r == null || !r.IsRunning) return;
            if (r != hooked)
            {
                hooked = r; sentState = null; sentTo.Clear();
                r.AddCallbacks(new NetworkDelegates { OnReliableDataReceived = Received });
            }
            if (Guest || Time.unscaledTime < netNext) return;
            netNext = Time.unscaledTime + 2f;
            // The host: again to everybody when something changed, otherwise only to players who joined since
            string state = State();
            bool changed = state != sentState;
            foreach (PlayerRef p in r.ActivePlayers)
            {
                if (p == r.LocalPlayer || (!changed && sentTo.Contains(p))) continue;
                try { r.SendReliableDataToPlayer(p, ReliableKey.FromInts(Channel, FromHost, 0, 0), Encoding.UTF8.GetBytes(state)); sentTo.Add(p); }
                catch (Exception e) { L.LogWarning("Signs to player " + p + ": " + e.Message); }
            }
            if (changed) { sentState = state; sentTo.RemoveWhere(p => !Has(r, p)); }
        }

        private static bool Has(NetworkRunner r, PlayerRef p) { foreach (PlayerRef q in r.ActivePlayers) if (q == p) return true; return false; }

        private string State()
        {
            var b = new StringBuilder();
            foreach (KeyValuePair<int, string> s in signs) b.Append("s ").Append(s.Key).Append(' ').Append(s.Value.Replace('\n', ' ')).Append('\n');
            foreach (KeyValuePair<int, int> u in RackUse.All) b.Append("u ").Append(u.Key).Append(' ').Append(u.Value).Append('\n');
            return b.ToString();
        }

        private void Apply(string state)
        {
            signs.Clear(); RackUse.All.Clear();
            foreach (string line in state.Split('\n'))
            {
                if (line.Length < 4) continue;
                int cut = line.IndexOf(' ', 2);
                if (cut < 0 || !int.TryParse(line.Substring(2, cut - 2), out int id)) continue;
                string rest = line.Substring(cut + 1);
                if (line[0] == 's') signs[id] = rest;
                else if (line[0] == 'u' && int.TryParse(rest, out int use) && use != 0) RackUse.All[id] = use;
            }
            next = 0f;
        }

        private void Received(NetworkRunner r, PlayerRef from, ReliableKey key, ReadOnlySpan<byte> data)
        {
            try
            {
                key.GetInts(out int channel, out int kind, out _, out _);
                if (channel != Channel) return;
                string state = Encoding.UTF8.GetString(data.ToArray());
                if (kind == FromHost && Guest) { Apply(state); L.LogInfo("Signs from the host: " + signs.Count); }
                else if (kind == ToHost && !Guest && slot >= 0) { Apply(state); Save(); L.LogInfo("Signs from player " + from + ": " + signs.Count); }
            }
            catch (Exception e) { L.LogWarning("Signs received: " + e.Message); }
        }

        // A guest's change goes to the host instead of a file
        private bool SendToHost()
        {
            if (!Guest) return false;
            try
            {
                NetworkRunner r = Shop.Runner;
                PlayerRef host = Shop.Object.StateAuthority;
                r.SendReliableDataToPlayer(host, ReliableKey.FromInts(Channel, ToHost, 0, 0), Encoding.UTF8.GetBytes(State()));
            }
            catch (Exception e) { L.LogWarning("Signs to the host: " + e.Message); }
            return true;
        }
    }
}
