using System.ComponentModel;
using System.Diagnostics;
using HyprNetShell.Core.Logging;
using HyprNetShell.Core.Models;

namespace HyprNetShell.Core.Features.Hyprland;

internal sealed class WindowUsageSampler
{
    internal readonly record struct Sample(long Timestamp, TimeSpan ProcessorTime, double? Cpu, long MemoryMiB);

    private volatile Dictionary<int, Sample> _samples = [];
    private long _nextRefresh;

    internal Task Pending { get; private set; } = Task.CompletedTask;

    internal IReadOnlyDictionary<int, Sample> Refresh(IReadOnlyList<WindowSummary> windows)
    {
        if (Pending.IsCompleted && Environment.TickCount64 >= _nextRefresh)
        {
            _nextRefresh = Environment.TickCount64 + 1000;
            Pending = Task.Run(() => SampleProcesses(windows));
        }

        return _samples;
    }

    private void SampleProcesses(IReadOnlyList<WindowSummary> windows)
    {
        var next = new Dictionary<int, Sample>();
        foreach (var pid in windows.Select(window => window.Pid).Where(pid => pid > 0).Distinct())
        {
            try
            {
                using var process = Process.GetProcessById(pid);
                var time = process.TotalProcessorTime;
                var timestamp = Stopwatch.GetTimestamp();
                double? cpu = null;
                if (_samples.TryGetValue(pid, out var previous) && time >= previous.ProcessorTime)
                {
                    cpu = 100 * (time - previous.ProcessorTime).TotalSeconds /
                        Stopwatch.GetElapsedTime(previous.Timestamp, timestamp).TotalSeconds;
                }

                next[pid] = new Sample(timestamp, time, cpu, process.WorkingSet64 / (1024 * 1024));
            }
            catch (Exception exception) when (exception is ArgumentException or InvalidOperationException or
                Win32Exception or IOException or UnauthorizedAccessException)
            {
                AppLogger.Warning("Hyprland", $"Could not sample window process {pid}", exception);
            }
        }

        _samples = next;
    }
}
