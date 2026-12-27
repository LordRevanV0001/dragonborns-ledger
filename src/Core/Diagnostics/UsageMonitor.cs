namespace DragonbornsLedger.Core.Diagnostics;

public sealed record UsageThresholds(
    long MemoryBytes = 2048L * 1024 * 1024,
    int MemorySustainedSeconds = 30,
    double IdleCpuPercent = 25.0,
    double DrawingCpuPercent = 60.0,
    int CpuSustainedSeconds = 60);

public sealed record UsageSample(
    long TotalMemoryBytes,
    double TotalCpuPercent,
    bool IsDrawing,
    DateTimeOffset Timestamp);

public sealed record UsageWarningEvent(
    string Kind,
    string Message);

/// <summary>
/// Tracks sustained high memory or CPU usage across all app processes and emits
/// at most one non-blocking warning per category per session.
/// </summary>
public sealed class UsageMonitor
{
    private readonly UsageThresholds _thresholds;
    private DateTimeOffset? _highMemSince;
    private DateTimeOffset? _highCpuSince;
    private bool _memoryWarned;
    private bool _cpuWarned;

    public bool WarningsEnabled { get; set; } = true;

    public UsageMonitor(UsageThresholds? thresholds = null)
    {
        _thresholds = thresholds ?? new UsageThresholds();
    }

    public IReadOnlyList<UsageWarningEvent> Evaluate(UsageSample sample)
    {
        if (!WarningsEnabled)
        {
            _highMemSince = null;
            _highCpuSince = null;
            return Array.Empty<UsageWarningEvent>();
        }

        List<UsageWarningEvent>? events = null;

        if (!_memoryWarned)
        {
            if (sample.TotalMemoryBytes > _thresholds.MemoryBytes)
            {
                _highMemSince ??= sample.Timestamp;
                if ((sample.Timestamp - _highMemSince.Value).TotalSeconds >= _thresholds.MemorySustainedSeconds)
                {
                    _memoryWarned = true;
                    var gb = sample.TotalMemoryBytes / (1024.0 * 1024.0 * 1024.0);
                    var msg = string.Format(
                        System.Globalization.CultureInfo.InvariantCulture,
                        "High memory use ({0:0.0} GB)",
                        gb);
                    (events ??= new List<UsageWarningEvent>(2)).Add(new UsageWarningEvent("memory", msg));
                }
            }
            else
            {
                _highMemSince = null;
            }
        }

        if (!_cpuWarned)
        {
            var cpuLimit = sample.IsDrawing ? _thresholds.DrawingCpuPercent : _thresholds.IdleCpuPercent;
            if (sample.TotalCpuPercent > cpuLimit)
            {
                _highCpuSince ??= sample.Timestamp;
                if ((sample.Timestamp - _highCpuSince.Value).TotalSeconds >= _thresholds.CpuSustainedSeconds)
                {
                    _cpuWarned = true;
                    var pct = (int)Math.Round(sample.TotalCpuPercent);
                    (events ??= new List<UsageWarningEvent>(2)).Add(new UsageWarningEvent("cpu", $"High CPU use ({pct}%)"));
                }
            }
            else
            {
                _highCpuSince = null;
            }
        }

        return events ?? (IReadOnlyList<UsageWarningEvent>)Array.Empty<UsageWarningEvent>();
    }
}
