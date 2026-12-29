using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Presenters;
using Avalonia.Media;
using Avalonia.Media.TextFormatting;
using Avalonia.VisualTree;
using FoxyNotes.Domain.Documents;

namespace FoxyNotes.UI.Controls;

public sealed class HighlightBackdropControl : Control
{
    private static readonly ConcurrentDictionary<string, IBrush> s_brushCache = new(StringComparer.OrdinalIgnoreCase);

    public static readonly StyledProperty<IReadOnlyList<TextHighlightSpan>?> HighlightSpansProperty =
        AvaloniaProperty.Register<HighlightBackdropControl, IReadOnlyList<TextHighlightSpan>?>(nameof(HighlightSpans));

    private TextBox? _targetTextBox;
    private TextPresenter? _targetPresenter;
    private ScrollViewer? _targetScrollViewer;

    public HighlightBackdropControl()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
    }

    public IReadOnlyList<TextHighlightSpan>? HighlightSpans
    {
        get => GetValue(HighlightSpansProperty);
        set => SetValue(HighlightSpansProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
        AttachSiblingTextBox();
        InvalidateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        DetachSiblingTextBox();
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == HighlightSpansProperty || change.Property == IsVisibleProperty)
        {
            if (IsVisible && _targetTextBox is null)
            {
                AttachSiblingTextBox();
            }

            InvalidateVisual();
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e) => InvalidateVisual();

    private void AttachSiblingTextBox()
    {
        DetachSiblingTextBox();

        if (Parent is not Panel parentPanel)
        {
            return;
        }

        _targetTextBox = parentPanel.Children
            .OfType<TextBox>()
            .FirstOrDefault(tb => tb.Classes.Contains("block-input"));

        if (_targetTextBox is null)
        {
            return;
        }

        _targetTextBox.LayoutUpdated += OnTextBoxLayoutUpdated;
        _targetTextBox.PropertyChanged += OnTextBoxPropertyChanged;
        AttachPresenterFromTextBox();
    }

    private void DetachSiblingTextBox()
    {
        DetachPresenter();
        if (_targetTextBox is not null)
        {
            _targetTextBox.LayoutUpdated -= OnTextBoxLayoutUpdated;
            _targetTextBox.PropertyChanged -= OnTextBoxPropertyChanged;
            _targetTextBox = null;
        }
    }

    private void AttachPresenterFromTextBox()
    {
        if (_targetTextBox is null)
        {
            return;
        }

        TextPresenter? found = _targetTextBox.FindDescendantOfType<TextPresenter>();
        if (!ReferenceEquals(_targetPresenter, found))
        {
            DetachPresenter();
            _targetPresenter = found;
            if (_targetPresenter is not null)
            {
                _targetPresenter.PropertyChanged += OnPresenterPropertyChanged;
            }
        }

        ScrollViewer? sv = _targetTextBox.FindDescendantOfType<ScrollViewer>();
        if (!ReferenceEquals(_targetScrollViewer, sv))
        {
            if (_targetScrollViewer is not null)
            {
                _targetScrollViewer.ScrollChanged -= OnTargetScrollChanged;
            }

            _targetScrollViewer = sv;
            if (_targetScrollViewer is not null)
            {
                _targetScrollViewer.ScrollChanged += OnTargetScrollChanged;
            }
        }
    }

    private void DetachPresenter()
    {
        if (_targetPresenter is not null)
        {
            _targetPresenter.PropertyChanged -= OnPresenterPropertyChanged;
            _targetPresenter = null;
        }

        if (_targetScrollViewer is not null)
        {
            _targetScrollViewer.ScrollChanged -= OnTargetScrollChanged;
            _targetScrollViewer = null;
        }
    }

    private void OnTargetScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (IsVisible && HighlightSpans is { Count: > 0 })
        {
            InvalidateVisual();
        }
    }

    private void OnTextBoxLayoutUpdated(object? sender, EventArgs e)
    {
        if (_targetPresenter is null)
        {
            AttachPresenterFromTextBox();
        }

        if (IsVisible && HighlightSpans is { Count: > 0 })
        {
            InvalidateVisual();
        }
    }

    private void OnTextBoxPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (IsVisible && HighlightSpans is { Count: > 0 } &&
            (e.Property == TextBox.TextProperty || e.Property == IsVisibleProperty || e.Property == BoundsProperty))
        {
            InvalidateVisual();
        }
    }

    private void OnPresenterPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (IsVisible && HighlightSpans is { Count: > 0 } &&
            (e.Property == TextPresenter.TextProperty ||
             e.Property == BoundsProperty))
        {
            InvalidateVisual();
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        IReadOnlyList<TextHighlightSpan>? spans = HighlightSpans;
        if (!IsVisible || spans is null || spans.Count == 0 || _targetTextBox is null)
        {
            return;
        }

        if (_targetPresenter is null)
        {
            AttachPresenterFromTextBox();
        }

        TextPresenter? presenter = _targetPresenter;
        if (presenter is null || !presenter.IsVisible)
        {
            return;
        }

        TextLayout? layout = presenter.TextLayout;
        if (layout is null)
        {
            return;
        }

        Point? originNullable = presenter.TranslatePoint(new Point(0, 0), this);
        if (!originNullable.HasValue)
        {
            return;
        }

        Vector drawShift = (Vector)originNullable.Value;
        int textLength = _targetTextBox.Text?.Length ?? 0;
        if (textLength <= 0)
        {
            return;
        }

        bool isDark = ActualThemeVariant == global::Avalonia.Styling.ThemeVariant.Dark;

        foreach (TextHighlightSpan span in spans)
        {
            int start = Math.Clamp(span.Start, 0, textLength);
            int end = Math.Clamp(span.Start + span.Length, 0, textLength);
            int len = end - start;
            if (len <= 0)
            {
                continue;
            }

            if (!TextHighlightPalette.TryResolveEditableBackdropHex(span.ColorKey, isDark, out string bgHex))
            {
                continue;
            }

            IBrush? brush = GetOrCreateBrush(bgHex);
            if (brush is null)
            {
                continue;
            }

            foreach (Rect rect in layout.HitTestTextRange(start, len))
            {
                if (rect.Width <= 0 || rect.Height <= 0)
                {
                    continue;
                }

                Rect shifted = rect.Translate(drawShift);
                context.DrawRectangle(brush, null, new RoundedRect(shifted, 2.5));
            }
        }
    }

    private static IBrush? GetOrCreateBrush(string hex)
    {
        if (s_brushCache.TryGetValue(hex, out IBrush? cached))
        {
            return cached;
        }

        if (Color.TryParse(hex, out Color parsed))
        {
            return s_brushCache.GetOrAdd(hex, new SolidColorBrush(parsed));
        }

        return null;
    }
}
