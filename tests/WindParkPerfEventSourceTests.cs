using System.Collections.Concurrent;
using System.Diagnostics.Tracing;
using WindPark.Contracts.Common;
using WindPark.Contracts.Diagnostics;
using Xunit;

namespace WindPark.Tests;

public sealed class WindParkPerfEventSourceTests
{
    private sealed class CounterCaptureListener : EventListener
    {
        public ConcurrentDictionary<string, double> LatestValues { get; } = new(StringComparer.OrdinalIgnoreCase);

        protected override void OnEventWritten(EventWrittenEventArgs eventData)
        {
            if (!string.Equals(eventData.EventName, "EventCounters", StringComparison.Ordinal)
                || eventData.Payload is null
                || eventData.Payload.Count == 0
                || eventData.Payload[0] is not IDictionary<string, object> payload)
            {
                return;
            }

            if (!payload.TryGetValue("Name", out object? nameObj) || nameObj is not string name)
            {
                return;
            }

            if (payload.TryGetValue("Mean", out object? meanObj))
            {
                LatestValues[name] = Convert.ToDouble(meanObj);
            }
            else if (payload.TryGetValue("Increment", out object? incObj))
            {
                LatestValues[name] = Convert.ToDouble(incObj);
            }
        }
    }

    [Fact]
    public void DisabledFastPath_DoesNotThrowOrInvokeGaugeProvider()
    {
        using var perf = WindParkPerfEventSource.CreateForTesting($"WindPark-Perf-Test-{Guid.NewGuid():N}");
        int providerCalls = 0;

        using var reg = perf.RegisterSessionGaugeProvider(() =>
        {
            Interlocked.Increment(ref providerCalls);
            return new SessionPerfGaugeSnapshot(10, 0, 42, 6, 300, 20, 1, 2, 60, 15);
        });

        Assert.False(perf.IsProfilingActive);
        using (perf.BeginScope(WindParkPerfMetric.TickTotalMs))
        {
            perf.RecordMetric(WindParkPerfMetric.SnapshotProjectMs, 1.25);
            perf.RecordEngineTickMs(EngineId.WEATHER_SITE, 0.45);
        }

        Assert.Equal(0, providerCalls);
    }

    [Fact]
    public void ConsoleWindowTracking_IncrementsDecrementsAndNeverGoesNegative()
    {
        using var perf = WindParkPerfEventSource.CreateForTesting($"WindPark-Perf-Test-{Guid.NewGuid():N}");
        Assert.Equal(0, perf.OpenConsoleWindowCount);

        perf.TrackConsoleWindowClosed();
        Assert.Equal(0, perf.OpenConsoleWindowCount);

        perf.TrackConsoleWindowOpen();
        perf.TrackConsoleWindowOpen();
        Assert.Equal(2, perf.OpenConsoleWindowCount);

        perf.TrackConsoleWindowClosed();
        Assert.Equal(1, perf.OpenConsoleWindowCount);

        perf.TrackConsoleWindowClosed();
        perf.TrackConsoleWindowClosed();
        Assert.Equal(0, perf.OpenConsoleWindowCount);
    }

    [Fact]
    public async Task EventListenerLifecycle_EmitsCountersAndTogglesProfilingState()
    {
        using var perf = WindParkPerfEventSource.CreateForTesting($"WindPark-Perf-Test-{Guid.NewGuid():N}");
        var stateTransitions = new List<bool>();
        perf.ProfilingStateChanged += active =>
        {
            lock (stateTransitions)
            {
                stateTransitions.Add(active);
            }
        };

        using var reg = perf.RegisterSessionGaugeProvider(() =>
            new SessionPerfGaugeSnapshot(
                SpeedMultiplier: 50,
                IsPaused: 0,
                Tick: 123,
                ActiveTurbines: 48,
                ActiveSensors: 2638,
                ActiveControllers: 420,
                ActiveAlarms: 4,
                OpenWorkOrders: 3,
                HistorianSamples: 120,
                OpLogEntries: 75));

        perf.TrackConsoleWindowOpen();
        perf.TrackConsoleWindowOpen();

        using var listener = new CounterCaptureListener();
        listener.EnableEvents(
            perf,
            EventLevel.Verbose,
            EventKeywords.All,
            new Dictionary<string, string?> { ["EventCounterIntervalSec"] = "1" });

        Assert.True(perf.IsProfilingActive);

        using (perf.BeginScope(WindParkPerfMetric.TickTotalMs))
        {
            perf.RecordEngineTickMs(EngineId.WEATHER_SITE, 0.35);
            perf.RecordEngineTickMs(EngineId.TURBINE_SUBSYSTEMS, 1.20);
            perf.RecordMetric(WindParkPerfMetric.UiRefreshMainMs, 2.50);
        }

        // Wait up to 2.5s for the 1-second EventCounter polling interval to flush.
        var deadline = DateTime.UtcNow.AddMilliseconds(2500);
        while (DateTime.UtcNow < deadline
            && (!listener.LatestValues.ContainsKey("tick-total-ms")
                || !listener.LatestValues.ContainsKey("active-turbines")
                || !listener.LatestValues.ContainsKey("open-console-windows")))
        {
            await Task.Delay(50);
        }

        Assert.True(listener.LatestValues.ContainsKey("tick-total-ms"), "Expected tick-total-ms counter sample.");
        Assert.True(listener.LatestValues.TryGetValue("engine-weather-ms", out double wxMs) && wxMs >= 0.30);
        Assert.True(listener.LatestValues.TryGetValue("ui-refresh-main-ms", out double mainMs) && mainMs >= 2.40);
        Assert.Equal(48.0, listener.LatestValues["active-turbines"]);
        Assert.Equal(2638.0, listener.LatestValues["active-sensors"]);
        Assert.Equal(2.0, listener.LatestValues["open-console-windows"]);

        listener.DisableEvents(perf);
        Assert.False(perf.IsProfilingActive);

        lock (stateTransitions)
        {
            Assert.Equal([true, false], stateTransitions);
        }
    }

    [Fact]
    public void MapEngineMetric_CoversAllFiveSimulationEngines()
    {
        Assert.Equal(WindParkPerfMetric.EngineWeatherMs, WindParkPerfEventSource.MapEngineMetric(EngineId.WEATHER_SITE));
        Assert.Equal(WindParkPerfMetric.EngineChaosMs, WindParkPerfEventSource.MapEngineMetric(EngineId.CHAOS_ENGINE));
        Assert.Equal(WindParkPerfMetric.EngineTurbineMs, WindParkPerfEventSource.MapEngineMetric(EngineId.TURBINE_SUBSYSTEMS));
        Assert.Equal(WindParkPerfMetric.EngineWorkMs, WindParkPerfEventSource.MapEngineMetric(EngineId.WORK_FLEET_EMERGENCY));
        Assert.Equal(WindParkPerfMetric.EnginePlantMs, WindParkPerfEventSource.MapEngineMetric(EngineId.PLANT_BESS_GRID));
    }
}
