namespace Basalt.Services.Modes;

public enum GameMode
{
    Normal,
    Practice,
    Hardcore,
    Dustless,
}

public static class GameModes
{
    public const int DamagePerHit = 1;

    public static IReadOnlyList<GameMode> All { get; } = Enum.GetValues<GameMode>();

    public static bool SavesScores(this GameMode mode) => mode switch
    {
        GameMode.Practice => false,
        _ => true
    };

    public static bool PlayerInvincible(this GameMode mode) => mode switch
    {
        GameMode.Practice => true,
        _ => false
    };

    public static bool FullStructureDamage(this GameMode mode) => mode switch
    {
        GameMode.Hardcore => true,
        _ => false
    };

    public static bool HidesDust(this GameMode mode) => mode switch
    {
        GameMode.Dustless => true,
        _ => false
    };

    public static string? RankCap(this GameMode mode) => mode switch
    {
        GameMode.Dustless => "A",
        _ => null
    };

    public static string Describe(this GameMode mode) => mode switch
    {
        GameMode.Practice => "Practice whilst invincible. Scores are not saved",
        GameMode.Hardcore => "Structures do their full damage. Just for fun, doesn't have any extra rewards",
        GameMode.Dustless => "Structures break without their dust. Decreases maximum possible rank to A",
        _ => "Play as normal. All structures do 1 damage",
    };
}
