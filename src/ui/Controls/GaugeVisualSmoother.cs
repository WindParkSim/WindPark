using System.Windows;
using System.Windows.Threading;

namespace WindPark.UI.Controls;

/// <summary>
/// Pure exponential smoothing channel (linear or circular 0..360° shortest-arc).
/// Zero wall-clock or simulation state dependency — callers supply target values and dtSeconds.
/// </summary>
public struct SmoothedChannel
{
    public const double DefaultTauSeconds = 0.14;
    public const double DefaultAngleEpsilonDeg = 0.05;
    public const double DefaultLinearEpsilon = 0.01;

    private bool _initialized;
    private double _current;
    private double _target;

    public bool IsInitialized => _initialized;
    public double Current => _current;
    public double Target => _target;

    public void Snap(double value, bool isCircularAngle = false)
    {
        double v = isCircularAngle ? NormalizeAngle360(value) : value;
        _initialized = true;
        _current = v;
        _target = v;
    }

    public void Reset()
    {
        _initialized = false;
        _current = 0.0;
        _target = 0.0;
    }

    /// <summary>
    /// Updates the target. Returns true if the current value differs from target and smoothing is needed.
    /// </summary>
    public bool SetTarget(double value, bool isCircularAngle = false, bool snapImmediately = false)
    {
        double v = isCircularAngle ? NormalizeAngle360(value) : value;
        if (!_initialized || snapImmediately)
        {
            _initialized = true;
            _current = v;
            _target = v;
            return false;
        }

        _target = v;
        double diff = isCircularAngle ? ShortestAngleDelta(_current, _target) : (_target - _current);
        double eps = isCircularAngle ? DefaultAngleEpsilonDeg : DefaultLinearEpsilon;
        if (Math.Abs(diff) <= eps)
        {
            _current = _target;
            return false;
        }
        return true;
    }

    /// <summary>
    /// Advances the smoothed value toward Target by dtSeconds. Returns true while still moving.
    /// </summary>
    public bool Step(double dtSeconds, bool isCircularAngle = false, double tauSeconds = DefaultTauSeconds)
    {
        if (!_initialized)
        {
            return false;
        }

        double eps = isCircularAngle ? DefaultAngleEpsilonDeg : DefaultLinearEpsilon;
        double next = isCircularAngle
            ? StepCircular(_current, _target, dtSeconds, tauSeconds, eps)
            : StepLinear(_current, _target, dtSeconds, tauSeconds, eps);
        _current = next;

        double remaining = isCircularAngle ? ShortestAngleDelta(_current, _target) : (_target - _current);
        return Math.Abs(remaining) > eps;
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
/// Lazy 30 fps DispatcherTimer driver attached to a FrameworkElement.
/// Runs strictly while hosted in a visible presentation source and while the callback returns true;
/// stops immediately when settled, hidden, unloaded, or in headless/off-screen test renders.
/// </summary>
public sealed class GaugeAnimationDriver
{
    private static readonly TimeSpan FrameInterval = TimeSpan.FromMilliseconds(33);

    private readonly FrameworkElement _owner;
    private readonly Func<double, bool> _onStep;
    private readonly DispatcherTimer _timer;
    private long _lastTickMs;
    private bool _running;

    public GaugeAnimationDriver(FrameworkElement owner, Func<double, bool> onStep)
    {
        _owner = owner;
        _onStep = onStep;
        _timer = new DispatcherTimer(DispatcherPriority.Render, owner.Dispatcher)
        {
            Interval = FrameInterval
        };
        _timer.Tick += OnTick;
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
        _lastTickMs = Environment.TickCount64;
        _running = true;
        _timer.Start();
    }

    public void Stop()
    {
        if (!_running)
        {
            return;
        }
        _running = false;
        _timer.Stop();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (!CanAnimate)
        {
            Stop();
            return;
        }

        long nowMs = Environment.TickCount64;
        double dtSeconds = Math.Clamp((nowMs - _lastTickMs) / 1000.0, 0.005, 0.25);
        _lastTickMs = nowMs;

        bool keepGoing = _onStep(dtSeconds);
        _owner.InvalidateVisual();
        if (!keepGoing)
        {
            Stop();
        }
    }
}
