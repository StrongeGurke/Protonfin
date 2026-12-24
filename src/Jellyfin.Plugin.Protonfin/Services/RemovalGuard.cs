namespace Jellyfin.Plugin.Protonfin.Services;

/// <summary>A broken or partial answer from Proton Drive must not empty the library in one go.</summary>
public static class RemovalGuard
{
    public const int Minimum = 20;
    public const double Share = 0.3;

    public static readonly TimeSpan Wait = TimeSpan.FromHours(6);

    /// <summary>True when so much is missing that it should be confirmed by time or by hand first.</summary>
    public static bool IsLarge(int gone, int known) => gone > Minimum && gone > known * Share;
}

/// <summary>What is remembered between two updates of a folder.</summary>
public sealed class RemovalState
{
    public DateTimeOffset? HeldSince { get; set; }

    public string? Settings { get; set; }
}
