using HarpeBattery.Core;
using Xunit;

namespace HarpeBattery.Core.Tests;

public class BatteryMonitorServiceTests
{
    [Fact]
    public void DefaultPollInterval_IsFiveMinutes()
    {
        var fake = new FakeReader(_ => new BatterySnapshot(80, false, MouseConnectionMode.Wireless24G, MousePowerState.Online, DateTimeOffset.UtcNow));
        using var svc = new BatteryMonitorService(fake);

        Assert.Equal(TimeSpan.FromMinutes(5), svc.PollInterval);
    }

    [Fact]
    public async Task Suspend_BlocksAllPollingUntilResume()
    {
        int calls = 0;
        var fake = new FakeReader(_ =>
        {
            Interlocked.Increment(ref calls);
            return new BatterySnapshot(72, false, MouseConnectionMode.Wireless24G, MousePowerState.Online, DateTimeOffset.UtcNow);
        });

        using var svc = new BatteryMonitorService(fake, TimeSpan.FromMinutes(5));
        await svc.RequestRefreshAsync("initial");
        Assert.Equal(1, calls);

        svc.Suspend();
        Assert.True(svc.IsSuspended);

        // Requests while suspended must be ignored completely (zero HID wakeups while PC sleeps).
        await svc.RequestRefreshAsync("during-sleep-1");
        await svc.RequestRefreshAsync("during-sleep-2");
        Assert.Equal(1, calls);

        await svc.ResumeAsync(settleDelay: TimeSpan.Zero);
        Assert.False(svc.IsSuspended);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RequestRefresh_UpdatesLatestSnapshotAndRaisesEvent()
    {
        var fake = new FakeReader(_ =>
            new BatterySnapshot(91, true, MouseConnectionMode.WiredUsb, MousePowerState.Charging, DateTimeOffset.UtcNow));

        using var svc = new BatteryMonitorService(fake);
        BatterySnapshot? received = null;
        svc.SnapshotUpdated += s => received = s;

        var snapshot = await svc.RequestRefreshAsync("test");

        Assert.Equal(91, snapshot.Percent);
        Assert.Equal(MousePowerState.Charging, snapshot.State);
        Assert.NotNull(received);
        Assert.Equal(91, received!.Percent);
    }

    private sealed class FakeReader(Func<BatterySnapshot?, BatterySnapshot> handler) : IMouseBatteryReader
    {
        public BatterySnapshot ReadBattery(BatterySnapshot? previousSnapshot = null) => handler(previousSnapshot);
    }
}
