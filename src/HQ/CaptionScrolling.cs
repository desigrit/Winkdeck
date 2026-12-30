// Adapted from Sunno's CaptionScrollViewer and CaptionScrollFollower.
// Copyright (c) 2026 Raunak Oberoi. MIT license in engine/LICENSE.Sunno.txt.
using Microsoft.UI.Xaml.Automation.Peers;
using Microsoft.UI.Xaml.Automation.Provider;
using System.Diagnostics;
using DispatcherQueuePriority = Microsoft.UI.Dispatching.DispatcherQueuePriority;

namespace HQ;

/// <summary>Native scrolling with explicit navigation signals, including accessibility.</summary>
internal sealed class CaptionScrollViewer : UserControl
{
    public ScrollViewer Viewer { get; }
    internal event Action<int, double?>? ScrollRequested;

    public CaptionScrollViewer(FrameworkElement content)
    {
        this.Named("Live transcript");
        Viewer = Ui.Scroll(content);
        Viewer.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
        Viewer.VerticalAnchorRatio = 0;
        Viewer.IsTabStop = true;
        Content = Viewer;
        AutomationProperties.SetAccessibilityView(Viewer, AccessibilityView.Raw);
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new CaptionScrollPeer(this);

    // Accessibility scroll requests are navigation too. Forward the native pattern's
    // methods and properties so screen readers retain the standard ScrollViewer behavior.
    sealed class CaptionScrollPeer(CaptionScrollViewer viewer) : FrameworkElementAutomationPeer(viewer)
    {
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Pane;
        protected override object GetPatternCore(PatternInterface pattern)
        {
            var original = FrameworkElementAutomationPeer.CreatePeerForElement(viewer.Viewer).GetPattern(pattern);
            return pattern == PatternInterface.Scroll && original is IScrollProvider provider
                ? new ScrollProvider(viewer, provider) : original;
        }
    }

    sealed class ScrollProvider(CaptionScrollViewer viewer, IScrollProvider native) : IScrollProvider
    {
        public bool HorizontallyScrollable => native.HorizontallyScrollable;
        public bool VerticallyScrollable => native.VerticallyScrollable;
        public double HorizontalScrollPercent => native.HorizontalScrollPercent;
        public double VerticalScrollPercent => native.VerticalScrollPercent;
        public double HorizontalViewSize => native.HorizontalViewSize;
        public double VerticalViewSize => native.VerticalViewSize;
        public void Scroll(ScrollAmount horizontal, ScrollAmount vertical)
        {
            if (vertical != ScrollAmount.NoAmount && native.VerticallyScrollable)
                viewer.ScrollRequested?.Invoke(vertical is ScrollAmount.LargeDecrement or ScrollAmount.SmallDecrement ? -1 : 1, null);
            native.Scroll(horizontal, vertical);
        }
        public void SetScrollPercent(double horizontal, double vertical)
        {
            if (vertical is >= 0 and <= 100 && native.VerticallyScrollable)
            {
                var target = viewer.Viewer.ScrollableHeight * vertical / 100;
                viewer.ScrollRequested?.Invoke(Math.Sign(target - viewer.Viewer.VerticalOffset), target);
            }
            native.SetScrollPercent(horizontal, vertical);
        }
    }
}

/// <summary>
/// Following is reader intent, not a property inferred from layout-driven movement.
/// Only navigation can pause it. Revisions and wrapping preserve the reader’s choice.
/// </summary>
internal sealed class CaptionScrollFollower : IDisposable
{
    public const double NearBottom = 80;
    readonly ScrollViewer _viewer;
    readonly CaptionScrollViewer _host;
    readonly FrameworkElement _content;
    readonly PointerEventHandler _wheel;
    readonly KeyEventHandler _key;
    bool _queued, _changingView, _disposed, _manipulating;
    bool _navigationPending;
    int _direction;
    double _lastOffset;
    readonly Func<bool> _animationsEnabled;
    long _jumpStarted;
    double _jumpFrom, _jumpSeconds;

