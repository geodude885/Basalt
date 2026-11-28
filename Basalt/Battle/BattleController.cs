using System.Collections;
using Basalt.Actors;
using Basalt.Arenas;
using Basalt.BattlePresentation;
using Basalt.BattlePresentation.Shaders;
using Basalt.Services;
using Basalt.Services.Charts;
using Basalt.Services.Charts.Files;
using Basalt.Services.Charts.Model;
using Basalt.Services.Clips;
using Basalt.Services.Modes;
using Basalt.Services.Scoring;
using MelonLoader;
using UnityEngine;

namespace Basalt.Battle;

public enum BattleState
{
    LoadingArena,
    SpawningActors,
    Countdown,
    Running,
    Finished,
}

public enum BattleMode
{
    Play,
    Record,
    Review,
}

internal class BattleController(ActorsRegistry actors, JsonFileRepository<BestScore> scores, GameAssets assets, Settings settings)
{
    public BattleRun? Run { get; private set; }

    // In the Ring or Pit via a chart, not matchmaking
    public bool InChartArena { get; private set; }
    public bool CanPickChartsHere { get => ArenaKind.Gym.IsLoaded() || (InChartArena && !field); private set; }
    public BattleVisualEvents Visuals { get; } = new(ReShade.CreateIfLoaded());
    public MusicController Music { get; } = new();

    private readonly Arena _arena = new(assets);
    private readonly ProjectileManager _projectiles = new(actors);

    internal BattleInfoBoard Board { get; } = new(assets);
    private readonly MoveLock _moves = new();
    private readonly StructureSweeper _sweeper = new();
    private readonly BattlePlayer _player = new();
    private readonly StructureSoundVolumes _sounds = new();

    public event Action<BattleResult>? Finished;

    private const float ArenaSettleSeconds = 1.5f;
    private const float ActorSpawnTimeoutSeconds = 15f;
    private const float PhaseBannerSeconds = 2f;
    private const float CountdownSeconds = 3f;
    private const float PhaseColourFadeSeconds = 1f;
    private const float ActorSettleSeconds = 0.1f;
    private const float MusicDecodeTimeoutSeconds = 90f;


    // Seconds into the chart (can be negative before chart starts)
    public double ChartTime => Run is { State: BattleState.Running or BattleState.Finished } run
        ? Music.Clock ?? (Time.time - run.StartedAt)
        : -1;

    public Vector3 ToLane(Vector3 world) => (Run?.Frame ?? default).ToLocal(world);

    public void Start(BattleRequest request)
    {
        if (Maps.IsCurrentlyOnline)
        {
            Logger.Info("[Battle.NotStarted] not in a park or match - charts play in the Gym");
            return;
        }

        Stop("a new battle was started");
        if (BattlePlayer.Player?.Controller == null)
        {
            Logger.Warning("[Battle.NotStarted] no local player yet");
            return;
        }

        var chart = request.Chart;
        ClipLibrary? chartClips = null;
        var clipFolder = request.AssetFolder == null ? null : Path.Combine(request.AssetFolder, ChartPackage.ClipsFolder);
        if (clipFolder != null && Directory.Exists(clipFolder))
        {
            chartClips = new ClipLibrary(clipFolder);
            chartClips.Reload();
            foreach (var error in chartClips.Errors) Logger.Warning($"[Battle.BadClip] {error}");
        }

        Music.Clear();
        if (chart.Music != null)
        {
            var song = request.AssetFolder == null ? null : ChartFiles.EnsureInsideFolder(request.AssetFolder, chart.Music.File);
            if (song == null) Logger.Warning($"[Music.Missing] {chart.Name}: no folder to find {chart.Music.File} in - playing without music");
            else Music.Load(song);
        }

        var arena = request.Chart.Arena.Map;
        Logger.Info($"[Battle] {chart.Name} in the {arena}{(chart.Music != null ? $" to {chart.Music.File}" : "")}: {chart.Actors.Count} actor(s), {chart.Events.Count} events, {chart.End:0.#}s");

        Run = new BattleRun(request, chartClips);
        if (arena.IsLoaded())
        {
            InChartArena = arena != ArenaKind.Gym;
            SetupArena();
        }
        else
        {
            arena.Load();
        }
    }

