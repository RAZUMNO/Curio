using TagSystem.Data.Library;

namespace TagSystem.Data.Tests;

public class MaintenanceGateTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    // Bounds a wait that must end; a granted lease completes its task when the holder releases, never on a timer.
    private static Task<IDisposable> Granted(Task<IDisposable> entry) => entry.WaitAsync(TimeSpan.FromSeconds(30), Ct);

    [Fact]
    public async Task Shared_entries_do_not_exclude_each_other()
    {
        var gate = new MaintenanceGate();

        using var a = gate.TryEnterShared();
        using var b = gate.TryEnterShared();
        using var c = await Granted(gate.EnterSharedAsync(Ct));

        Assert.NotNull(a);
        Assert.NotNull(b);
    }

    [Fact]
    public async Task Exclusive_entry_waits_for_shared_holders_to_leave()
    {
        var gate = new MaintenanceGate();
        var first = gate.TryEnterShared()!;
        var second = await Granted(gate.EnterSharedAsync(Ct));

        var exclusive = gate.EnterExclusiveAsync(Ct);
        Assert.False(exclusive.IsCompleted);
        first.Dispose();
        Assert.False(exclusive.IsCompleted);   // one holder is still inside
        second.Dispose();

        (await Granted(exclusive)).Dispose();
    }

    [Fact]
    public async Task Shared_entry_is_refused_while_exclusive_is_held_and_granted_after()
    {
        var gate = new MaintenanceGate();
        var exclusive = await Granted(gate.EnterExclusiveAsync(Ct));

        Assert.Null(gate.TryEnterShared());
        var shared = gate.EnterSharedAsync(Ct);
        Assert.False(shared.IsCompleted);
        exclusive.Dispose();

        (await Granted(shared)).Dispose();
        using var again = gate.TryEnterShared();
        Assert.NotNull(again);
    }

    [Fact]
    public async Task A_waiting_exclusive_entry_blocks_new_shared_entries()
    {
        var gate = new MaintenanceGate();
        var holder = gate.TryEnterShared()!;
        var exclusive = gate.EnterExclusiveAsync(Ct);

        Assert.Null(gate.TryEnterShared());       // writer preference: a stream of shared entries cannot starve a move
        var shared = gate.EnterSharedAsync(Ct);
        Assert.False(shared.IsCompleted);
        holder.Dispose();

        var lease = await Granted(exclusive);
        Assert.False(shared.IsCompleted);
        lease.Dispose();
        (await Granted(shared)).Dispose();
    }

    [Fact]
    public async Task Waiters_are_served_in_arrival_order()
    {
        var gate = new MaintenanceGate();
        var first = await Granted(gate.EnterExclusiveAsync(Ct));
        var sharedA = gate.EnterSharedAsync(Ct);
        var exclusiveB = gate.EnterExclusiveAsync(Ct);
        var sharedC = gate.EnterSharedAsync(Ct);

        first.Dispose();
        var a = await Granted(sharedA);
        Assert.False(exclusiveB.IsCompleted);
        Assert.False(sharedC.IsCompleted);       // behind the waiting exclusive entry, not beside the shared one
        a.Dispose();
        var b = await Granted(exclusiveB);
        Assert.False(sharedC.IsCompleted);
        b.Dispose();
        (await Granted(sharedC)).Dispose();
    }

    [Fact]
    public async Task Disposing_a_lease_twice_releases_it_once()
    {
        var gate = new MaintenanceGate();
        var a = gate.TryEnterShared()!;
        var b = gate.TryEnterShared()!;

        a.Dispose();
        a.Dispose();
        var exclusive = gate.EnterExclusiveAsync(Ct);
        Assert.False(exclusive.IsCompleted);     // b still counts
        b.Dispose();
        var lease = await Granted(exclusive);
        lease.Dispose();
        lease.Dispose();

        using var c = gate.TryEnterShared();
        using var d = gate.TryEnterShared();
        Assert.NotNull(c);
        Assert.NotNull(d);
        var next = gate.EnterExclusiveAsync(Ct);
        Assert.False(next.IsCompleted);          // the double dispose did not free a second exclusive slot either
    }

    [Fact]
    public async Task A_cancelled_exclusive_wait_lets_shared_entries_in_again()
    {
        var gate = new MaintenanceGate();
        var holder = gate.TryEnterShared()!;
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var exclusive = gate.EnterExclusiveAsync(cts.Token);
        var queued = gate.EnterSharedAsync(Ct);
        Assert.Null(gate.TryEnterShared());

        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => exclusive);
        (await Granted(queued)).Dispose();
        using var now = gate.TryEnterShared();
        Assert.NotNull(now);
        holder.Dispose();
    }

    [Fact]
    public async Task ExclusiveWaiting_is_true_only_while_an_exclusive_entry_waits()
    {
        var gate = new MaintenanceGate();
        var holder = gate.TryEnterShared()!;
        Assert.False(gate.ExclusiveWaiting);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var cancelled = gate.EnterExclusiveAsync(cts.Token);
        Assert.True(gate.ExclusiveWaiting);
        cts.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        Assert.False(gate.ExclusiveWaiting);

        var exclusive = gate.EnterExclusiveAsync(Ct);
        Assert.True(gate.ExclusiveWaiting);
        holder.Dispose();
        var lease = await Granted(exclusive);
        Assert.False(gate.ExclusiveWaiting);   // holding it is not waiting for it
        var shared = gate.EnterSharedAsync(Ct);
        Assert.False(gate.ExclusiveWaiting);   // a shared waiter is not one either
        lease.Dispose();
        (await Granted(shared)).Dispose();
    }

    [Fact]
    public async Task An_already_cancelled_entry_takes_nothing()
    {
        var gate = new MaintenanceGate();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.EnterExclusiveAsync(cts.Token));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => gate.EnterSharedAsync(cts.Token));
        using var shared = gate.TryEnterShared();
        Assert.NotNull(shared);
    }
}
