using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace WindPark.UI.Controls;

/// <summary>
/// Tracks EMA-smoothed wall-clock intervals between incoming discrete telemetry updates so UI
/// mechanical smoothing scales cleanly across 1X..100X simulation speeds without strobe or overshoot.
/// </summary>
public struct TickIntervalTracker
{
    private long _lastUpdateTimestamp;
    private double _smoothedIntervalSeconds;
    private bool _hasSample;

    public double IntervalSeconds => _hasSample ? _smoothedIntervalSeconds : 1.0;

    public void Reset()
    {
        _lastUpdateTimestamp = 0;
        _smoothedIntervalSeconds = 1.0;
        _hasSample = false;
    }

    public double RecordUpdate()
    {
        long now = Stopwatch.GetTimestamp();
        if (_lastUpdateTimestamp == 0)
        {
            _lastUpdateTimestamp = now;
            return IntervalSeconds;
        }

        double dt = (double)(now - _lastUpdateTimestamp) / Stopwatch.Frequency;
        _lastUpdateTimestamp = now;

        // Ignore sub-frame duplicates and very long pauses/idle gaps.
        if (dt < 0.04 || dt > 12.0)
        {
            return IntervalSeconds;
        }

        double clamped = Math.Clamp(dt, 0.18, 10.0);
        if (!_hasSample)
        {
            _smoothedIntervalSeconds = clamped;
            _hasSample = true;
        }
        else
        {
            _smoothedIntervalSeconds = (_smoothedIntervalSeconds * 0.65) + (clamped * 0.35);
        }
        return _smoothedIntervalSeconds;
    }

    public double ComputeSmoothTime(double fraction, double minSeconds, double maxSeconds)
        => Math.Clamp(IntervalSeconds * fraction, minSeconds, maxSeconds);
}

/// <summary>
/// Pure critically-damped 2nd-order smoothing channel (linear or circular 0..360° shortest-arc).
/// Preserves C1 velocity continuity across incoming discrete telemetry updates with zero overshoot.
/// </summary>
public struct SmoothedChannel
{
    public const double DefaultTauSeconds = 0.14;
    public const double DefaultSmoothTimeSeconds = 0.45;
    public const double DefaultAngleEpsilonDeg = 0.04;
    public const double DefaultLinearEpsilon = 0.008;

    private bool _initialized;
    private double _current;
    private double _target;
    private double _velocity;

    public bool IsInitialized => _initialized;
    public double Current => _current;
    public double Target => _target;
    public double Velocity => _velocity;

    public void Snap(double value, bool isCircularAngle = false)
    {
        double v = isCircularAngle ? NormalizeAngle360(value) : value;
        _initialized = true;
        _current = v;
        _target = v;
        _velocity = 0.0;
    }

    public void Reset()
    {
        _initialized = false;
        _current = 0.0;
        _target = 0.0;
        _velocity = 0.0;
    }

    /// <summary>
    /// Updates the target without resetting velocity (C1 continuity).
    /// Returns true if smoothing frames are needed.
    /// </summary>
    public bool SetTarget(double value, bool isCircularAngle = false, bool snapImmediately = false)
    {
        double v = isCircularAngle ? NormalizeAngle360(value) : value;
        if (!_initialized || snapImmediately)
        {
            _initialized = true;
            _current = v;
            _target = v;
            _velocity = 0.0;
            return false;
        }

        _target = v;
        double diff = isCircularAngle ? ShortestAngleDelta(_current, _target) : (_target - _current);
        double eps = isCircularAngle ? DefaultAngleEpsilonDeg : DefaultLinearEpsilon;
        if (Math.Abs(diff) <= eps && Math.Abs(_velocity) <= eps)
        {
            _current = _target;
            _velocity = 0.0;
            return false;
        }
        return true;
    }

    /// <summary>
    /// Advances using critically-damped SmoothDamp. Returns true while still moving.
    /// </summary>
    public bool Step(double dtSeconds, bool isCircularAngle = false, double smoothTimeSeconds = DefaultSmoothTimeSeconds)
    {
        if (!_initialized)
        {
            return false;
        }

        double eps = isCircularAngle ? DefaultAngleEpsilonDeg : DefaultLinearEpsilon;
        double next = isCircularAngle
            ? StepCircularSmoothDamp(_current, _target, ref _velocity, dtSeconds, smoothTimeSeconds, eps)
            : StepLinearSmoothDamp(_current, _target, ref _velocity, dtSeconds, smoothTimeSeconds, eps);
        _current = next;

        double remaining = isCircularAngle ? ShortestAngleDelta(_current, _target) : (_target - _current);
        if (Math.Abs(remaining) <= eps && Math.Abs(_velocity) <= eps * 2.0)
        {
            _current = _target;
            _velocity = 0.0;
            return false;
        }
        return true;
    }

    public static double NormalizeAngle360(double deg)
    {
        if (double.IsNaN(deg) || double.IsInfinity(deg))
        {
            return 0.0;
        }
        double n = deg % 360.0;
        return n < 0.0 ? n + 360.0 : n;
    }

    public static double ShortestAngleDelta(double fromDeg, double toDeg)
    {
        double d = NormalizeAngle360(toDeg) - NormalizeAngle360(fromDeg);
        if (d > 180.0) d -= 360.0;
        else if (d < -180.0) d += 360.0;
        return d;
    }

