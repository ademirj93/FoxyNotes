using System.Windows.Input;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace FoxyNotes.UI.Controls;

public partial class SwipeHoldActionCard : UserControl
{
    private const double RevealWidth = 78.0;
    private const double OpenSnapThreshold = 28.0;
    private const double CloseSnapThreshold = 58.0;
    private const double TapSlopThreshold = 8.0;
    private const double HorizontalSwipeStartThreshold = 10.0;
    private const int LongPressHoldMs = 480;

    private static WeakReference<SwipeHoldActionCard>? s_openCard;

    public static readonly StyledProperty<object?> CardContentProperty =
        AvaloniaProperty.Register<SwipeHoldActionCard, object?>(nameof(CardContent));

    public static readonly StyledProperty<bool> CanDeleteProperty =
        AvaloniaProperty.Register<SwipeHoldActionCard, bool>(nameof(CanDelete), defaultValue: true);

    public static readonly StyledProperty<ICommand?> TapCommandProperty =
        AvaloniaProperty.Register<SwipeHoldActionCard, ICommand?>(nameof(TapCommand));

    public static readonly StyledProperty<ICommand?> DeleteCommandProperty =
        AvaloniaProperty.Register<SwipeHoldActionCard, ICommand?>(nameof(DeleteCommand));

    public static readonly StyledProperty<ICommand?> LongPressCommandProperty =
        AvaloniaProperty.Register<SwipeHoldActionCard, ICommand?>(nameof(LongPressCommand));

    public static readonly StyledProperty<object?> ActionParameterProperty =
        AvaloniaProperty.Register<SwipeHoldActionCard, object?>(nameof(ActionParameter));

    private readonly TranslateTransform _slideTransform = new();
    private bool _isPointerDown;
    private int _activePointerId = -1;
    private bool _isSwiping;
    private bool _exceededTapSlop;
    private bool _longPressTriggered;
    private Point _pressOrigin;
    private double _initialOffsetX;
    private double _currentOffsetX;
    private DateTimeOffset _pressTimestamp;
    private CancellationTokenSource? _holdCts;

    public SwipeHoldActionCard()
    {
        InitializeComponent();
        ForegroundCard.RenderTransform = _slideTransform;

        CardViewport.AddHandler(InputElement.PointerPressedEvent, OnViewportPointerPressed, RoutingStrategies.Bubble, handledEventsToo: false);
        CardViewport.AddHandler(InputElement.PointerMovedEvent, OnViewportPointerMoved, RoutingStrategies.Bubble, handledEventsToo: true);
        CardViewport.AddHandler(InputElement.PointerReleasedEvent, OnViewportPointerReleased, RoutingStrategies.Bubble, handledEventsToo: true);
        CardViewport.AddHandler(InputElement.PointerCaptureLostEvent, OnViewportPointerCaptureLost, RoutingStrategies.Bubble, handledEventsToo: true);
        DeleteTrayButton.Click += OnDeleteButtonClick;
    }

    public object? CardContent
    {
        get => GetValue(CardContentProperty);
        set => SetValue(CardContentProperty, value);
    }

    public bool CanDelete
    {
        get => GetValue(CanDeleteProperty);
        set => SetValue(CanDeleteProperty, value);
    }

    public ICommand? TapCommand
    {
        get => GetValue(TapCommandProperty);
        set => SetValue(TapCommandProperty, value);
    }

    public ICommand? DeleteCommand
    {
        get => GetValue(DeleteCommandProperty);
        set => SetValue(DeleteCommandProperty, value);
    }

    public ICommand? LongPressCommand
    {
        get => GetValue(LongPressCommandProperty);
        set => SetValue(LongPressCommandProperty, value);
    }

    public object? ActionParameter
    {
        get => GetValue(ActionParameterProperty);
        set => SetValue(ActionParameterProperty, value);
    }

    public event EventHandler? CardTapped;
    public event EventHandler? DeleteRequested;
    public event EventHandler? LongPressRequested;

    public void CloseSwipeTray() => SetOffset(0);

    private void OnViewportPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (IsSourceInsideInteractiveButton(e.Source))
        {
            return;
        }

        PointerPoint point = e.GetCurrentPoint(CardViewport);
        if (point.Properties.IsRightButtonPressed)
        {
            CancelHoldTimer();
            SetOffset(0);
            TriggerLongPress();
            e.Handled = true;
            return;
        }

        if (!point.Properties.IsLeftButtonPressed && point.Pointer.Type == PointerType.Mouse)
        {
            return;
        }

        CloseOtherOpenCards();

        _isPointerDown = true;
        _activePointerId = point.Pointer.Id;
        _isSwiping = false;
        _exceededTapSlop = false;
        _longPressTriggered = false;
        _pressOrigin = point.Position;
        _initialOffsetX = _currentOffsetX;
        _pressTimestamp = DateTimeOffset.UtcNow;

