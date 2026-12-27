using DragonbornsLedger.Core.Diagnostics;

namespace DragonbornsLedger.Tests;

public sealed class UsageMonitorTests
{
    [Fact]
    public void UsageMonitor_EmitsMemoryWarningOnceAfterSustainedDuration()
    {
        var monitor = new UsageMonitor(new UsageThresholds(
            MemoryBytes: 100L * 1024 * 1024,
            MemorySustainedSeconds: 10,
            IdleCpuPercent: 25.0,
            DrawingCpuPercent: 60.0,
            CpuSustainedSeconds: 10));

        var t0 = DateTimeOffset.UtcNow;
        Assert.Empty(monitor.Evaluate(new UsageSample(200L * 1024 * 1024, 5.0, false, t0)));
        Assert.Empty(monitor.Evaluate(new UsageSample(200L * 1024 * 1024, 5.0, false, t0.AddSeconds(5))));

        var fired = monitor.Evaluate(new UsageSample(1843L * 1024 * 1024, 5.0, false, t0.AddSeconds(10)));
        var warn = Assert.Single(fired);
        Assert.Equal("memory", warn.Kind);
        Assert.Equal("High memory use (1.8 GB)", warn.Message);

        // Must fire at most once per session.
        Assert.Empty(monitor.Evaluate(new UsageSample(2048L * 1024 * 1024, 5.0, false, t0.AddSeconds(30))));
    }

    [Fact]
    public void UsageMonitor_DistinguishesIdleAndDrawingCpuThresholdsAndResetsOnDrop()
    {
        var monitor = new UsageMonitor(new UsageThresholds(
            MemoryBytes: 2048L * 1024 * 1024,
            MemorySustainedSeconds: 30,
            IdleCpuPercent: 10.0,
            DrawingCpuPercent: 40.0,
            CpuSustainedSeconds: 10));

        var t0 = DateTimeOffset.UtcNow;
        // 35% while drawing is below 40% limit -> no warning.
        Assert.Empty(monitor.Evaluate(new UsageSample(500L * 1024 * 1024, 35.0, IsDrawing: true, t0)));
        Assert.Empty(monitor.Evaluate(new UsageSample(500L * 1024 * 1024, 35.0, IsDrawing: true, t0.AddSeconds(15))));

        // 15% while idle is above 10% limit; brief drop resets timer.
        Assert.Empty(monitor.Evaluate(new UsageSample(500L * 1024 * 1024, 15.0, IsDrawing: false, t0.AddSeconds(20))));
        Assert.Empty(monitor.Evaluate(new UsageSample(500L * 1024 * 1024, 5.0, IsDrawing: false, t0.AddSeconds(25))));
        Assert.Empty(monitor.Evaluate(new UsageSample(500L * 1024 * 1024, 70.0, IsDrawing: false, t0.AddSeconds(30))));

        var fired = monitor.Evaluate(new UsageSample(500L * 1024 * 1024, 70.0, IsDrawing: false, t0.AddSeconds(41)));
        var warn = Assert.Single(fired);
        Assert.Equal("cpu", warn.Kind);
        Assert.Equal("High CPU use (70%)", warn.Message);
    }

    [Fact]
    public void UsageMonitor_SuppressesWarningsWhenDisabled()
    {
        var monitor = new UsageMonitor(new UsageThresholds(
            MemoryBytes: 10L * 1024 * 1024,
            MemorySustainedSeconds: 0,
            IdleCpuPercent: 1.0,
            DrawingCpuPercent: 1.0,
            CpuSustainedSeconds: 0))
        {
            WarningsEnabled = false
        };

        var t0 = DateTimeOffset.UtcNow;
        Assert.Empty(monitor.Evaluate(new UsageSample(2048L * 1024 * 1024, 99.0, false, t0)));
    }
}
