namespace Subcore.Cli;

/// <summary>What a command's exit code means. The README lists them too.</summary>
internal static class ExitCodes
{
    public const int Success = 0;

    /// <summary>
    /// Everything without a code of its own: failed tests, checks or installs, a missing folder, or a wrong
    /// command line. System.CommandLine returns 1 for that last one as well.
    /// </summary>
    public const int Failure = 1;

    /// <summary>The mod does not build.</summary>
    public const int BuildFailed = 2;

    /// <summary>The game did not start, did not finish loading, or crashed while <c>launch --wait</c> watched it.</summary>
    public const int LaunchFailed = 3;

    /// <summary>The log of a test game has errors of the mod under test, or the game crashed or failed to load the mods.</summary>
    public const int LogErrors = 4;
}
