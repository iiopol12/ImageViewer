using ImageViewer.Models;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace ImageViewer.Helpers
{
    public sealed class SmoothValueAnimator
    {
        private readonly double _externalChangeTolerance;
        private readonly Func<double> _getValue;
        private readonly Action<double> _setValue;
        private readonly Func<(double Min, double Max)> _getRange;

        private bool _isRunning;
        private double _target;
        private double _lastSetValue;
        private double _linearVelocity;
        private bool _instant;
        private TimeSpan _lastFrameTime;

        public SmoothValueAnimator(
            Func<double> getValue,
            Action<double> setValue,
            Func<(double Min, double Max)> getRange,
            double externalChangeTolerance = 2.0)
        {
            _externalChangeTolerance = externalChangeTolerance;
            _getValue = getValue;
            _setValue = setValue;
            _getRange = getRange;
        }

        public SmoothScrollMode Mode { get; set; } = SmoothScrollMode.Linear;

        public double DurationMs { get; set; } = 150;

        public bool IsRunning => _isRunning;

        public double Target => _isRunning ? _target : _getValue();

        public void AnimateBy(double delta) => AnimateTo(Target + delta, instant: false);

        public void JumpBy(double delta) => AnimateTo(Target + delta, instant: true);

        public void AnimateTo(double target) => AnimateTo(target, instant: false);

        private void AnimateTo(double target, bool instant)
        {
            _instant = instant;
            var (min, max) = _getRange();
            _target = Math.Clamp(target, min, Math.Max(min, max));

            if (!_isRunning)
            {
                _lastSetValue = _getValue();
                _lastFrameTime = TimeSpan.Zero;
                _isRunning = true;
                CompositionTarget.Rendering += OnRendering;
            }

            _linearVelocity = Math.Abs(_target - _lastSetValue) / Math.Max(0.016, DurationMs / 1000.0);
        }

        public void Stop()
        {
            if (!_isRunning)
            {
                return;
            }

            _isRunning = false;
            CompositionTarget.Rendering -= OnRendering;
        }

        private void OnRendering(object? sender, EventArgs e)
        {
            var frameTime = e is RenderingEventArgs args ? args.RenderingTime : TimeSpan.Zero;
            if (frameTime == _lastFrameTime)
            {
                return;
            }

            var dt = _lastFrameTime == TimeSpan.Zero
                ? 1.0 / 60
                : Math.Clamp((frameTime - _lastFrameTime).TotalSeconds, 0.001, 0.1);
            _lastFrameTime = frameTime;

            var current = _getValue();
            if (Math.Abs(current - _lastSetValue) > _externalChangeTolerance)
            {
                Stop();
                return;
            }

            var remaining = _target - _lastSetValue;
            double next;
            if (_instant)
            {
                next = _target;
            }
            else if (Mode == SmoothScrollMode.Linear)
            {
                var step = _linearVelocity * dt;
                next = Math.Abs(remaining) <= step ? _target : _lastSetValue + Math.Sign(remaining) * step;
            }
            else
            {
                var tau = Math.Max(0.005, DurationMs / 3000.0);
                next = _lastSetValue + remaining * (1 - Math.Exp(-dt / tau));
                if (Math.Abs(_target - next) < 0.5)
                {
                    next = _target;
                }
            }

            _lastSetValue = next;
            _setValue(next);

            if (next == _target)
            {
                Stop();
            }
        }
    }

    public sealed class SmoothScrollHelper
    {
        private const double PixelsPerLine = 40;
        private const int WheelNotch = Mouse.MouseWheelDeltaForOneLine;

        private readonly Func<ScrollViewer?> _getScrollViewer;
        private readonly SmoothValueAnimator _animator;

        public SmoothScrollHelper(Func<ScrollViewer?> getScrollViewer)
        {
            _getScrollViewer = getScrollViewer;
            _animator = new SmoothValueAnimator(
                () => _getScrollViewer()?.VerticalOffset ?? 0,
                value => _getScrollViewer()?.ScrollToVerticalOffset(value),
                () => (0, _getScrollViewer()?.ScrollableHeight ?? 0));
        }

        public SmoothScrollMode Mode
        {
            get => _animator.Mode;
            set => _animator.Mode = value;
        }

        public double DurationMs
        {
            get => _animator.DurationMs;
            set => _animator.DurationMs = value;
        }

        public bool HandleWheel(int wheelDelta)
        {
            var scrollViewer = _getScrollViewer();
            if (scrollViewer == null || scrollViewer.ScrollableHeight <= 0 || wheelDelta == 0)
            {
                return false;
            }

            var distance = -wheelDelta / (double)WheelNotch * GetPixelsPerNotch(scrollViewer);
            if (Math.Abs(wheelDelta) < WheelNotch)
            {
                _animator.JumpBy(distance);
            }
            else
            {
                _animator.AnimateBy(distance);
            }

            return true;
        }

        public void Stop() => _animator.Stop();

        public void ScrollBy(double distance)
        {
            if (_getScrollViewer() is { ScrollableHeight: > 0 })
            {
                _animator.AnimateBy(distance);
            }
        }

        private static double GetPixelsPerNotch(ScrollViewer scrollViewer)
        {
            var lines = SystemParameters.WheelScrollLines;
            if (lines < 0)
            {
                return Math.Max(PixelsPerLine, scrollViewer.ViewportHeight * 0.9);
            }

            return Math.Max(1, lines) * PixelsPerLine;
        }
    }
}
