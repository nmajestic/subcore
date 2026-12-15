namespace Subcore.Cli;

internal static class ExitCodes
{
    public const int Success = 0;

    /// <summary>
    /// Everything without a code of its own: failed tests, checks or installs, a missing folder, or a wrong
    /// command line. System.CommandLine returns 1 for that last one as well.
    /// </summary>
    public const int Failure = 1;

    public const int BuildFailed = 2;
    public const int LaunchFailed = 3;
    public const int LogErrors = 4;
}
