using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using FoxyNotes.Domain.Common;
using FoxyNotes.UI.Icons;

namespace FoxyNotes.UI.Controls;

public partial class IconGlyphControl : UserControl
{
    public static readonly StyledProperty<string> IconKeyProperty =
        AvaloniaProperty.Register<IconGlyphControl, string>(nameof(IconKey), "📝");

    public static readonly StyledProperty<IconType> IconTypeProperty =
        AvaloniaProperty.Register<IconGlyphControl, IconType>(nameof(IconType), IconType.Emoji);

    public static readonly StyledProperty<double> GlyphSizeProperty =
        AvaloniaProperty.Register<IconGlyphControl, double>(nameof(GlyphSize), 18.0);

    private string? _lastRenderKey;

    public IconGlyphControl()
    {
        InitializeComponent();
        UpdateVisual();
    }

    public string IconKey
    {
        get => GetValue(IconKeyProperty);
        set => SetValue(IconKeyProperty, value);
    }

    public IconType IconType
    {
        get => GetValue(IconTypeProperty);
        set => SetValue(IconTypeProperty, value);
    }

    public double GlyphSize
    {
        get => GetValue(GlyphSizeProperty);
        set => SetValue(GlyphSizeProperty, value);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeChanged;
        UpdateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == IconKeyProperty ||
            change.Property == IconTypeProperty ||
            change.Property == GlyphSizeProperty ||
            change.Property == ForegroundProperty)
        {
            UpdateVisual();
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e) => UpdateVisual();

    private void UpdateVisual()
    {
        if (EmojiText is null || VectorSvg is null)
        {
            return;
        }

        double size = Math.Max(10, GlyphSize);
        string hexColor = IconType == IconType.BootstrapIcon ? ResolveForegroundHex() : string.Empty;
        string renderKey = $"{(int)IconType}|{IconKey}|{size:F1}|{hexColor}";
        if (string.Equals(_lastRenderKey, renderKey, StringComparison.Ordinal))
        {
            return;
        }

        _lastRenderKey = renderKey;

        if (IconType == IconType.BootstrapIcon)
        {
            EmojiText.IsVisible = false;
            VectorSvg.IsVisible = true;
            VectorSvg.Width = size;
            VectorSvg.Height = size;

            global::Avalonia.Svg.Skia.Svg.SetCss(
                VectorSvg,
                $"svg, path, circle, rect, line, polyline, polygon {{ fill: {hexColor}; }}");

            string assetUri = IconCatalog.GetBootstrapAssetUri(IconKey);
            if (!string.Equals(VectorSvg.Path, assetUri, StringComparison.Ordinal))
            {
                VectorSvg.Path = assetUri;
            }
        }
        else
        {
            VectorSvg.IsVisible = false;
            EmojiText.IsVisible = true;
            EmojiText.Text = string.IsNullOrWhiteSpace(IconKey) ? "📝" : IconKey;
            EmojiText.FontSize = size;
        }
    }

    private string ResolveForegroundHex()
    {
        if (Foreground is ISolidColorBrush solid)
        {
            return ToHex(solid.Color);
        }

        if (this.TryFindResource("TextPrimaryBrush", ActualThemeVariant, out object? resource) &&
            resource is ISolidColorBrush themeBrush)
        {
            return ToHex(themeBrush.Color);
        }

        return ActualThemeVariant == global::Avalonia.Styling.ThemeVariant.Dark ? "#F3F4F6" : "#1F2937";
    }

    private static string ToHex(Color color) => $"#{color.R:X2}{color.G:X2}{color.B:X2}";
}
