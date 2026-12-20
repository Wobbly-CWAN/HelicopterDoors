using HawkNetworking;
using ModdingToolkit;

namespace HelicopterDoors
{
    internal static class Patches
    {
        /// <summary>After the helicopter's NetworkStart: attach the door. The real setup runs next frame (HeliDoor.Start).</summary>
        public static void NetworkStartPostfix(PlayerHelicopter __instance)
        {
            if (!Plugin.On) return;
            ModSafe.Run(Plugin.Instance, "attach", () => HeliDoor.Attach(__instance));
        }
    }
}