    public static double StepLinearSmoothDamp(
        double current,
        double target,
        ref double velocity,
        double dtSeconds,
        double smoothTimeSeconds = DefaultSmoothTimeSeconds,
        double epsilon = DefaultLinearEpsilon)
    {
        double dt = Math.Clamp(dtSeconds, 0.0, 0.1);
        if (dt <= 0.0) return current;

        double smoothTime = Math.Max(0.02, smoothTimeSeconds);
        double omega = 2.0 / smoothTime;
        double x = omega * dt;
        double exp = 1.0 / (1.0 + x + (0.48 * x * x) + (0.235 * x * x * x));
        double change = current - target;
        double temp = (velocity + (omega * change)) * dt;
        velocity = (velocity - (omega * temp)) * exp;
        double output = target + ((change + temp) * exp);

        // Prevent overshoot around target.
        if ((target - current > 0.0) == (output > target))
        {
            output = target;
            velocity = 0.0;
        }
        else if (Math.Abs(target - output) <= epsilon && Math.Abs(velocity) <= epsilon * 2.0)
        {
            output = target;
            velocity = 0.0;
        }
        return output;
    }

    public static double StepCircularSmoothDamp(
        double currentDeg,
        double targetDeg,
        ref double velocityDegPerSec,
        double dtSeconds,
        double smoothTimeSeconds = DefaultSmoothTimeSeconds,
        double epsilonDeg = DefaultAngleEpsilonDeg)
    {
        double normCurrent = NormalizeAngle360(currentDeg);
        double normTarget = NormalizeAngle360(targetDeg);
        double delta = ShortestAngleDelta(normCurrent, normTarget);
        double virtualTarget = normCurrent + delta;
        double stepped = StepLinearSmoothDamp(normCurrent, virtualTarget, ref velocityDegPerSec, dtSeconds, smoothTimeSeconds, epsilonDeg);
        return NormalizeAngle360(stepped);
    }

    public static double StepLinear(double current, double target, double dtSeconds, double tauSeconds = DefaultTauSeconds, double epsilon = DefaultLinearEpsilon)
    {
        double diff = target - current;
        if (Math.Abs(diff) <= epsilon)
        {
            return target;
        }
        double alpha = ComputeAlpha(dtSeconds, tauSeconds);
        double next = current + (diff * alpha);
        return Math.Abs(target - next) <= epsilon ? target : next;
    }

    public static double StepCircular(double currentDeg, double targetDeg, double dtSeconds, double tauSeconds = DefaultTauSeconds, double epsilonDeg = DefaultAngleEpsilonDeg)
    {
        double normCurrent = NormalizeAngle360(currentDeg);
        double normTarget = NormalizeAngle360(targetDeg);
        double diff = ShortestAngleDelta(normCurrent, normTarget);
        if (Math.Abs(diff) <= epsilonDeg)
        {
            return normTarget;
        }
        double alpha = ComputeAlpha(dtSeconds, tauSeconds);
        double next = NormalizeAngle360(normCurrent + (diff * alpha));
        return Math.Abs(ShortestAngleDelta(next, normTarget)) <= epsilonDeg ? normTarget : next;
    }

    private static double ComputeAlpha(double dtSeconds, double tauSeconds)
    {
        if (dtSeconds <= 0.0) return 0.0;
        double tau = Math.Max(0.01, tauSeconds);
        return 1.0 - Math.Exp(-Math.Min(dtSeconds, 0.25) / tau);
    }
}

/// <summary>
/// Lazy VSync CompositionTarget.Rendering driver using Stopwatch high-resolution frame timing.
/// Subscribes strictly while hosted in a visible presentation source and while the callback returns true;
/// unsubscribes immediately when settled, hidden, unloaded, or in headless/off-screen test renders.
/// </summary>
public sealed class GaugeAnimationDriver
{
    private readonly FrameworkElement _owner;
    private readonly Func<double, bool> _onStep;
    private long _lastTimestamp;
    private bool _running;

    public GaugeAnimationDriver(FrameworkElement owner, Func<double, bool> onStep)
    {
        _owner = owner;
        _onStep = onStep;
        _owner.Unloaded += (_, _) => Stop();
        _owner.IsVisibleChanged += (_, _) =>
        {
            if (!_owner.IsVisible) Stop();
        };
    }

    public bool CanAnimate => _owner.IsLoaded && _owner.IsVisible && PresentationSource.FromVisual(_owner) is not null;

    public void EnsureRunning()
    {
        if (_running || !CanAnimate)
        {
            return;
        }
        _lastTimestamp = Stopwatch.GetTimestamp();
        _running = true;
        CompositionTarget.Rendering += OnRendering;
    }

    public void Stop()
    {
        if (!_running)
        {
            return;
        }
        _running = false;
        CompositionTarget.Rendering -= OnRendering;
    }

    private void OnRendering(object? sender, EventArgs e)
    {
        if (!CanAnimate)
        {
            Stop();
            return;
        }

        long now = Stopwatch.GetTimestamp();
        double dtSeconds = (double)(now - _lastTimestamp) / Stopwatch.Frequency;
        if (dtSeconds < 0.001)
        {
            return;
        }
        _lastTimestamp = now;
        dtSeconds = Math.Clamp(dtSeconds, 0.001, 0.1);

        bool keepGoing = _onStep(dtSeconds);
        _owner.InvalidateVisual();
        if (!keepGoing)
        {
            Stop();
        }
    }
}
