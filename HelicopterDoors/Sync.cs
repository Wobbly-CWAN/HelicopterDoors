using System.Collections.Generic;
using ModdingToolkit;
using UnityEngine;

namespace HelicopterDoors
{
    /// <summary>
    /// Host-owned door state. Step 3 holds the registry, the pending states and the host's toggle rule; the ModChannel messages
    /// (Toggle, State, Snapshot) come with step 5.
    /// </summary>
    internal static class Sync
    {
        /// <summary>F on the door buttons (ModInteract) is available.</summary>
        internal static bool FOn = true;

        internal static readonly Dictionary<uint, HeliDoor> Registry = new Dictionary<uint, HeliDoor>();
        /// <summary>States of vehicles not set up here yet; HeliDoor.Start applies them with SetMotion.</summary>
        internal static readonly Dictionary<uint, (bool Closed, float T)> Pending = new Dictionary<uint, (bool Closed, float T)>();
        /// <summary>Host only: vehicle id to Time.time of its last accepted toggle.</summary>
        internal static readonly Dictionary<uint, float> LastToggle = new Dictionary<uint, float>();

        private const float ThrottleSeconds = 1.0f, GrabCooldownSeconds = 2.0f;

        internal static void Init(Plugin mod) { }

        /// <summary>This machine is the authority, or the host has the mod.</summary>
        internal static bool HostReady => Net.IsAuthority || Net.HostHasMod(MyPluginInfo.PLUGIN_GUID);

        /// <summary>Ask for a toggle. Step 4: only the authority path (offline and host); the message to the host comes with step 5.</summary>
        internal static void RequestToggle(HeliDoor door, int source, ModPlayer player)
        {
            if (!door) return;
            if (Net.IsAuthority) HostToggle(door, source, player != null ? player.GameController as PlayerController : null);
        }

        internal static void Register(HeliDoor d) { Registry[d.Id] = d; }

        internal static void Unregister(HeliDoor d)
        {
            if (Registry.TryGetValue(d.Id, out var cur) && cur == d) { Registry.Remove(d.Id); LastToggle.Remove(d.Id); }
        }

        internal static void Clear() { Registry.Clear(); Pending.Clear(); LastToggle.Clear(); }

        internal static void ClearPending() => Pending.Clear();

        private static bool Since(HeliDoor d, float seconds) => LastToggle.TryGetValue(d.Id, out var t) && Time.time - t < seconds;

        internal static bool Throttled(HeliDoor d) => Since(d, ThrottleSeconds);

        internal static bool GrabCooldown(HeliDoor d) => Since(d, GrabCooldownSeconds);

        /// <summary>Host only (also from the grab and offline): flip the door.</summary>
        internal static void HostToggle(HeliDoor door, int source, PlayerController presser)
        {
            if (!door || Throttled(door)) return;
            LastToggle[door.Id] = Time.time;
            door.SetClosed(!door.Closed, true);
            door.PressButton(source);
            // Step 5 sends the State message to the clients.
        }
    }
}
