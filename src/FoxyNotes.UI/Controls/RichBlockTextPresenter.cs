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

        foreach (TextRun run in runs!)
        {
            if (string.IsNullOrEmpty(run.Text))
            {
                continue;
            }

            if (!string.IsNullOrWhiteSpace(run.LinkUrl) &&
                Uri.TryCreate(run.LinkUrl, UriKind.Absolute, out Uri? linkUri) &&
                (linkUri.Scheme == Uri.UriSchemeHttp || linkUri.Scheme == Uri.UriSchemeHttps || linkUri.Scheme == "mailto"))
            {
                var linkButton = new HyperlinkButton
                {
                    Content = run.Text,
                    NavigateUri = linkUri,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0),
                    FontSize = FontSize,
                    FontWeight = run.IsBold ? FontWeight.Bold : FontWeight,
                    FontStyle = run.IsItalic ? FontStyle.Italic : FontStyle.Normal,
                    Foreground = accentBrush
                };
                ToolTip.SetTip(linkButton, run.LinkUrl);
                Inlines.Add(new InlineUIContainer(linkButton));
                continue;
            }

            var inlineRun = new Run(run.Text)
            {
                FontWeight = run.IsBold ? FontWeight.Bold : FontWeight,
                FontStyle = run.IsItalic ? FontStyle.Italic : FontStyle.Normal,
                Foreground = run.IsCode ? accentBrush : defaultBrush
            };

            if (run.IsCode)
            {
                inlineRun.FontFamily = new FontFamily("Cascadia Mono, Consolas, Menlo, monospace");
                inlineRun.Background = codeBgBrush;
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
