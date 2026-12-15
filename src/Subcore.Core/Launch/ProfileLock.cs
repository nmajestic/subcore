using System.Globalization;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace Subcore.Core.Launch;

/// <summary>
/// The right to use a <see cref="TestProfile"/>. The game shares the lock once it is started, so
/// disposing this, or Subcore exiting, does not free the profile until the game has ended too.
/// </summary>
public sealed class ProfileLock : IDisposable
{
    private readonly TestProfile _profile;
    private readonly SafeFileHandle _file;
    private int _disposed;

    internal ProfileLock(TestProfile profile, SafeFileHandle file)
    {
        (_profile, _file) = (profile, file);
        RandomAccess.SetLength(file, 0);
    }

    public static IReadOnlyList<string> BuildEffectiveArgs(TestProfile profile, IEnumerable<string> args)
    {
        ArgumentNullException.ThrowIfNull(profile);
        ArgumentNullException.ThrowIfNull(args);

        var effectiveArgs = args.ToList();
        if (!profile.Host.IsWindows)
            return effectiveArgs;

        if (!effectiveArgs.Any(arg => arg.StartsWith("-savedatafolder", StringComparison.OrdinalIgnoreCase)))
            effectiveArgs.Add($"-savedatafolder={profile.DataFolder}");

        if (!effectiveArgs.Any(arg => string.Equals(arg, "-logFile", StringComparison.OrdinalIgnoreCase)))
        {
            effectiveArgs.Add("-logFile");
            effectiveArgs.Add(profile.PlayerLog);
        }

        return effectiveArgs;
    }

    public int Start(
        string file, IEnumerable<string> args, string workingDir, IReadOnlyDictionary<string, string>? environment = null)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        if (_profile.Host.IsWindows)
        {
            var logDir = Path.GetDirectoryName(_profile.PlayerLog);
            if (!string.IsNullOrEmpty(logDir))
                Directory.CreateDirectory(logDir);
        }

        var effectiveArgs = BuildEffectiveArgs(_profile, args);
        var variables = new Dictionary<string, string>(environment ?? new Dictionary<string, string>())
        {
            ["XDG_CONFIG_HOME"] = _profile.Root,
        };
        var pid = DetachedProcess.Start(file, effectiveArgs, workingDir, variables, _file);
        RandomAccess.Write(_file, Encoding.ASCII.GetBytes(pid.ToString(CultureInfo.InvariantCulture)), 0);
        return pid;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 0)
            _file.Dispose();
    }

    internal static int? ReadPid(SafeFileHandle file)
    {
        var buffer = new byte[16];
        var length = RandomAccess.Read(file, buffer, 0);
        return int.TryParse(buffer.AsSpan(0, length), CultureInfo.InvariantCulture, out var pid) ? pid : null;
    }
}
