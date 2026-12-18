using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using UnityEngine;
using Verse;

namespace Subcore.Link;

internal sealed class LinkBehaviour : MonoBehaviour
{
    public const double DefaultFrameBudgetMs = 8.0;

    private sealed class QueuedWorkItem(
        TaskCompletionSource<object?> tcs,
        CancellationToken ct,
        Func<object?>? directAction = null,
        LinkCommandRegistration? registration = null,
        LinkCommandContext? context = null)
    {
        public TaskCompletionSource<object?> Tcs { get; } = tcs;
        public CancellationToken Ct { get; } = ct;
        public Func<object?>? DirectAction { get; } = directAction;
        public LinkCommandRegistration? Registration { get; } = registration;
        public LinkCommandContext? Context { get; } = context;
    }

    private sealed class ActiveMultiTickWorkItem(
        ILinkMultiTickOperation operation,
        TaskCompletionSource<object?> tcs,
        CancellationToken ct)
    {
        public ILinkMultiTickOperation Operation { get; } = operation;
        public TaskCompletionSource<object?> Tcs { get; } = tcs;
        public CancellationToken Ct { get; } = ct;
    }

    private readonly ConcurrentQueue<QueuedWorkItem> _queue = new();
    private readonly List<ActiveMultiTickWorkItem> _activeMultiTick = [];

    private int _lastUpdateFrame;
    private long _lastUpdateUtcTicks;

    public (int Frame, long UtcTicks) GetHeartbeat() =>
        (Volatile.Read(ref _lastUpdateFrame), Interlocked.Read(ref _lastUpdateUtcTicks));

    public Task<object?> Enqueue(Func<object?> action, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(action);

        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (ct.IsCancellationRequested)
        {
            tcs.TrySetCanceled(ct);
            return tcs.Task;
        }

        _queue.Enqueue(new QueuedWorkItem(tcs, ct, directAction: action));
        return tcs.Task;
    }

    public Task<object?> EnqueueCommand(LinkCommandRegistration registration, LinkCommandContext context)
    {
        ArgumentNullException.ThrowIfNull(registration);
        ArgumentNullException.ThrowIfNull(context);

        var tcs = new TaskCompletionSource<object?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (context.CancellationToken.IsCancellationRequested)
        {
            tcs.TrySetCanceled(context.CancellationToken);
            return tcs.Task;
        }

        _queue.Enqueue(new QueuedWorkItem(tcs, context.CancellationToken, registration: registration, context: context));
        return tcs.Task;
    }

    [SuppressMessage("CodeQuality", "IDE0051", Justification = "Unity message")]
    private void Update()
    {
        Volatile.Write(ref _lastUpdateFrame, Time.frameCount);
        Interlocked.Exchange(ref _lastUpdateUtcTicks, DateTime.UtcNow.Ticks);

        var frameBudget = Stopwatch.StartNew();

        while (_queue.TryDequeue(out var item))
        {
            ProcessQueuedItem(item);

            if (frameBudget.Elapsed.TotalMilliseconds >= DefaultFrameBudgetMs)
                break;
        }

        StepMultiTickOperations(frameBudget);
    }

    private void ProcessQueuedItem(QueuedWorkItem item)
    {
        if (item.Ct.IsCancellationRequested)
        {
            item.Tcs.TrySetCanceled(item.Ct);
            return;
        }

        try
        {
            if (item.DirectAction is not null)
            {
                item.Tcs.TrySetResult(item.DirectAction());
                return;
            }

            var reg = item.Registration!;
            var ctx = item.Context!;

            if (reg.RequiresPlaying && Current.ProgramState != ProgramState.Playing)
            {
                item.Tcs.TrySetException(new LinkTransportException(
                    LinkErrorCodes.NotPlaying,
                    $"Command '{reg.Method}' requires a loaded game (current ProgramState: {Current.ProgramState})."));
                return;
            }

            if (reg.IsMultiTick)
            {
                var operation = reg.MultiTickFactory!(ctx);
                _activeMultiTick.Add(new ActiveMultiTickWorkItem(operation, item.Tcs, item.Ct));
                return;
            }

            item.Tcs.TrySetResult(reg.Handler!(ctx));
        }
        catch (LinkCommandException ex)
        {
            item.Tcs.TrySetException(new LinkTransportException(ex.Code, ex.Message));
        }
        catch (LinkTransportException ex)
        {
            item.Tcs.TrySetException(ex);
        }
        catch (OperationCanceledException)
        {
            item.Tcs.TrySetCanceled(item.Ct);
        }
        catch (Exception ex)
        {
            item.Tcs.TrySetException(new LinkTransportException(LinkErrorCodes.InternalError, ex.Message));
        }
    }

    [SuppressMessage("CodeQuality", "IDE0051", Justification = "Unity message")]
    private void OnDestroy()
    {
        while (_queue.TryDequeue(out var item))
            item.Tcs.TrySetCanceled(item.Ct);

        for (var i = _activeMultiTick.Count - 1; i >= 0; i--)
        {
            DisposeOperation(_activeMultiTick[i].Operation);
            _activeMultiTick[i].Tcs.TrySetCanceled();
        }

        _activeMultiTick.Clear();
    }

    private void StepMultiTickOperations(Stopwatch frameBudget)
    {
        for (var i = _activeMultiTick.Count - 1; i >= 0; i--)
        {
            var active = _activeMultiTick[i];

            if (active.Ct.IsCancellationRequested)
            {
                DisposeOperation(active.Operation);
                active.Tcs.TrySetCanceled(active.Ct);
                _activeMultiTick.RemoveAt(i);
                continue;
            }

            try
            {
                if (active.Operation.Step(frameBudget, out var result))
                {
                    DisposeOperation(active.Operation);
                    active.Tcs.TrySetResult(result);
                    _activeMultiTick.RemoveAt(i);
                }
            }
            catch (LinkCommandException ex)
            {
                DisposeOperation(active.Operation);
                active.Tcs.TrySetException(new LinkTransportException(ex.Code, ex.Message));
                _activeMultiTick.RemoveAt(i);
            }
            catch (LinkTransportException ex)
            {
                DisposeOperation(active.Operation);
                active.Tcs.TrySetException(ex);
                _activeMultiTick.RemoveAt(i);
            }
            catch (OperationCanceledException)
            {
                DisposeOperation(active.Operation);
                active.Tcs.TrySetCanceled(active.Ct);
                _activeMultiTick.RemoveAt(i);
            }
            catch (Exception ex)
            {
                DisposeOperation(active.Operation);
                active.Tcs.TrySetException(new LinkTransportException(LinkErrorCodes.InternalError, ex.Message));
                _activeMultiTick.RemoveAt(i);
            }

            if (frameBudget.Elapsed.TotalMilliseconds >= DefaultFrameBudgetMs)
                break;
        }
    }

    private static void DisposeOperation(ILinkMultiTickOperation operation)
    {
        if (operation is not IDisposable disposable)
            return;

        try
        {
            disposable.Dispose();
        }
        catch (Exception ex)
        {
            Log.Error($"[Subcore Link] Failed to dispose multi-tick operation '{operation.GetType().Name}': {ex}");
        }
    }
}
