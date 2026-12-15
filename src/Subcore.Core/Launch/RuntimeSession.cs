using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using Subcore.Core.Configuration;

namespace Subcore.Core.Launch;

public static class OperationStates
{
    public const string Building = "building";
    public const string Testing = "testing";
    public const string Deploying = "deploying";
    public const string Loading = "loading";
    public const string Indexing = "indexing";
    public const string Ready = "ready";
    public const string Failed = "failed";

    public static bool IsTerminal(string state) => state is Ready or Failed;
}

public sealed record ActiveGameSession(
    int Pid,
    string Profile,
    string Mod,
    string? ModRoot,
    string SavedataPath,
    string LogPath,
    string? SocketPath,
    DateTimeOffset StartedAt);

public sealed record OperationRecord(
    string Id,
    string Kind,
    string State,
    string Summary,
    string Mod,
    string? Profile,
    int OwnerPid,
    int? GamePid,
    DateTimeOffset StartedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? FinishedAt,
    string? Error,
    string? Hint,
    JsonElement? Result,
    string? ModRoot = null,
    string? ModsDir = null);

public sealed class RuntimeSessionState
{
    public ActiveGameSession? ActiveGame { get; set; }

    public List<OperationRecord> Operations { get; set; } = [];
}

/// <summary>
/// Shared, <c>flock</c>-locked runtime session state in <c>$XDG_RUNTIME_DIR/subcore/session.json</c>.
/// </summary>
public sealed class RuntimeSessionStore
{
    private const int MaxFinishedOperations = 20;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true,
    };

    private static readonly ConcurrentDictionary<string, Lock> ProcessLocks =
        new(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

    private readonly HostEnvironment _host;
    private readonly string _dir;
    private readonly Lock _processLock;

    public RuntimeSessionStore(HostEnvironment host)
    {
        _host = host;
        _dir = host.SubcoreRuntimeDir;
        SessionPath = Path.Combine(_dir, "session.json");
        LockPath = Path.Combine(_dir, "session.lock");
        _processLock = ProcessLocks.GetOrAdd(Path.GetFullPath(LockPath), static _ => new Lock());
    }

    public string SessionPath { get; }

    public string LockPath { get; }

    public RuntimeSessionState Read()
    {
        lock (_processLock)
        {
            EnsureDirectory();
            using var _ = FileLock.WaitForFile(LockPath);
            var state = LoadUnlocked();
            if (Reconcile(state))
                SaveUnlocked(state);
            return state;
        }
    }

    public T Update<T>(Func<RuntimeSessionState, T> mutate)
    {
        lock (_processLock)
        {
            EnsureDirectory();
            using var _ = FileLock.WaitForFile(LockPath);
            var state = LoadUnlocked();
            Reconcile(state);
            var result = mutate(state);
            TrimFinishedOperations(state);
            SaveUnlocked(state);
            return result;
        }
    }

    public void Update(Action<RuntimeSessionState> mutate) =>
        Update(state =>
        {
            mutate(state);
            return true;
        });

    public void RecordGameStarted(TestProfile profile, int pid, string mod, string? modRoot, string? socketPath = null) =>
        Update(state =>
        {
            state.ActiveGame = new ActiveGameSession(
                pid,
                profile.Name,
                mod,
                modRoot,
                profile.DataFolder,
                profile.PlayerLog,
                socketPath,
                DateTimeOffset.UtcNow);
        });

    public void ClearGame(string profileName, int? onlyPid = null) =>
        Update(state =>
        {
            if (state.ActiveGame is not { } active)
                return;
            if (!string.Equals(active.Profile, profileName, StringComparison.Ordinal))
                return;
            if (onlyPid is not null && active.Pid != onlyPid.Value)
                return;
            state.ActiveGame = null;
        });

    public OperationRecord? GetOperation(string opId)
    {
        var state = Read();
        return state.Operations.FirstOrDefault(op => string.Equals(op.Id, opId, StringComparison.Ordinal));
    }

    public void UpsertOperation(OperationRecord op) =>
        Update(state =>
        {
            var index = state.Operations.FindIndex(existing => string.Equals(existing.Id, op.Id, StringComparison.Ordinal));
            if (index >= 0)
                state.Operations[index] = op;
            else
                state.Operations.Add(op);
        });

    public ActiveGameSession? ActiveGame() => Read().ActiveGame;

    public OperationRecord? ActiveLaunchOperation(string? excludeOpId = null)
    {
        var state = Read();
        return state.Operations.FirstOrDefault(op =>
            !OperationStates.IsTerminal(op.State)
            && op.Kind is "launch" or "deploy_launch"
            && !string.Equals(op.Id, excludeOpId, StringComparison.Ordinal));
    }

    private bool Reconcile(RuntimeSessionState state)
    {
        var changed = false;
        var running = TestProfile.Running(_host);

        if (state.ActiveGame is { } active
            && !running.Any(p => string.Equals(p.Name, active.Profile, StringComparison.Ordinal) && p.GamePid == active.Pid))
        {
            state.ActiveGame = null;
            changed = true;
        }

        if (state.ActiveGame is null && running.Count > 0)
        {
            var p = running[0];
            if (p.GamePid is { } gpid)
            {
                state.ActiveGame = new ActiveGameSession(
                    gpid,
                    p.Name,
                    TestRun.Load(p)?.Mod ?? "unknown",
                    null,
                    p.DataFolder,
                    p.PlayerLog,
                    null,
                    new DateTimeOffset(File.GetLastWriteTimeUtc(p.LockFile), TimeSpan.Zero));
                changed = true;
            }
        }

        for (var i = 0; i < state.Operations.Count; i++)
        {
            var op = state.Operations[i];
            if (OperationStates.IsTerminal(op.State) || IsProcessAlive(op.OwnerPid))
                continue;

            var now = DateTimeOffset.UtcNow;
            if (op.GamePid is { } gpid && state.ActiveGame is { } ag && ag.Pid == gpid)
            {
                state.Operations[i] = op with
                {
                    State = OperationStates.Ready,
                    UpdatedAt = now,
                    FinishedAt = now,
                    Summary = $"ready: {op.Mod} running (pid {gpid}, profile {op.Profile ?? ag.Profile})",
                };
            }
            else
            {
                const string msg = "The background worker exited before the operation finished.";
                state.Operations[i] = op with
                {
                    State = OperationStates.Failed,
                    UpdatedAt = now,
                    FinishedAt = now,
                    Error = msg,
                    Hint = "See the `loop` skill.",
                    Summary = $"failed: {msg}",
                };
            }

            changed = true;
        }

        return changed;
    }

    private static bool IsProcessAlive(int pid)
    {
        if (pid <= 0)
            return false;

        if (OperatingSystem.IsWindows())
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                return !process.HasExited;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
            {
                return false;
            }
        }

        try
        {
            var stat = File.ReadAllText($"/proc/{pid}/stat");
            var closeParen = stat.LastIndexOf(')');
            if (closeParen < 0)
                return false;
            var rest = stat[(closeParen + 1)..].TrimStart();
            return rest.Length > 0 && rest[0] is not ('Z' or 'X');
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static void TrimFinishedOperations(RuntimeSessionState state)
    {
        var finished = state.Operations
            .Where(op => OperationStates.IsTerminal(op.State))
            .OrderByDescending(op => op.FinishedAt ?? op.UpdatedAt)
            .ToList();
        if (finished.Count <= MaxFinishedOperations)
            return;

        var keep = finished.Take(MaxFinishedOperations).Select(op => op.Id).ToHashSet(StringComparer.Ordinal);
        state.Operations.RemoveAll(op => OperationStates.IsTerminal(op.State) && !keep.Contains(op.Id));
    }

    private void EnsureDirectory()
    {
        if (Directory.Exists(_dir))
            return;
        Directory.CreateDirectory(_dir);
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(_dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private RuntimeSessionState LoadUnlocked()
    {
        if (!File.Exists(SessionPath))
            return new RuntimeSessionState();
        try
        {
            return JsonSerializer.Deserialize<RuntimeSessionState>(File.ReadAllText(SessionPath), JsonOptions)
                ?? new RuntimeSessionState();
        }
        catch (Exception e) when (e is JsonException or IOException)
        {
            return new RuntimeSessionState();
        }
    }

    private void SaveUnlocked(RuntimeSessionState state)
    {
        var tmp = Path.Combine(_dir, $"session.json.tmp.{Guid.NewGuid():N}");
        var payload = JsonSerializer.Serialize(state, JsonOptions);
        try
        {
            File.WriteAllText(tmp, payload);
            for (var attempt = 1; ; attempt++)
            {
                try
                {
                    File.Move(tmp, SessionPath, overwrite: true);
                    return;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 5)
                {
                    Thread.Sleep(15);
                }
            }
        }
        finally
        {
            if (File.Exists(tmp))
            {
                try
                {
                    File.Delete(tmp);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // Best-effort cleanup of temp file.
                }
            }
        }
    }
}
