using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Subcore.Core.Configuration;
using Subcore.Core.Launch;

namespace Subcore.Core.Link;

/// <summary>
/// Allocates and resolves short, user-only Unix domain socket paths for Subcore Link.
/// </summary>
public static class LinkSocketPaths
{
    /// <summary>Maximum socket path length in UTF-8 bytes (safely under Linux's 108-byte sun_path limit).</summary>
    public const int MaxUnixSocketPathBytes = 100;

    /// <summary>
    /// Allocates a unique, user-only (<c>0700</c> directory) Unix socket path for a test launch.
    /// Falls back to <c>/tmp/subcore-&lt;uid&gt;</c> if <paramref name="host"/>.<see cref="HostEnvironment.RuntimeDir"/>
    /// would produce a path exceeding <see cref="MaxUnixSocketPathBytes"/>.
    /// </summary>
    public static string CreateSocketPath(HostEnvironment host, string profileName)
    {
        ArgumentNullException.ThrowIfNull(host);
        ArgumentException.ThrowIfNullOrWhiteSpace(profileName);

        var fileName = $"link-{Guid.NewGuid().ToString("N")[..8]}.sock";
        var dir = Path.Combine(host.RuntimeDir, "subcore");
        var candidate = Path.Combine(dir, fileName);

        if (Encoding.UTF8.GetByteCount(candidate) > MaxUnixSocketPathBytes)
        {
            dir = Path.Combine("/tmp", $"subcore-{GetUidSuffix()}");
            candidate = Path.Combine(dir, fileName);
        }

        if (!Directory.Exists(dir))
            Directory.CreateDirectory(dir);

        if (OperatingSystem.IsLinux())
        {
            File.SetUnixFileMode(
                dir,
                UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        return candidate;
    }

    /// <summary>
    /// Resolves the active game's Unix socket path from <see cref="RuntimeSessionStore"/>,
    /// returning null when no game is running, the profile does not match, or the socket file is missing.
    /// </summary>
    public static string? ResolveActiveSocketPath(HostEnvironment host, string? profileName = null)
    {
        ArgumentNullException.ThrowIfNull(host);

        var active = new RuntimeSessionStore(host).ActiveGame();
        if (active is null)
            return null;

        if (profileName is not null && !string.Equals(active.Profile, profileName, StringComparison.Ordinal))
            return null;

        if (string.IsNullOrWhiteSpace(active.SocketPath) || !File.Exists(active.SocketPath))
            return null;

        return active.SocketPath;
    }

    private static string GetUidSuffix() =>
        OperatingSystem.IsLinux()
            ? geteuid().ToString(CultureInfo.InvariantCulture)
            : Environment.UserName;

    [DllImport("libc")]
    private static extern uint geteuid();
}
