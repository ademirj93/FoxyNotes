using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Documents;
using Avalonia.Media;
using FoxyNotes.Domain.Documents;

namespace FoxyNotes.UI.Controls;

public sealed class RichBlockTextPresenter : SelectableTextBlock
{
    public static readonly StyledProperty<IReadOnlyList<TextRun>?> RunsProperty =
        AvaloniaProperty.Register<RichBlockTextPresenter, IReadOnlyList<TextRun>?>(nameof(Runs));

    public static readonly StyledProperty<bool> IsStrikedOutProperty =
        AvaloniaProperty.Register<RichBlockTextPresenter, bool>(nameof(IsStrikedOut));

    public static readonly StyledProperty<string> EmptyPlaceholderProperty =
        AvaloniaProperty.Register<RichBlockTextPresenter, string>(nameof(EmptyPlaceholder), "Escreva algo...");

    private static readonly ConcurrentDictionary<string, IBrush> s_highlightBrushCache = new(StringComparer.OrdinalIgnoreCase);

    private bool _needsRebuild = true;

    public RichBlockTextPresenter()
    {
        TextWrapping = TextWrapping.Wrap;
    }

    public IReadOnlyList<TextRun>? Runs
    {
        get => GetValue(RunsProperty);
        set => SetValue(RunsProperty, value);
    }

    public bool IsStrikedOut
    {
        get => GetValue(IsStrikedOutProperty);
        set => SetValue(IsStrikedOutProperty, value);
    }

    public string EmptyPlaceholder
    {
        get => GetValue(EmptyPlaceholderProperty);
        set => SetValue(EmptyPlaceholderProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
        SelectionBrush = ResolveBrush("SelectionHighlightBrush", new SolidColorBrush(Color.Parse("#554F46E5")));
        RebuildInlines();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IsVisibleProperty)
        {
            if (IsVisible && _needsRebuild)
            {
                RebuildInlines();
            }

            return;
        }

        if (change.Property == RunsProperty ||
            change.Property == IsStrikedOutProperty ||
            change.Property == EmptyPlaceholderProperty ||
            change.Property == FontSizeProperty ||
            change.Property == FontWeightProperty ||
            change.Property == ForegroundProperty)
        {
            if (!IsVisible)
            {
                _needsRebuild = true;
                return;
            }

            RebuildInlines();
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        SelectionBrush = ResolveBrush("SelectionHighlightBrush", new SolidColorBrush(Color.Parse("#554F46E5")));
        if (!IsVisible)
        {
            _needsRebuild = true;
            return;
        }

        RebuildInlines();
    }

    private void RebuildInlines()
    {
        if (Inlines is null)
        {
            return;
        }

        _needsRebuild = false;
        Inlines.Clear();

        IReadOnlyList<TextRun>? runs = Runs;
        bool hasAnyText = runs is not null && runs.Any(r => !string.IsNullOrEmpty(r.Text));

        if (!hasAnyText)
        {
            var placeholder = new Run(EmptyPlaceholder)
            {
                Foreground = ResolveBrush("TextMutedBrush", Brushes.Gray)
            };
            Inlines.Add(placeholder);
            return;
        }

        IBrush defaultBrush = IsStrikedOut
            ? ResolveBrush("TextMutedBrush", Brushes.Gray)
            : Foreground ?? ResolveBrush("TextPrimaryBrush", Brushes.Black);

        IBrush accentBrush = ResolveBrush("AccentPrimaryBrush", Brushes.RoyalBlue);
        IBrush codeBgBrush = ResolveBrush("SurfaceSubtleBrush", Brushes.LightGray);
        bool isDarkTheme = ActualThemeVariant == global::Avalonia.Styling.ThemeVariant.Dark;

        foreach (TextRun run in runs!)
        {
            if (string.IsNullOrEmpty(run.Text))
            {
                continue;
            }

            bool hasHighlight = TextHighlightPalette.TryResolveColors(
                run.HighlightColor,
                isDarkTheme,
                out string highlightBgHex,
                out string highlightFgHex);

            if (!string.IsNullOrWhiteSpace(run.LinkUrl) &&
                Uri.TryCreate(run.LinkUrl, UriKind.Absolute, out Uri? linkUri) &&
                (linkUri.Scheme == Uri.UriSchemeHttp || linkUri.Scheme == Uri.UriSchemeHttps || linkUri.Scheme == "mailto"))
            {
                var linkButton = new HyperlinkButton
                {
                    Content = run.Text,
                    NavigateUri = linkUri,
                    Padding = hasHighlight ? new Thickness(3, 0) : new Thickness(0),
                    Margin = new Thickness(0),
                    FontSize = FontSize,
                    FontWeight = run.IsBold ? FontWeight.Bold : FontWeight,
                    FontStyle = run.IsItalic ? FontStyle.Italic : FontStyle.Normal,
                    Foreground = hasHighlight ? GetOrCreateColorBrush(highlightFgHex, accentBrush) : accentBrush
                };
                if (hasHighlight)
                {
                    linkButton.Background = GetOrCreateColorBrush(highlightBgHex, Brushes.Yellow);
                    linkButton.CornerRadius = new CornerRadius(3);
                }

                ToolTip.SetTip(linkButton, run.LinkUrl);
                Inlines.Add(new InlineUIContainer(linkButton));
                continue;
            }

            IBrush foregroundBrush = hasHighlight
                ? GetOrCreateColorBrush(highlightFgHex, defaultBrush)
                : (run.IsCode ? accentBrush : defaultBrush);

            var inlineRun = new Run(run.Text)
            {
                FontWeight = run.IsBold ? FontWeight.Bold : FontWeight,
                FontStyle = run.IsItalic ? FontStyle.Italic : FontStyle.Normal,
                Foreground = foregroundBrush
            };

            if (run.IsCode)
            {
                inlineRun.FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace");
                if (!hasHighlight)
                {
                    inlineRun.Background = codeBgBrush;
                }
            }

            if (hasHighlight)
            {
                inlineRun.Background = GetOrCreateColorBrush(highlightBgHex, Brushes.Yellow);
            }

            if (run.IsUnderline || run.IsStrikethrough || IsStrikedOut)
            {
                var decorations = new TextDecorationCollection();
                if (run.IsUnderline)
                {
                    decorations.AddRange(global::Avalonia.Media.TextDecorations.Underline);
                }

                if (run.IsStrikethrough || IsStrikedOut)
                {
                    decorations.AddRange(global::Avalonia.Media.TextDecorations.Strikethrough);
                }

                inlineRun.TextDecorations = decorations;
            }

            Inlines.Add(inlineRun);
        }
    }

    private static IBrush GetOrCreateColorBrush(string hex, IBrush fallback)
    {
        if (s_highlightBrushCache.TryGetValue(hex, out IBrush? cached))
        {
            return cached;
        }

        if (Color.TryParse(hex, out Color parsed))
        {
            var created = new SolidColorBrush(parsed);
            return s_highlightBrushCache.GetOrAdd(hex, created);
        }

        return fallback;
    }

    private IBrush ResolveBrush(string resourceKey, IBrush fallback)
    {
        if (this.TryFindResource(resourceKey, ActualThemeVariant, out object? resource) &&
            resource is IBrush brush)
        {
            return brush;
        }

        return fallback;
    }
}
