using System;
using System.Runtime.CompilerServices;
using BepInEx;
using HarmonyLib;
using ModdingToolkit;
using UnityEngine;

[assembly: InternalsVisibleTo("HelicopterDoorsSelfTest")]

namespace HelicopterDoors
{
    /// <summary>
    /// Close the side doors of the cargo and rescue helicopters. The doors are baked into each helicopter's Body mesh in the open
    /// position, so the mod reads the mesh back from the GPU, splits the door off and slides it shut. Keeps cargo and patients in.
    /// </summary>
    [BepInPlugin(MyPluginInfo.PLUGIN_GUID, MyPluginInfo.PLUGIN_NAME, MyPluginInfo.PLUGIN_VERSION)]
    [BepInDependency("cwan.moddingtoolkit", "0.4.5")]
    // Everyone needs it: the host's door collider also stops players who don't have the mod, at a doorway that looks open to them.
    [ModNetwork(NetworkSide.Everyone)]
    [TestedGameVersions("1.1.0.0", "1.2.0.0")]
    public class Plugin : ToolkitMod
    {
        internal static Plugin Instance { get; private set; }

        /// <summary>True once startup finished and the mod is running on this game version.</summary>
        internal static bool On { get; set; }

        protected override bool AutoPatch => false;

        internal BepInEx.Logging.ManualLogSource LogSource => Log;

        private void Awake() => Instance = this;

        protected override void OnModLoaded()
        {
            if (!Readback.Supported())
            {
                LogSource.LogWarning($"Helicopter Doors is off: this game version runs Unity {Application.unityVersion}, which can't read the helicopter meshes. It needs game 1.1 or later. Helicopter doors stay open.");
                return;
            }
            Startup.Run(this);
        }
    }

    /// <summary>Everything that names a game type or a 2021.2 API, kept out of <see cref="Plugin"/> so the plugin loads on old builds.</summary>
    internal static class Startup
    {
        internal static AccessTools.FieldRef<PlayerVehicleCustomize, Renderer[]> RenderersRef;
        internal static AccessTools.FieldRef<EasyPlayerGrab, Transform> EasyGrabOverrideRef;

        [MethodImpl(MethodImplOptions.NoInlining)]
        internal static void Run(Plugin mod)
        {
            var log = mod.LogSource;
            var group = ModPatches.Group(mod, "helicopters", g =>
                g.Harmony.Patch(g.Method(typeof(PlayerHelicopter), "NetworkStart", typeof(HawkNetworking.HawkNetworkObject)),
                    postfix: new HarmonyMethod(typeof(Patches), nameof(Patches.NetworkStartPostfix))));
            if (!group.Active) { log.LogWarning("Helicopter Doors is off: " + group.Error); return; }

            Sync.Init(mod);

            try { RenderersRef = AccessTools.FieldRefAccess<PlayerVehicleCustomize, Renderer[]>("renderers"); }
            catch (Exception e) { log.LogWarning($"colour changes won't reach the door; it matches the helicopter at spawn ({e.GetType().Name}: {e.Message})"); }
            try { EasyGrabOverrideRef = AccessTools.FieldRefAccess<EasyPlayerGrab, Transform>("overrideEasyGrabTransform"); }
            catch (Exception e) { log.LogWarning($"EasyPlayerGrab's override can't be read; the button copies lose that component ({e.GetType().Name}: {e.Message})"); }

            DoorButton.LoadArt(mod);

            if (!ModInteract.Available)
            {
                log.LogWarning("Helicopter Doors: F on the door buttons is off on this game version; grab and the pilot key still work.");
                Sync.FOn = false;
            }
            ModWorld.Unloading += _ => { Sync.Clear(); DoorMeshes.Purge(); };
            Net.SessionChanged += Sync.ClearPending;

            log.LogInfo($"Helicopter Doors is on (game {GameInfo.Version}, {(GameInfo.IsEos ? "Wobbly Life_EOS.exe" : "Wobbly Life.exe")})."
                + (GameInfo.IsEos ? " The Crossplay exe isn't tested; the release is tested on Steam." : ""));
            Plugin.On = true;
        }
    }
}