    public void Stop(string reason)
    {
        if (Run == null) return;

        Logger.Info($"[Battle.Stopped] {reason}");
        _player.RestoreInvincibility();
        if (Run.State == BattleState.Running && Run.Request.Mode != BattleMode.Record) BattlePlayer.ResetHealth();
        Visuals.End();
        _sounds.Restore();
        actors.DespawnAll();
        _projectiles.Clear();
        _arena.Destroy();
        Board.Hide();
        Music.Clear();
        _moves.AllowMoves();
        _moves.Reset();
        Run = null;
    }

    public void ReturnToGym()
    {
        Stop("returning to the Gym");
        CanPickChartsHere = true;
        Maps.Load(ArenaKind.Gym);
    }

    public void OnSceneLoaded(string scene)
    {
        // Everything built in the old scene went with it, your player too.
        Visuals.End();
        _sounds.Restore();
        _moves.Forget();
        _projectiles.Forget();
        _arena.Forget();
        Board.Forget();
        InChartArena = false;
        CanPickChartsHere = false;
        if (Run == null) return;

        if (Run.State == BattleState.LoadingArena && string.Equals(scene, Run.Request.Chart.Arena.Map.Scene(), StringComparison.Ordinal))
        {
            InChartArena = Run.Request.Chart.Arena.Map != ArenaKind.Gym;
            MelonCoroutines.Start(PrepareAfterSettling(Run));
            return;
        }

        Logger.Info($"[Battle.Abandoned] left for {scene} mid-battle");
        Run = null;
    }

    public void Update()
    {
        Board.Update();
        if (Run is not { } run) return;

        switch (run.State)
        {
            case BattleState.SpawningActors:
                if (actors.Actors.All(a => a.Ready) || Time.time >= run.SpawnDeadline) BeginCountdown();
                break;

            case BattleState.Countdown:
                KeepLane();
                Visuals.ApplyOpeningLooks(run.Request.Chart);
                var left = run.CountdownEnds - Time.time;
                if (left > 0f) Board.Show($"{run.Request.Chart.Name}\n{Mathf.CeilToInt(left)}");
                else if (Music.Loading && Time.time < run.MusicDeadline) Board.Show($"{run.Request.Chart.Name}\nloading music {Music.Progress * 100:0}%");
                else BeginRunning();
                break;

            case BattleState.Running:
                KeepLane();
                _projectiles.Update();
                if (run.Request.Mode != BattleMode.Record) _player.KeepVulnerable();
                Visuals.Update(run.Request.Chart, ChartTime);
                _sweeper.Update(run.Request.Chart.Rules, run.Lane);
                foreach (var command in run.Runner!.Advance(Math.Max(0, ChartTime)))
                {
                    RunBattle(command);
                    if (Run?.State != BattleState.Running) break;
                }

                break;

            case BattleState.Finished:
                KeepLane();
                _projectiles.Update();
                break;
        }
    }

    public int? PlayerDamageCap =>
        Run is { State: BattleState.Running } run && run.Request.Mode != BattleMode.Record && !run.Request.GameMode.FullStructureDamage()
            ? GameModes.DamagePerHit
            : null;

    public bool HideDust => Run is { State: BattleState.Running } run && run.Request.GameMode.HidesDust();

    public void OnPlayerDamaged(int amount, int healthNow)
    {
        if (Run is not { State: BattleState.Running } run || run.Request.Mode == BattleMode.Record) return;

        run.Score.PlayerDamaged(amount);
        Logger.Debug($"[Battle.YouWereHit] -{amount}, {healthNow} left");
        Visuals.FireEvent("hit", BattlePlayer.Head, Mathf.Clamp01(amount / 5f), 0.6f);

        if (run.Request.GameMode.PlayerInvincible()) BattlePlayer.ResetHealth();
        else if (healthNow <= 0) FinishBattle(survived: false, ChartTime);
    }

    public void OnActorDamaged(int amount)
    {
        if (Run is not { State: BattleState.Running } run) return;
        run.Score.ActorDamaged(amount, run.Phase.ScoreMultiplier);
    }

