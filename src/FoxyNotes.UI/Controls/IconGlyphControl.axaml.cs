using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Svg.Skia;
using FoxyNotes.Domain.Common;
using FoxyNotes.UI.Icons;

namespace FoxyNotes.UI.Controls;

public partial class IconGlyphControl : UserControl
{
    private const int MaxCachedSvgIcons = 192;

    private static readonly ConcurrentDictionary<string, string> s_rawSvgCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, SvgImage> s_svgImageCache = new(StringComparer.Ordinal);

    public static readonly StyledProperty<string> IconKeyProperty =
        AvaloniaProperty.Register<IconGlyphControl, string>(nameof(IconKey), "📝");

    public static readonly StyledProperty<IconType> IconTypeProperty =
        AvaloniaProperty.Register<IconGlyphControl, IconType>(nameof(IconType), IconType.Emoji);

    public static readonly StyledProperty<double> GlyphSizeProperty =
        AvaloniaProperty.Register<IconGlyphControl, double>(nameof(GlyphSize), 18.0);

    private string? _lastRenderKey;
    private TextBlock? _emojiText;
    private Image? _vectorImage;
    private bool _isAttachedToTree;

    public IconGlyphControl()
    {
        InitializeComponent();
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
        _isAttachedToTree = true;
        ActualThemeVariantChanged += OnThemeChanged;
        UpdateVisual();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        _isAttachedToTree = false;
        ActualThemeVariantChanged -= OnThemeChanged;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (_isAttachedToTree &&
            (change.Property == IconKeyProperty ||
             change.Property == IconTypeProperty ||
             change.Property == GlyphSizeProperty ||
             change.Property == ForegroundProperty))
        {
            UpdateVisual();
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e) => UpdateVisual();

    private void UpdateVisual()
    {
        if (RootHost is null)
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
            if (_emojiText is not null)
            {
                RootHost.Children.Remove(_emojiText);
                _emojiText = null;
            }

            if (_vectorImage is null)
            {
                _vectorImage = new Image
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    Stretch = Stretch.Uniform
                };
                RootHost.Children.Add(_vectorImage);
            }

            _vectorImage.Width = size;
            _vectorImage.Height = size;
            _vectorImage.Source = GetOrCreateSvgImage(IconCatalog.GetBootstrapAssetUri(IconKey), hexColor);
        }
        else
        {
            if (_vectorImage is not null)
            {
                _vectorImage.Source = null;
                RootHost.Children.Remove(_vectorImage);
                _vectorImage = null;
            }

            if (_emojiText is null)
            {
                _emojiText = new TextBlock
                {
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextAlignment = TextAlignment.Center
                };
                RootHost.Children.Add(_emojiText);
            }

            _emojiText.Text = string.IsNullOrWhiteSpace(IconKey) ? "📝" : IconKey;
            _emojiText.FontSize = size;
        }
    }

    private static SvgImage? GetOrCreateSvgImage(string assetUri, string hexColor)
    {
        string cacheKey = $"{assetUri}|{hexColor}";
        if (s_svgImageCache.TryGetValue(cacheKey, out SvgImage? cached))
        {
            return cached;
        }

        try
        {
            if (s_svgImageCache.Count >= MaxCachedSvgIcons)
            {
                s_svgImageCache.Clear();
            }

            string svgMarkup = s_rawSvgCache.GetOrAdd(assetUri, static uri =>
            {
                using Stream stream = AssetLoader.Open(new Uri(uri));
                using var reader = new StreamReader(stream);
                return reader.ReadToEnd();
            });
            string coloredMarkup = svgMarkup.Replace("currentColor", hexColor, StringComparison.Ordinal);

            SvgSource source = SvgSource.LoadFromSvg(coloredMarkup);
            var svgImage = new SvgImage { Source = source };
            return s_svgImageCache.GetOrAdd(cacheKey, svgImage);
        }
        catch
        {
            return null;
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
