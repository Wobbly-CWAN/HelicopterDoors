using System.Collections.Generic;
using System.IO;
using ModdingToolkit;
using UnityEngine;

namespace HelicopterDoors
{
    /// <summary>
    /// Host-owned door state: the registry, the pending states, the host's toggle rule and the ModChannel messages
    /// (1 Toggle client to host, 2 State host to clients, 3 Snapshot host to one client).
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

        private static ModChannel _channel;
        private const byte MsgToggle = 1, MsgState = 2, MsgSnapshot = 3;
        private const int SnapshotChunk = 190;

        internal static void Init(Plugin mod)
        {
            _channel = Net.Channel(mod);
            _channel.On(MsgToggle, OnToggleMessage);
            _channel.On(MsgState, m => { if (m.IsFromHost) ApplyState(m.Reader); });
            _channel.On(MsgSnapshot, m => { if (m.IsFromHost) ApplySnapshot(m.Reader); });
            _channel.PeerJoined += peer =>
            {
                if (!Net.IsAuthority) return;
                var closed = new List<uint>();
                foreach (var d in Registry.Values) if (d && d.Closed) closed.Add(d.Id);
                for (int i = 0; i < closed.Count; i += SnapshotChunk)
                {
                    var part = closed.GetRange(i, System.Math.Min(SnapshotChunk, closed.Count - i));
                    _channel.To(peer, MsgSnapshot, w => WriteSnapshot(w, part));
                }
            };
        }

        /// <summary>This machine is the authority, or the host has the mod.</summary>
        internal static bool HostReady => Net.IsAuthority || Net.HostHasMod(MyPluginInfo.PLUGIN_GUID);

        /// <summary>Ask for a toggle: runs here on the authority (offline, host), else a Toggle message to the host.</summary>
        internal static void RequestToggle(HeliDoor door, int source, ModPlayer player)
        {
            if (!door || player == null) return;
            if (Net.IsAuthority) { HostToggle(door, source, player.GameController as PlayerController); return; }
            if (_channel == null || !HostReady) return;
            uint id = door.Id, pid = player.NetworkId; byte src = (byte)source;
            _channel.ToHost(MsgToggle, w => { w.Write(id); w.Write(src); w.Write(pid); });
        }

        private static void OnToggleMessage(ModMessage m)
        {
            if (!Net.IsAuthority) return;
            uint id = m.Reader.ReadUInt32();
            int source = m.Reader.ReadByte();
            var p = m.ReadOwnPlayer();
            if (p == null) return;
            if (!Registry.TryGetValue(id, out var door) || !door || !door.Ready) return;
            if (source == 0)
            {
                var drv = door.Vehicle ? door.Vehicle.GetDriverPlayerController() : null;
                if (!drv || !ReferenceEquals(drv, p.GameController)) return;
            }
            else if (source == 1 || source == 2)
            {
                var pos = p.Position;
                if (pos == null) return;
                var spec = source == 1 ? door.Kind.Inside : door.Kind.Outside;
                var wall = door.BodyTransform.TransformPoint(spec.WallPoint);
                if (Vector3.Distance(pos.Value, wall) > 2.5f) return;
            }
            else return;
            HostToggle(door, source, p.GameController as PlayerController);
        }

        // ------------------------------------------------------------------ wire (also the self-test's seams)

        internal static void WriteState(BinaryWriter w, uint id, bool closed, bool animate, byte source, float t)
        {
            w.Write(id); w.Write(closed); w.Write(animate); w.Write(source);
            w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(t * 255f), 0, 255));
        }

        internal static void ApplyState(BinaryReader r)
        {
            uint id = r.ReadUInt32(); bool closed = r.ReadBoolean(), animate = r.ReadBoolean(); byte source = r.ReadByte(); float t = r.ReadByte() / 255f;
            if (Registry.TryGetValue(id, out var d) && d && d.Ready)
            {
                if (source == 3) d.SetMotion(closed, t);
                else
                {
                    d.SetClosed(closed, animate);
                    if (source == 1 || source == 2) d.PressButton(source);
                }
            }
            else Pending[id] = (closed, source == 3 ? t : (closed ? 1f : 0f));
        }

        internal static void WriteSnapshot(BinaryWriter w, IEnumerable<uint> closedIds)
        {
            var list = new List<uint>(closedIds);
            w.Write((ushort)list.Count);
            foreach (var id in list) w.Write(id);
        }

        internal static void ApplySnapshot(BinaryReader r)
        {
            int n = r.ReadUInt16();
            for (int i = 0; i < n; i++)
            {
                uint id = r.ReadUInt32();
                if (Registry.TryGetValue(id, out var d) && d && d.Ready) d.SetClosed(true, false);
                else Pending[id] = (true, 1f);
            }
        }

        /// <summary>Host: tell the clients the state of a door (source 3 carries the motion clock).</summary>
        internal static void SendState(uint id, bool closed, bool animate, byte source, float t)
        {
            if (_channel == null || !Net.IsAuthority) return;
            _channel.ToClients(MsgState, w => WriteState(w, id, closed, animate, source, t));
        }

        /// <summary>Host only, from WorldDynamicObject.onReplacement: the new copy carries the old one's motion on.</summary>
        internal static void OnReplacement(HeliDoor old, HawkNetworking.HawkNetworkObject repl)
        {
            if (!Net.IsAuthority || repl == null || !old) return;
            uint newId = repl.GetNetworkID();
            if (Registry.TryGetValue(newId, out var nd) && nd && nd.Ready) nd.SetMotion(old.Closed, old.T);
            else Pending[newId] = (old.Closed, old.T);
            if (LastToggle.TryGetValue(old.Id, out var stamp)) LastToggle[newId] = stamp;
            bool animate = !Mathf.Approximately(old.T, old.Closed ? 1f : 0f);
            SendState(newId, old.Closed, animate, 3, old.T);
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
            SendState(door.Id, door.Closed, true, (byte)source, 0f);
        }
    }
}