    internal bool IsJumping { get; private set; }

    public bool IsFollowing { get; private set; } = true;
    public bool CanSkipToCurrent => !IsFollowing && _viewer.ScrollableHeight - _viewer.VerticalOffset > .5;
    public event Action? Changed;

    public CaptionScrollFollower(CaptionScrollViewer host, Func<bool> animationsEnabled)
    {
        _host = host;
        var viewer = host.Viewer;
        _viewer = viewer;
        _content = (FrameworkElement)viewer.Content;
        _animationsEnabled = animationsEnabled;
        _lastOffset = viewer.VerticalOffset;
        host.ScrollRequested += OnScrollRequested;
        viewer.ViewChanged += OnViewChanged;
        viewer.DirectManipulationStarted += OnManipulationStarted;
        viewer.DirectManipulationCompleted += OnManipulationCompleted;
        viewer.SizeChanged += OnSizeChanged;
        _content.SizeChanged += OnSizeChanged;
        viewer.Loaded += OnLoaded;
        _wheel = (_, e) =>
        {
            var properties = e.GetCurrentPoint(viewer).Properties;
            if (!properties.IsHorizontalMouseWheel && properties.MouseWheelDelta != 0)
                OnScrollRequested(properties.MouseWheelDelta > 0 ? -1 : 1, null);
        };
        _key = (_, e) =>
        {
            if (e.Key is VirtualKey.Up or VirtualKey.PageUp or VirtualKey.Home)
                OnScrollRequested(-1, null);
            else if (e.Key == VirtualKey.End)
                OnScrollRequested(1, viewer.ScrollableHeight);
            else if (e.Key is VirtualKey.Down or VirtualKey.PageDown)
                OnScrollRequested(1, null);
        };
        viewer.AddHandler(UIElement.PointerWheelChangedEvent, _wheel, true);
        viewer.AddHandler(UIElement.KeyDownEvent, _key, true);
    }

    bool IsNearBottom(double offset) => _viewer.ScrollableHeight - offset <= NearBottom;

    void SetFollowing(bool value)
    {
        IsFollowing = value;
        Changed?.Invoke();
    }

    void OnScrollRequested(int direction, double? target)
    {
        if (_disposed || _viewer.ScrollableHeight <= 0) return;
        // A fresh gesture owns the viewport immediately, even during a button jump.
        if (IsJumping) { StopJump(); SetFollowing(false); }
        _direction = direction;
        _navigationPending = true;
        if (direction < 0) SetFollowing(false);
        else if (target is double offset)
            SetFollowing(IsNearBottom(offset));
        // A content reflow has no navigation signal and cannot overwrite this preference.
    }

    void OnViewChanged(object? sender, ScrollViewerViewChangedEventArgs e)
    {
        if (_disposed) return;
        var offset = _viewer.VerticalOffset;
        if (!_changingView)
        {
            if (_manipulating && Math.Abs(offset - _lastOffset) > .5)
            {
                _direction = Math.Sign(offset - _lastOffset);
                SetFollowing(_direction > 0 && IsNearBottom(offset));
            }
            else if (_navigationPending && _direction > 0)
                SetFollowing(IsNearBottom(offset));
        }
        _lastOffset = offset;
        if (!e.IsIntermediate) _navigationPending = false;
        Changed?.Invoke();
        // ChangeView and layout finish asynchronously. Follow through later anchor
        // adjustments as well as the initial text update, until the reader scrolls away.
        if (IsFollowing && !e.IsIntermediate && _viewer.ScrollableHeight - offset > .5)
            RequestFollow();
    }

    void OnManipulationStarted(object? sender, object e)
    {
        if (IsJumping) { StopJump(); SetFollowing(false); }
        _manipulating = true;
        _lastOffset = _viewer.VerticalOffset;
    }