    private IEnumerator PrepareAfterSettling(BattleRun run)
    {
        yield return new WaitForSeconds(ArenaSettleSeconds);
        if (run == Run && run.State == BattleState.LoadingArena) SetupArena();
    }

    private void SetupArena()
    {
        try
        {
            var request = Run!.Request;
            var chart = request.Chart;
            var frame = request.Lane ?? chart.Arena.CreateLaneAnchor();
            if (frame == null)
            {
                Stop("no lane could be laid out");
                return;
            }

            Run.Frame = frame.Value;
            Visuals.SetStage(Run.Frame);
            StructureSweeper.ClearAll();
            var performer = request.Performer;

            if (request.Mode == BattleMode.Record)
            {
                _player.Place(World(performer.At.X, 0f, performer.At.Z), Quaternion.Euler(0f, Run.Frame.ActorYaw(performer.At.Facing), 0f));
            }
            else
            {
                _player.Place(Run.Frame.Position.ToUnity(), Quaternion.LookRotation(Run.Frame.Forward.ToUnity()));
            }

            var everShowsWalls = chart.Colours.ShowsWalls || chart.Phases.Any(p => p.Colours?.ShowsWalls == true);

            _arena.Create(Run.Frame, chart.Lane, showBackstop: true, walls: true, zone: request.Mode == BattleMode.Record ? null : chart.PlayerZone,
                colours: chart.ColoursIn(chart.Phases.LastOrDefault(p => p.Time <= 0)), panes: everShowsWalls);

            if (request.Mode == BattleMode.Record)
            {
                Board.SetPosition(World(performer.At.X, 2.6f, Math.Max(0f, performer.At.Z - 3f)), World(performer.At.X, 0f, performer.At.Z));
                Board.Show($"Recording {performer.Name}");
            }
            else
            {
                Board.SetPosition(World(0f, 2.6f, Math.Min(3f, chart.Lane.Length / 2f)), Run.Frame.Position.ToUnity());
                Board.Show($"{chart.Name}\n{(request.Mode == BattleMode.Review ? "clip review" : "get ready")}");
            }

            // Recording, the others are there as guides: everyone but the actor you take the place of.
            foreach (var spec in chart.Actors.Where(a => request.Mode != BattleMode.Record || a.Id != performer.Id))
            {
                var actor = new Actor(spec.Id, spec.Name, spec.Look, spec.Shiftstones) { SelfKnockbackMultiplier = 0f, Measurement = spec.Measurement };
                var spot = World(spec.At.X, 0f, spec.At.Z);
                var yaw = Run.Frame.ActorYaw(spec.At.Facing);

                var run = Run;
                actor.OnReady += ready => MelonCoroutines.Start(PlaceWhenSettled(ready, spot, yaw, run));
                actors.Spawn(actor, spot, Quaternion.Euler(0f, yaw, 0f));
            }

            Run.SpawnDeadline = Time.time + ActorSpawnTimeoutSeconds;
            Run.State = BattleState.SpawningActors;
        }
        catch (Exception e)
        {
            Logger.Error($"[Battle.PrepareFailed] {e}");
            Stop("preparing failed");
        }
    }

    private IEnumerator PlaceWhenSettled(Actor actor, Vector3 spot, float yaw, BattleRun run)
    {
        yield return new WaitForSecondsRealtime(ActorSettleSeconds);
        if (run == Run && actor.Ready && run.State is BattleState.SpawningActors or BattleState.Countdown) actor.Body.Footing.Place(spot, yaw);
    }

    private void KeepLane()
    {
        if (Run is null) return;
        _arena.Visuals.Tick();
        _arena.Colliders.LetStructuresThrough();
        _player.KeepInLane(Run.Frame, Run.Request.Chart, zoned: Run.Request.Mode != BattleMode.Record);
    }

