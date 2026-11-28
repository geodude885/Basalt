using Basalt.Services.Charts.Model;
using Il2CppRUMBLE.Audio;
using Il2CppRUMBLE.MoveSystem;
using UnityEngine;

namespace Basalt.Battle;

internal class StructureSoundVolumes
{
    private readonly Dictionary<IntPtr, (AudioCall Call, float Volume, Vector2 Random)> _original = [];
    public static StructureSounds? Current { get; private set; }

    public void Apply(StructureSounds sounds)
    {
        Restore();
        if (sounds.IsDefault) return;

        Current = sounds;
        try
        {
            foreach (var structure in Resources.FindObjectsOfTypeAll<Structure>())
            {
                if (structure == null) continue;

                Scale(structure.onBecameGroundedAudio, sounds.Grounded);
                Scale(structure.onBecameFreeAudio, sounds.Grounded);
            }
        }
        catch (Exception e)
        {
            Logger.Error($"[Sounds.Failed] {e.Message}");
            Restore();
        }
    }

    public void Restore()
    {
        Current = null;
        if (_original.Count == 0) return;

        foreach ((var call, var volume, var random) in _original.Values)
        {
            try
            {
                if (call == null || call.GeneralSettings is not { } settings) continue;

                settings.Volume = volume;
                settings.MinMaxRandomVolume = random;
                call.GeneralSettings = settings;
            }
            catch (Exception e)
            {
                Logger.Error($"[Sounds.RestoreFailed] {e.Message}");
            }
        }

        Logger.Debug($"[Sounds.Restored] {_original.Count} structure sound(s)");
        _original.Clear();
    }

    private void Scale(AudioCall? call, float volume)
    {
        // A call shared by two kinds of sound keeps the first scaling.
        if (call == null || volume >= 1f || _original.ContainsKey(call.Pointer) || call.GeneralSettings is not { } settings) return;

        _original[call.Pointer] = (call, settings.Volume, settings.MinMaxRandomVolume);
        settings.Volume *= volume;
        settings.MinMaxRandomVolume *= volume;
        call.GeneralSettings = settings;
    }
}