    void OnManipulationCompleted(object? sender, object e)
    {
        _manipulating = false;
        _navigationPending = false;
        Changed?.Invoke();
        RequestFollow();
    }

    void OnLoaded(object sender, RoutedEventArgs e) => RequestFollow();
    void OnSizeChanged(object sender, SizeChangedEventArgs e) => RequestFollow();

    public void RequestFollow()
    {
        if (_disposed || _queued || _changingView || IsJumping || !IsFollowing) return;
        _queued = _viewer.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
        {
            _queued = false;
            FollowAfterLayout();
        });
    }

    void FollowAfterLayout()
    {
        if (_disposed || _changingView || IsJumping || _manipulating) return;
        _changingView = true;
        try
        {
            _viewer.UpdateLayout();
            if (IsFollowing && Math.Abs(_viewer.VerticalOffset - _viewer.ScrollableHeight) > .5)
                _viewer.ChangeView(null, _viewer.ScrollableHeight, null, disableAnimation: true);
            _lastOffset = _viewer.VerticalOffset;
        }
        finally { _changingView = false; }
        Changed?.Invoke();
    }

    internal static double JumpDurationSeconds(double distance, double viewportHeight) =>
        Math.Clamp(.2 + .08 * Math.Max(0, distance / Math.Max(1, viewportHeight) - 1), .2, 1);

    public void Resume(bool animate = false)
    {
        if (_disposed) return;
        StopJump();
        _navigationPending = false;
        _direction = 0;
        SetFollowing(true);
        _viewer.UpdateLayout();
        var distance = _viewer.ScrollableHeight - _viewer.VerticalOffset;
        if (animate && _animationsEnabled() && distance > .5 && !_manipulating)
        {
            _jumpFrom = _viewer.VerticalOffset;
            _jumpSeconds = JumpDurationSeconds(distance, _viewer.ViewportHeight);
            _jumpStarted = Stopwatch.GetTimestamp();
            IsJumping = true;
            CompositionTarget.Rendering += OnJumpFrame;
            return;
        }
        FollowAfterLayout();
        RequestFollow();
    }

    void OnJumpFrame(object? sender, object e)
    {
        if (_disposed || !IsFollowing || _manipulating)
        {
            StopJump();
            return;
        }
        var elapsed = Stopwatch.GetElapsedTime(_jumpStarted).TotalSeconds;
        var progress = _animationsEnabled() ? Math.Clamp(elapsed / _jumpSeconds, 0, 1) : 1;
        // Cubic ease-out: a quick departure and a gentle arrival. Re-read the live
        // edge each frame so text arriving or finalizing never extends the deadline.
        var eased = 1 - Math.Pow(1 - progress, 3);
        var target = _jumpFrom + (_viewer.ScrollableHeight - _jumpFrom) * eased;
        _changingView = true;
        try { _viewer.ChangeView(null, Math.Clamp(target, 0, _viewer.ScrollableHeight), null, disableAnimation: true); }
        finally { _changingView = false; }
        if (progress >= 1)
        {
            StopJump();
            FollowAfterLayout();
            RequestFollow();
        }
    }

    void StopJump()
    {
        if (!IsJumping) return;
        IsJumping = false;
        CompositionTarget.Rendering -= OnJumpFrame;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        StopJump();
        _host.ScrollRequested -= OnScrollRequested;
        _viewer.ViewChanged -= OnViewChanged;
        _viewer.DirectManipulationStarted -= OnManipulationStarted;
        _viewer.DirectManipulationCompleted -= OnManipulationCompleted;
        _viewer.SizeChanged -= OnSizeChanged;
        _content.SizeChanged -= OnSizeChanged;
        _viewer.Loaded -= OnLoaded;
        _viewer.RemoveHandler(UIElement.PointerWheelChangedEvent, _wheel);
        _viewer.RemoveHandler(UIElement.KeyDownEvent, _key);
        Changed = null;
    }
}