    private void BeginCountdown()
    {
        if (Run is null) return;
        var ready = actors.Actors.Count(a => a.Ready);
        if (ready < actors.Actors.Count) Logger.Warning($"[Battle.ActorsLate] {actors.Actors.Count - ready} of {actors.Actors.Count} actor(s) not ready after {ActorSpawnTimeoutSeconds}s - starting anyway");

        Run.CountdownEnds = Time.time + CountdownSeconds;
        Run.MusicDeadline = Run.CountdownEnds + MusicDecodeTimeoutSeconds;
        _arena.Colliders.LetActorsThrough(actors.Actors.Where(a => a.Ready).SelectMany(a => a.Body!.Collisions.All));
        _moves.DisableMoves();
        Visuals.PreloadChartPacks(Run.Request.Chart);
        Run.State = BattleState.Countdown;
    }

    private void BeginRunning()
    {
        if (Run is null) return;
        var request = Run.Request;
        var chart = Run.Request.Chart;

        Run.Runner = new ChartRunner(request.Mode == BattleMode.Record
            ? chart with
            {
                Events = request.Mode == BattleMode.Record && request.Mime ? chart.Events.OfType<ProjectileEvent>().ToArray() : [],
                Performances = chart.Performances
                    .Where(t => t.ActorId != request.Performer.Id)
                    .Select(t => t with { Clips = t.Clips.Select(c => c with { Mime = true }).ToList() })
                    .ToList(),
                End = double.MaxValue,
            }
            : chart);

        _sounds.Apply(chart.Sounds);
        _projectiles.UseSounds(chart.Sounds);

        Run.StartedAt = Time.time;

        if (Music.Loading) Logger.Warning($"[Music.Late] still loading after {MusicDecodeTimeoutSeconds}s - playing without music");
        if (chart.Music != null) Music.Play(chart.Music.Offset, chart.Music.Volume);
        Board.Show("GO", 1f);
        foreach (var actor in actors.Actors) actor.FullHeal();
        _sweeper.Reset();
        Visuals.Reset();

        if (request.Mode != BattleMode.Record)
        {
            BattlePlayer.ResetHealth();
            _player.KeepVulnerable();
        }

        if (request.Mode != BattleMode.Record || !request.Mime) _moves.AllowMoves(request.Mode == BattleMode.Record ? SpawnRule.All : chart.Rules.PlayerSpawns);
        Run.State = BattleState.Running;
    }

