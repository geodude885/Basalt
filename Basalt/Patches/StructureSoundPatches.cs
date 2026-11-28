using Basalt.Battle;
using HarmonyLib;
using Il2CppRUMBLE.MoveSystem;

namespace Basalt.Patches;

public static class StructureSoundPatches
{
    internal static int Apply(HarmonyLib.Harmony harmony) => PatchGroup.Apply(harmony, typeof(StructureSoundPatches));

    [HarmonyPatch(typeof(Structure), nameof(Structure.UpdateConstantFX))]
    public static class ConstantSoundVolume
    {
        public static void Postfix(Structure __instance) => PatchGuard.Run(nameof(ConstantSoundVolume), () =>
        {
            if (StructureSoundVolumes.Current is not { } sounds) return;

            Scale(__instance.currentFrictionAudio?.AudioSource, sounds.Slide);
            Scale(__instance.currentWhooshAudio?.AudioSource, sounds.Flight);
        });

        private static void Scale(UnityEngine.AudioSource? source, float volume)
        {
            if (source != null && volume < 1f) source.volume *= volume;
        }
    }
}