        StartHoldTimer();
    }

    private void OnViewportPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_isPointerDown || e.Pointer.Id != _activePointerId || _longPressTriggered)
        {
            return;
        }

        Point current = e.GetPosition(CardViewport);
        double dx = current.X - _pressOrigin.X;
        double dy = current.Y - _pressOrigin.Y;

        if (HasExceededTapSlop(dx, dy))
        {
            _exceededTapSlop = true;
            CancelHoldTimer();
        }

        if (!_isSwiping)
        {
            if (ShouldStartHorizontalSwipe(dx, dy))
            {
                _exceededTapSlop = true;
                CancelHoldTimer();

                if (!CanDelete && _initialOffsetX >= 0 && dx < 0)
                {
                    return;
                }

                _isSwiping = true;
                e.Pointer.Capture(CardViewport);
            }
            else
            {
                return;
            }
        }

        double minX = CanDelete ? -(RevealWidth + 12) : 0;
        double clamped = Math.Clamp(_initialOffsetX + dx, minX, 0);
        SetOffset(clamped);
        e.Handled = true;
    }

    private void OnViewportPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isPointerDown || e.Pointer.Id != _activePointerId)
        {
            return;
        }

        _isPointerDown = false;
        _activePointerId = -1;
        CancelHoldTimer();

        if (e.Pointer.Captured == CardViewport)
        {
            e.Pointer.Capture(null);
        }

        if (_longPressTriggered)
        {
            _isSwiping = false;
            e.Handled = true;
            return;
        }

        if (_isSwiping || _exceededTapSlop)
        {
            bool shouldRemainOpen = CanDelete && ShouldKeepTrayOpen(_isSwiping, _initialOffsetX, _currentOffsetX);

            _isSwiping = false;
            if (shouldRemainOpen)
            {
                SetOffset(-RevealWidth);
                s_openCard = new WeakReference<SwipeHoldActionCard>(this);
            }
            else
            {
                SetOffset(0);
            }

            e.Handled = true;
            return;
        }

        if (_initialOffsetX < -2 || _currentOffsetX < -2)
        {
            SetOffset(0);
            e.Handled = true;
            return;
        }

        double elapsedMs = (DateTimeOffset.UtcNow - _pressTimestamp).TotalMilliseconds;
        if (ShouldTriggerTap(_exceededTapSlop, _isSwiping, _longPressTriggered, _initialOffsetX, _currentOffsetX, elapsedMs))
        {
            TriggerTap();
            e.Handled = true;
        }
    }

    internal static bool HasExceededTapSlop(double dx, double dy) =>
        Math.Abs(dx) > TapSlopThreshold || Math.Abs(dy) > TapSlopThreshold;

    internal static bool ShouldStartHorizontalSwipe(double dx, double dy) =>
        Math.Abs(dx) > HorizontalSwipeStartThreshold && Math.Abs(dx) >= Math.Abs(dy) * 0.85;

    internal static bool ShouldKeepTrayOpen(bool wasSwiping, double initialOffsetX, double currentOffsetX) =>
        wasSwiping
            ? (initialOffsetX >= -2 ? currentOffsetX <= -OpenSnapThreshold : currentOffsetX < -CloseSnapThreshold)
            : (initialOffsetX < -2 && currentOffsetX < -CloseSnapThreshold);

    internal static bool ShouldTriggerTap(
        bool exceededTapSlop,
        bool isSwiping,
        bool longPressTriggered,
        double initialOffsetX,
        double currentOffsetX,
        double elapsedMs) =>
        !exceededTapSlop &&
        !isSwiping &&
        !longPressTriggered &&
        initialOffsetX >= -2 &&
        currentOffsetX >= -2 &&
        elapsedMs < LongPressHoldMs;

    private void OnViewportPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _isPointerDown = false;
        _activePointerId = -1;
        _exceededTapSlop = true;
        CancelHoldTimer();

        if (_isSwiping)
        {
            _isSwiping = false;
            SetOffset(_initialOffsetX < -CloseSnapThreshold && CanDelete ? -RevealWidth : 0);
        }
    }

    private void OnDeleteButtonClick(object? sender, RoutedEventArgs e)
    {
        SetOffset(0);
        e.Handled = true;
        DeleteRequested?.Invoke(this, EventArgs.Empty);
        object? param = ActionParameter ?? DataContext;
        if (DeleteCommand?.CanExecute(param) == true)
        {
            DeleteCommand.Execute(param);
        }
    }

    private bool IsSourceInsideInteractiveButton(object? source)
    {
        if (source is not Visual visual)
        {
            return false;
        }

        Button? btn = visual as Button ?? visual.FindAncestorOfType<Button>(true);
        return btn is not null &&
               (ReferenceEquals(btn, DeleteTrayButton) ||
                btn.GetVisualAncestors().Any(ancestor => ReferenceEquals(ancestor, ForegroundCard)));
    }

    private void StartHoldTimer()
    {
        CancelHoldTimer();
        var cts = new CancellationTokenSource();
        _holdCts = cts;
        CancellationToken token = cts.Token;

        _ = Task.Run(async () =>
        {
            try
            {
                await Task.Delay(LongPressHoldMs, token).ConfigureAwait(false);
                if (token.IsCancellationRequested)
                {
                    return;
                }

                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!_isPointerDown || _isSwiping || _exceededTapSlop || token.IsCancellationRequested)
                    {
                        return;
                    }

                    _longPressTriggered = true;
                    SetOffset(0);
                    TriggerLongPress();
                });
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private void CancelHoldTimer()
    {
        _holdCts?.Cancel();
        _holdCts?.Dispose();
        _holdCts = null;
    }

    private void SetOffset(double offsetX)
    {
        _currentOffsetX = offsetX;
        _slideTransform.X = offsetX;
        DeleteTrayBorder.IsVisible = CanDelete && offsetX < -2;
    }

    private void CloseOtherOpenCards()
    {
        if (s_openCard is not null &&
            s_openCard.TryGetTarget(out SwipeHoldActionCard? other) &&
            !ReferenceEquals(other, this))
        {
            other.CloseSwipeTray();
        }
    }

    private void TriggerTap()
    {
        CardTapped?.Invoke(this, EventArgs.Empty);
        object? param = ActionParameter ?? DataContext;
        if (TapCommand?.CanExecute(param) == true)
        {
            TapCommand.Execute(param);
        }
    }

    private void TriggerLongPress()
    {
        LongPressRequested?.Invoke(this, EventArgs.Empty);
        object? param = ActionParameter ?? DataContext;
        if (LongPressCommand?.CanExecute(param) == true)
        {
            LongPressCommand.Execute(param);
        }
    }
}
