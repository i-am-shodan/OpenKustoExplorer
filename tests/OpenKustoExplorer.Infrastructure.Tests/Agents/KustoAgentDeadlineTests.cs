using OpenKustoExplorer.Agents;

namespace OpenKustoExplorer.Infrastructure.Tests.Agents;

/// <summary>Verifies interactive wait exclusion using an injected deterministic monotonic timer.</summary>
public sealed class KustoAgentDeadlineTests
{
    /// <summary>Verifies user waits do not spend active time and resumed work keeps only the remaining budget.</summary>
    /// <returns>A task that completes after pause, resume, and active exhaustion.</returns>
    [Fact]
    public async Task UserDecisionTimeIsExcludedButActiveWorkIsNotReset()
    {
        ManualClock clock = new();
        using KustoAgentDeadline deadline = new(TimeSpan.FromMinutes(10), clock, CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(3));
        using IDisposable work = deadline.BeginWork();
        TaskCompletionSource<bool> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> decision = deadline.ApproveAsync((_, _) => answer.Task, "Exact query", CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(4));
        Assert.False(deadline.Token.IsCancellationRequested);
        answer.SetResult(true);
        Assert.True(await decision);

        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.False(deadline.Token.IsCancellationRequested);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(deadline.Token.IsCancellationRequested);
    }

    /// <summary>Verifies approval expiry cancels the underlying pending action as well as its waiter.</summary>
    /// <returns>A task that completes after the pending callback receives cancellation.</returns>
    [Fact]
    public async Task ExpiredDecisionCancelsTheUnderlyingCallback()
    {
        ManualClock clock = new();
        using KustoAgentDeadline deadline = new(TimeSpan.FromMinutes(10), clock, CancellationToken.None);
        CancellationToken callbackToken = default;
        Task<bool> decision = deadline.ApproveAsync(
            (_, token) =>
            {
                callbackToken = token;
                return new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously).Task;
            },
            "Exact query",
            CancellationToken.None);

        clock.Advance(TimeSpan.FromMinutes(6));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => decision);
        Assert.True(callbackToken.IsCancellationRequested);
        Assert.False(deadline.Token.IsCancellationRequested);
    }

    /// <summary>Verifies one pending approval cannot pause a different concurrent call's active deadline.</summary>
    /// <returns>A task that completes after active exhaustion cancels the pending approval.</returns>
    [Fact]
    public async Task ConcurrentActiveWorkStillConsumesTimeWhileAnotherCallAwaitsApproval()
    {
        ManualClock clock = new();
        using KustoAgentDeadline deadline = new(TimeSpan.FromMinutes(1), clock, CancellationToken.None);
        using IDisposable awaitingWork = deadline.BeginWork();
        using IDisposable otherWork = deadline.BeginWork();
        Task<bool> decision = deadline.ApproveAsync((_, _) => new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously).Task, "Exact action", CancellationToken.None);

        clock.Advance(TimeSpan.FromMinutes(2));

        Assert.True(deadline.Token.IsCancellationRequested);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => decision);
        Assert.Equal(TimeSpan.Zero, deadline.Remaining);
    }

    /// <summary>Verifies ending the other active call pauses only the remaining approval wait.</summary>
    /// <returns>A task that completes after the shared remaining budget resumes unchanged.</returns>
    [Fact]
    public async Task BudgetPausesOnlyAfterAllOtherActiveWorkCompletes()
    {
        ManualClock clock = new();
        using KustoAgentDeadline deadline = new(TimeSpan.FromMinutes(10), clock, CancellationToken.None);
        using IDisposable waiting = deadline.BeginWork();
        IDisposable other = deadline.BeginWork();
        TaskCompletionSource<bool> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        Task<bool> decision = deadline.ApproveAsync((_, _) => answer.Task, "Exact action", CancellationToken.None);
        clock.Advance(TimeSpan.FromMinutes(3));
        Assert.Equal(TimeSpan.FromMinutes(7), deadline.Remaining);
        other.Dispose();
        other.Dispose();
        clock.Advance(TimeSpan.FromMinutes(1));
        Assert.Equal(TimeSpan.FromMinutes(7), deadline.Remaining);
        answer.SetResult(true);
        Assert.True(await decision);

        clock.Advance(TimeSpan.FromMinutes(6));
        Assert.False(deadline.Token.IsCancellationRequested);
        clock.Advance(TimeSpan.FromMinutes(2));
        Assert.True(deadline.Token.IsCancellationRequested);
    }

    private sealed class ManualClock : TimeProvider
    {
        private readonly List<ManualTimer> timers = [];
        private long ticks;

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override long GetTimestamp() => ticks;

        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UnixEpoch.AddTicks(ticks);

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            ManualTimer timer = new(this, callback, state);
            timers.Add(timer);
            timer.Change(dueTime, period);
            return timer;
        }

        internal void Advance(TimeSpan elapsed)
        {
            ticks += elapsed.Ticks;
            foreach (ManualTimer timer in timers.ToArray())
            {
                timer.Fire(ticks);
            }
        }

        private sealed class ManualTimer(ManualClock clock, TimerCallback callback, object? state) : ITimer
        {
            private long due = long.MaxValue;

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                due = dueTime == Timeout.InfiniteTimeSpan ? long.MaxValue : clock.ticks + dueTime.Ticks;
                return true;
            }

            public void Dispose() => due = long.MaxValue;

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }

            internal void Fire(long now)
            {
                if (due <= now)
                {
                    due = long.MaxValue;
                    callback(state);
                }
            }
        }
    }
}
