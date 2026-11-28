namespace Basalt.Services.Charts.Model;

public record StructureSounds(float Spawn = 1f, float Slide = 1f, float Flight = 1f, float Grounded = 1f)
{
    public static StructureSounds Default { get; } = new();

    public bool IsDefault => this == Default;

    internal static StructureSounds From(ChartDto dto) => dto.Sounds is not { } sounds
        ? Default
        : new StructureSounds(sounds.Spawn ?? 1f, sounds.Slide ?? 1f, sounds.Flight ?? 1f, sounds.Grounded ?? 1f);
}