    private void RunBattle(ChartCommand command)
    {
        if (Run is null) return;
        try
        {
            switch (command)
            {
                case EnterPhase enter:
                    Run.Phase = enter.Phase;
                    if (enter.Time > 0 && settings.ShowPhaseBanners.Value)
                        Board.Show($"{enter.Phase.Name}{(enter.Phase.ScoreMultiplier != 1 ? $"\nx{enter.Phase.ScoreMultiplier:0.#} damage" : "")}", PhaseBannerSeconds);
                    Logger.Debug($"[Battle.Phase] {enter.Phase.Name} at {enter.Time:0.0}s");
                    if (enter.Time > 0) Visuals.FireEvent("phase", World(0f, 0f, 0f), 1f, 1.5f);
                    _arena.Visuals.Recolour(Run.Request.Chart.ColoursIn(enter.Phase), enter.Time > 0 ? PhaseColourFadeSeconds : 0f);
                    break;

                case PlaceActor place:
                    if (Run.Request.Mode == BattleMode.Record && place.ActorId == Run.Request.Performer.Id) break;

                    // A clip holds its actor to the recorded path, so a move elsewhere would be dragged back.
                    var placed = ActorById(place.ActorId)?.Body;
                    if (placed is { Clips.Playing: true }) Logger.Info($"[Battle.PlaceDuringClip] {place.ActorId} is playing a clip at {place.Time:0.0}s - its \"at\" is skipped");
                    else placed?.Footing.Place(World(place.At.X, 0f, place.At.Z), Run.Frame.ActorYaw(place.At.Facing));
                    break;

                case SpawnProjectile spawn:
                    _projectiles.SpawnStructure(spawn.Id, spawn.Projectile, Run.Frame);
                    Visuals.FireEvent("spawn", World(spawn.Projectile.From.X, spawn.Projectile.From.Y, spawn.Projectile.From.Z), 1f, (float)Math.Max(0.2, spawn.Projectile.Telegraph));
                    break;

                case LaunchProjectile launch:
                    _projectiles.LaunchStructure(launch.Id, launch.Projectile, AimPoint(launch.Projectile.To));
                    Visuals.FireEvent("launch", World(launch.Projectile.From.X, launch.Projectile.From.Y, launch.Projectile.From.Z), 1f, 0.5f);
                    Run.Score.ProjectileLaunched();
                    break;

                case RunMove move:
                    ActorById(move.ActorId)?.RunMove(move.Move);
                    break;

                case PlayClip play:
                    var clip = Run.FindClip(play.Clip);
                    if (clip == null) Logger.Warning($"[Battle.NoClip] no clip called \"{play.Clip}\" in the chart's clips");
                    else ActorById(play.ActorId)?.Body?.Clips.Play(clip, play.From, play.To, Run.Frame, () => ChartTime, play.Mime);
                    break;

                case EndChart end:
                    FinishBattle(survived: true, end.Time);
                    break;
            }
        }
        catch (Exception e)
        {
            Logger.Error($"[Battle.CommandFailed] {command}: {e}");
        }
    }

    private Vector3 AimPoint(Aim aim)
    {
        if (!aim.AtPlayer) return World(aim.X, aim.Y, 0f);

        var offset = World(aim.X, aim.Y, 0f) - World(0f, 0f, 0f);

        var player = Run?.Request.Mode == BattleMode.Record && (Run?.Request.Mime ?? false)
            ? World(0f, 1.3f, 0f)
            : BattlePlayer.Player?.Controller is { } playerController
                ? PlayerRig.From(playerController).Head.position + (Vector3.down * 0.25f)
                : World(0f, 1.3f, 0f);
        return player + offset;
    }

    private void FinishBattle(bool survived, double seconds)
    {
        if (Run is not { State: BattleState.Running } run) return;

        var result = run.Score.Finish(survived, seconds, run.Request.Chart.End);
        result = result with { Rank = ScoreKeeper.CapRank(result.Rank, run.Request.GameMode.RankCap()) };
        run.State = BattleState.Finished;
        Music.FadeOut();
        _moves.Reset();
        _player.RestoreInvincibility();
        if (run.Request.Mode != BattleMode.Record) BattlePlayer.ResetHealth();
        Visuals.FireEvent(survived ? "survived" : "defeated", BattlePlayer.Head, 1f, 2f);
        Visuals.End();
        _sounds.Restore();

        var scoreKey = run.Request.GameMode.SavesScores() ? run.Request.ScoreKey : null;
        var previousBest = scoreKey == null ? null : scores.Get(scoreKey);
        var isNewBest = scoreKey != null && (previousBest == null || previousBest.IsBeatenBy(result));
        try
        {
            if (isNewBest) scores.Set(scoreKey!, BestScore.From(result, DateTime.Now));
        }
        catch (IOException e)
        {
            Logger.Error($"[Scores.SaveFailed] {e.Message}");
        }

        Board.ShowResult(result, isNewBest ? null : previousBest, isNewBest, run.Request.GameMode);

        Logger.Info(
            $"[Battle] {result.Chart} ({run.Request.GameMode}): {(result.Survived ? "survived" : "defeated")} - rank {result.Rank}, score {result.Score}; " +
            $"damage taken {result.DamageTaken} in {result.HitsTaken} hits, boss damage {result.ActorDamage:0.#}, " +
            $"{result.ProjectilesLaunched} projectiles in {result.Seconds:0.0}s");

        foreach (var actor in actors.Actors)
        {
            if (!actor.Ready) continue;

            actor.Body.Clips.End();
            actor.Body.Footing.AllowFreePlacement();
        }

        Finished?.Invoke(result);
    }

    private Actor? ActorById(string id)
    {
        var actor = actors.Actors.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.Ordinal));
        if (actor is { Ready: true }) return actor;

        Logger.Warning($"[Battle.NoActor] \"{id}\" is not in play");
        return null;
    }

    private Vector3 World(float x, float y, float z) => Run!.Frame.ToWorld(x, y, z);
}
