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
/// Pure speed-aware constant-rate slew channel (linear or circular 0..360°).
/// Guarantees strictly monotonic travel with mathematically zero overshoot and zero rocking back
/// across 1X..100X simulation speeds, plus optional forced unwind direction for cable untwist.
/// </summary>
public struct LinearSlewChannel
{
    public const double BaseTickIntervalSecondsAt1x = 10.0;
    public const double YawSlewRateDegPerSecAt1x = 2.7;   // 27° / 10s
    public const double PitchSlewRateDegPerSecAt1x = 4.5; // ~5.5s for initial 2° -> 26.7° spin-down step

    private bool _initialized;
    private double _current;
    private double _target;
    private double _signedRemaining;
    private double _ratePerSec;

    public bool IsInitialized => _initialized;
    public double Current => _current;
    public double Target => _target;
    public double SignedRemaining => _signedRemaining;
    public double RatePerSec => _ratePerSec;

    public static double ComputeTickIntervalSeconds(int speedMultiplier)
        => Math.Max(0.05, BaseTickIntervalSecondsAt1x / Math.Max(1, speedMultiplier));

    public static double ComputeYawSlewDurationSeconds(double absDeltaDeg, int speedMultiplier)
    {
        int speed = Math.Max(1, speedMultiplier);
        double tickSec = ComputeTickIntervalSeconds(speed);
        return Math.Clamp(Math.Abs(absDeltaDeg) / (YawSlewRateDegPerSecAt1x * speed), Math.Min(0.05, tickSec), tickSec);
    }

    public static double ComputePitchSlewDurationSeconds(double absDeltaDeg, int speedMultiplier)
    {
        int speed = Math.Max(1, speedMultiplier);
        double tickSec = ComputeTickIntervalSeconds(speed);
        return Math.Clamp(Math.Abs(absDeltaDeg) / (PitchSlewRateDegPerSecAt1x * speed), Math.Min(0.05, tickSec), tickSec);
    }

    public static double ComputeRadialSlewDurationSeconds(int speedMultiplier)
    {
        double tickSec = ComputeTickIntervalSeconds(speedMultiplier);
        return Math.Clamp(tickSec * 0.35, 0.05, 1.4);
    }

    public void Snap(double value, bool isCircularAngle = false)
    {
        double v = isCircularAngle ? SmoothedChannel.NormalizeAngle360(value) : value;
        _initialized = true;
        _current = v;
        _target = v;
        _signedRemaining = 0.0;
        _ratePerSec = 0.0;
    }

    public void Reset()
    {
        _initialized = false;
        _current = 0.0;
        _target = 0.0;
        _signedRemaining = 0.0;
        _ratePerSec = 0.0;
    }

    /// <summary>
    /// Computes the signed delta from the current value to the new value, honoring forced circular direction
    /// when a large multi-tick coalesced untwist jump exceeds 120° so the compass never wraps backwards.
    /// </summary>
    public double PeekSignedDelta(double value, bool isCircularAngle = false, int forcedDirection = 0)
    {
        double v = isCircularAngle ? SmoothedChannel.NormalizeAngle360(value) : value;
        if (!_initialized) return 0.0;
        if (!isCircularAngle) return v - _current;
        double delta = SmoothedChannel.ShortestAngleDelta(_current, v);
        if (forcedDirection != 0 && Math.Sign(delta) != 0 && Math.Sign(delta) != forcedDirection && Math.Abs(delta) > 120.0)
        {
            delta += forcedDirection * 360.0;
        }
        return delta;
    }

    /// <summary>
    /// Sets a new target moving linearly over durationSeconds. Returns true while animation frames are needed.
    /// </summary>
    public bool SetTarget(
        double value,
        double durationSeconds,
        bool isCircularAngle = false,
        bool snapImmediately = false,
        int forcedDirection = 0)
    {
        double v = isCircularAngle ? SmoothedChannel.NormalizeAngle360(value) : value;
        if (!_initialized || snapImmediately || durationSeconds <= 0.001)
        {
            Snap(v, isCircularAngle);
            return false;
        }

        double eps = isCircularAngle ? SmoothedChannel.DefaultAngleEpsilonDeg : SmoothedChannel.DefaultLinearEpsilon;
        double delta = PeekSignedDelta(v, isCircularAngle, forcedDirection);
        if (Math.Abs(delta) <= eps)
        {
            Snap(v, isCircularAngle);
            return false;
        }

        _target = v;
        _signedRemaining = delta;
        _ratePerSec = Math.Abs(delta) / Math.Max(0.02, durationSeconds);
        return true;
    }

    /// <summary>
    /// Accelerates an active glide when simulation speed increases mid-tick (e.g., 1X -> 100X)
    /// so remaining travel completes within maxSeconds without lag or wrap-reversal.
    /// </summary>
    public void RescaleMaxRemainingDuration(double maxSeconds)
    {
        double absRem = Math.Abs(_signedRemaining);
        if (!_initialized || absRem <= 0.0 || _ratePerSec <= 0.0)
        {
            return;
        }
        double clampedMax = Math.Max(0.02, maxSeconds);
        if (absRem / _ratePerSec > clampedMax)
        {
            _ratePerSec = absRem / clampedMax;
        }
    }

    /// <summary>
    /// Advances monotonically toward Target with zero overshoot. Returns true while still moving.
    /// </summary>
    public bool Step(double dtSeconds, bool isCircularAngle = false)
    {
        if (!_initialized || _ratePerSec <= 0.0)
        {
            return false;
        }

        double absRem = Math.Abs(_signedRemaining);
        double eps = isCircularAngle ? SmoothedChannel.DefaultAngleEpsilonDeg : SmoothedChannel.DefaultLinearEpsilon;
        if (absRem <= eps)
        {
            Snap(_target, isCircularAngle);
            return false;
        }

        double dt = Math.Clamp(dtSeconds, 0.0, 0.1);
        double stepMag = _ratePerSec * dt;
        if (stepMag >= absRem)
        {
            Snap(_target, isCircularAngle);
            return false;
        }

        double signedStep = Math.Sign(_signedRemaining) * stepMag;
        _signedRemaining -= signedStep;
        double next = _current + signedStep;
        _current = isCircularAngle ? SmoothedChannel.NormalizeAngle360(next) : next;
        return Math.Abs(_signedRemaining) > eps;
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
