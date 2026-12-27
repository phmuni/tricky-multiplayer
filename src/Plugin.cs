using System;
using BepInEx;
using HarmonyLib;

namespace TrickyTowers5P
{
    [BepInPlugin(Guid, "Tricky Towers 5 Players", Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "trickytowers.fiveplayers";
        public const string Version = "1.0.0";

        private void Awake()
        {
            var harmony = new Harmony(Guid);
            try
            {
                harmony.PatchAll(typeof(Plugin).Assembly);
                Logger.LogInfo("5-player private matches enabled.");
            }
            catch (Exception e)
            {
                // A half-applied mod would desync matches, so fall back to the vanilla game.
                harmony.UnpatchSelf();
                Logger.LogError("Could not patch this game version, mod disabled: " + e);
            }
        }
    }
}
