namespace OpenKustoExplorer.Agents;

/// <summary>Bounds active work independently from explicitly paused interactive user decisions.</summary>
internal sealed class KustoAgentDeadline : IDisposable
{
    private readonly Lock sync = new();
    private readonly TimeProvider clock;
    private readonly CancellationTokenSource active;
    private readonly CancellationTokenSource lifetime;
    private readonly ITimer timer;
    private TimeSpan remaining;
    private long resumedAt;
    private int pauses;
    private int activeWork;
    private bool isPaused;
    private bool disposed;

    /// <summary>Initializes a new instance of the <see cref="KustoAgentDeadline"/> class.</summary>
    /// <param name="activeLimit">The approved active-work budget.</param>
    /// <param name="clock">The injected monotonic clock.</param>
    /// <param name="cancellationToken">Cancels active work and pending user decisions.</param>
    internal KustoAgentDeadline(TimeSpan activeLimit, TimeProvider clock, CancellationToken cancellationToken)
    {
        this.clock = clock;
        remaining = activeLimit;
        resumedAt = clock.GetTimestamp();
        lifetime = new CancellationTokenSource(activeLimit + TimeSpan.FromMinutes(30), clock);
        active = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, lifetime.Token);
        timer = clock.CreateTimer(_ => CancelActive(), null, activeLimit, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Gets cancellation from user, active-work exhaustion, or the hard lifetime.</summary>
    internal CancellationToken Token => active.Token;

    /// <summary>Gets the remaining original active budget, excluding currently paused decisions.</summary>
    internal TimeSpan Remaining
    {
        get
        {
            lock (sync)
            {
                TimeSpan available = remaining - (isPaused ? TimeSpan.Zero : clock.GetElapsedTime(resumedAt));
                return available > TimeSpan.Zero ? available : TimeSpan.Zero;
            }
        }
    }

    /// <inheritdoc />
    public void Dispose()
    {
        lock (sync)
        {
            disposed = true;
            timer.Dispose();
            active.Dispose();
            lifetime.Dispose();
        }
    }

    /// <summary>Tracks one admitted leaf tool call, including any decision it awaits.</summary>
    /// <returns>An idempotent call lifetime used by the existing tool guard.</returns>
    internal IDisposable BeginWork()
    {
        lock (sync)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            activeWork++;
            UpdatePause();
            return new WorkLease(this);
        }
    }

    /// <summary>Waits for a bounded user decision without exempting other concurrent active work.</summary>
    /// <param name="approve">The host-owned independent user approval callback.</param>
    /// <param name="details">The exact action shown to the user.</param>
    /// <param name="cancellationToken">Cancels the pending action.</param>
    /// <returns>The explicit approval or denial.</returns>
    internal async Task<bool> ApproveAsync(Func<string, CancellationToken, Task<bool>> approve, string details, CancellationToken cancellationToken)
    {
        Pause();
        try
        {
            using CancellationTokenSource timeout = new(TimeSpan.FromMinutes(5), clock);
            using CancellationTokenSource pending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, Token, timeout.Token);
            return await approve(details, pending.Token).WaitAsync(pending.Token).ConfigureAwait(false);
        }
        finally
        {
            Resume();
        }
    }

    private void CancelActive()
    {
        lock (sync)
        {
            if (!disposed)
            {
                active.Cancel();
            }
        }
    }

    private void Pause()
    {
        lock (sync)
        {
            pauses++;
            UpdatePause();
        }
    }

    private void Resume()
    {
        lock (sync)
        {
            pauses--;
            UpdatePause();
        }
    }

    private void EndWork()
    {
        lock (sync)
        {
            activeWork--;
            UpdatePause();
        }
    }

    private void UpdatePause()
    {
        bool pause = pauses > 0 && activeWork <= pauses;
        if (disposed || pause == isPaused)
        {
            return;
        }

        if (pause)
        {
            remaining -= clock.GetElapsedTime(resumedAt);
            timer.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
        }
        else
        {
            resumedAt = clock.GetTimestamp();
            timer.Change(remaining > TimeSpan.Zero ? remaining : TimeSpan.Zero, Timeout.InfiniteTimeSpan);
        }

        isPaused = pause;
    }

    private sealed class WorkLease(KustoAgentDeadline deadline) : IDisposable
    {
        private int disposed;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref disposed, 1) == 0)
            {
                deadline.EndWork();
            }
        }
    }
}
