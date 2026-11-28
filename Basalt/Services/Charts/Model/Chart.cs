using Basalt.Services.Charts.Files;

namespace Basalt.Services.Charts.Model;

// Loaded and validated chart, see ChartJson for json format
public record Chart(
    string Name,
    Lane Lane,
    IReadOnlyList<ActorSpec> Actors,
    IReadOnlyList<Phase> Phases,
    IReadOnlyList<ChartEvent> Events,
    double End)
{
    public const double DefaultEndPadding = 3.0;

    public ChartInfo Info { get; init; } = ChartInfo.None;
    public Rules Rules { get; init; } = Rules.Default;
    public StructureSounds Sounds { get; init; } = StructureSounds.Default;

    public ArenaSpec Arena { get; init; } = ArenaSpec.Default;
    public PlayerZone PlayerZone { get; init; } = PlayerZone.For(Lane.Default);


    public MusicSpec? Music { get; init; }
    public TempoMap? Tempo { get; init; }
    public string? Cover { get; init; } // PNG or JPG relative file path

    public ActorSpec DefaultActor => Actors[0];
    public IReadOnlyList<ActorPerformance> Performances { get; init; } = Array.Empty<ActorPerformance>();


    public LaneColours Colours { get; init; } = LaneColours.Default;
    public LaneColours ColoursIn(Phase? phase) => phase?.Colours.Over(Colours) ?? Colours;
    public IReadOnlyList<ShaderCue> Shaders { get; init; } = Array.Empty<ShaderCue>();


    internal static Chart From(ChartDto dto)
    {
        var lane = dto.ToLane();
        var tempo = dto.ToTempo();
        var defaultActorId = dto.ActorIds()[0];

        var events = ChartEvent.AllFrom(dto, tempo, defaultActorId);
        var lastEvent = events.Count == 0 ? 0 : events.Max(e => e.Time);
        var name = string.IsNullOrWhiteSpace(dto.Name) ? "Untitled" : dto.Name;

        return new Chart(name,
            lane,
            ActorSpec.AllFrom(dto, lane),
            Phase.AllFrom(dto, tempo),
            events,
            dto.End ?? (lastEvent + DefaultEndPadding))
        {
            Info = ChartInfo.From(dto),
            Arena = ArenaSpec.From(dto),
            Music = MusicSpec.From(dto),
            Cover = dto.Cover?.Trim(),
            PlayerZone = PlayerZone.From(dto, lane),
            Rules = Rules.From(dto),
            Sounds = StructureSounds.From(dto),
            Performances = ActorPerformance.AllFrom(dto, defaultActorId, tempo),
            Tempo = tempo,
            Shaders = ShaderCue.AllFrom(dto, tempo),
            Colours = LaneColours.From(dto),
        };
    }
}

public readonly record struct Spot(float X, float Z, float Facing = 0f);
