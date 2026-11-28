using Basalt.Battle;
using HarmonyLib;
using Il2CppRUMBLE.MoveSystem;

namespace Basalt.Patches;

public static class StructureBreakPatches
{
    private static BattleController _battle = null!;

    internal static int Apply(HarmonyLib.Harmony harmony, BattleController battle)
    {
        _battle = battle;
        return PatchGroup.Apply(harmony, typeof(StructureBreakPatches));
    }

    [HarmonyPatch(typeof(Structure), nameof(Structure.Kill))]
    public static class NoBreakDust
    {
        public static void Prefix(ref bool playVFX)
        {
            if (!playVFX) return;

            var hide = false;
            PatchGuard.Run(nameof(NoBreakDust), () => hide = _battle.HideDust);
            if (hide) playVFX = false;
        }
    }
}
