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

    internal ProfileLock(TestProfile profile, SafeFileHandle file)
    {
        (_profile, _file) = (profile, file);
        RandomAccess.SetLength(file, 0);
    }

    /// <summary>
    /// Starts the game in this profile, detached from Subcore and in its own process group. Returns
    /// the process id, which is also the id of the group. Dispose the lock afterwards, and
    /// <see cref="TestProfile.InUse"/> tells when the game has ended.
    /// </summary>
    /// <param name="environment">Extra variables. <c>XDG_CONFIG_HOME</c> is always set to the profile.</param>
    public int Start(
        string file, IEnumerable<string> args, string workingDir, IReadOnlyDictionary<string, string>? environment = null)
    {
        var variables = new Dictionary<string, string>(environment ?? new Dictionary<string, string>())
        {
            ["XDG_CONFIG_HOME"] = _profile.Root,
        };
        var pid = DetachedProcess.Start(file, args, workingDir, variables, _file);
        RandomAccess.Write(_file, Encoding.ASCII.GetBytes(pid.ToString(CultureInfo.InvariantCulture)), 0);
        return pid;
    }

    public void Dispose() => _file.Dispose();

    /// <summary>The process id that <see cref="Start"/> wrote, or null when no game was started yet.</summary>
    internal static int? ReadPid(SafeFileHandle file)
    {
        var buffer = new byte[16];
        var length = RandomAccess.Read(file, buffer, 0);
        return int.TryParse(buffer.AsSpan(0, length), CultureInfo.InvariantCulture, out var pid) ? pid : null;
    }
}
