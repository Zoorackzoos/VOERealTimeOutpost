using System;
using HarmonyLib;
using Verse;

namespace VOERealTimeOutpost
{
    [StaticConstructorOnStartup]
    public static class SubColonyStartup
    {
        static SubColonyStartup()
        {
            try
            {
                var harmony = new Harmony("com.voerealtimeoutpost.patch");
                harmony.PatchAll();
                Log.Message("[VOERealTimeOutpost] Patches applied successfully.");
            }
            catch (Exception ex)
            {
                Log.Error("[VOERealTimeOutpost] Exception during Harmony patching: " + ex);
            }
        }
    }

    public class SubColonyMod : Mod
    {
        public SubColonyMod(ModContentPack content) : base(content)
        {
            Log.Message("[VOERealTimeOutpost] Mod loaded: " + content.Name);
        }
    }
}
