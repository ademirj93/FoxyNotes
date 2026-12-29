using System.Globalization;

namespace FoxyNotes.Domain.Documents;

public sealed record TextHighlightPreset(
    string Key,
    string DisplayName,
    string MarkupName,
    string LightBackgroundHex,
    string LightForegroundHex,
    string DarkBackgroundHex,
    string DarkForegroundHex,
    string SwatchHex);

public static class TextHighlightPalette
{
    public const string DefaultColorKey = "yellow";

    public static IReadOnlyList<TextHighlightPreset> Presets { get; } =
    [
        new("yellow", "Amarelo", "amarelo", "#FEF08A", "#111827", "#78EAB308", "#F9FAFB", "#FACC15"),
        new("green", "Verde", "verde", "#BBF7D0", "#111827", "#8816A34A", "#F9FAFB", "#22C55E"),
        new("blue", "Azul", "azul", "#BFDBFE", "#111827", "#882563EB", "#F9FAFB", "#3B82F6"),
        new("red", "Vermelho", "vermelho", "#FECACA", "#111827", "#88DC2626", "#F9FAFB", "#EF4444"),
        new("orange", "Laranja", "laranja", "#FED7AA", "#111827", "#88EA580C", "#F9FAFB", "#F97316"),
        new("purple", "Roxo", "roxo", "#E9D5FF", "#111827", "#889333EA", "#F9FAFB", "#A855F7"),
        new("pink", "Rosa", "rosa", "#FBCFE8", "#111827", "#88DB2777", "#F9FAFB", "#EC4899"),
        new("cyan", "Ciano", "ciano", "#A5F3FC", "#111827", "#880891B2", "#F9FAFB", "#06B6D4"),
        new("gray", "Cinza", "cinza", "#E5E7EB", "#111827", "#886B7280", "#F9FAFB", "#9CA3AF")
    ];

    private static readonly Dictionary<string, TextHighlightPreset> PresetsByKey =
        Presets.ToDictionary(p => p.Key, StringComparer.OrdinalIgnoreCase);

    private static readonly Dictionary<string, string> ColorAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["yellow"] = "yellow",
        ["amarelo"] = "yellow",
        ["green"] = "green",
        ["verde"] = "green",
        ["blue"] = "blue",
        ["azul"] = "blue",
        ["red"] = "red",
        ["vermelho"] = "red",
        ["orange"] = "orange",
        ["laranja"] = "orange",
        ["purple"] = "purple",
        ["roxo"] = "purple",
        ["violet"] = "purple",
        ["violeta"] = "purple",
        ["pink"] = "pink",
        ["rosa"] = "pink",
        ["cyan"] = "cyan",
        ["ciano"] = "cyan",
        ["gray"] = "gray",
        ["grey"] = "gray",
        ["cinza"] = "gray"
    };

    public static string? NormalizeColor(string? rawColor)
    {
        if (string.IsNullOrWhiteSpace(rawColor))
        {
            return null;
        }

        string trimmed = rawColor.Trim();
        if (ColorAliases.TryGetValue(trimmed, out string? mapped))
        {
            return mapped;
        }

        if (IsValidHexColor(trimmed))
        {
            return trimmed.ToLowerInvariant();
        }

        return null;
    }

    public static string ToMarkupColorName(string? color)
    {
        string? normalized = NormalizeColor(color);
        if (normalized is null)
        {
            return "amarelo";
        }

        return PresetsByKey.TryGetValue(normalized, out TextHighlightPreset? preset)
            ? preset.MarkupName
            : normalized;
    }

    public static string GetDisplayName(string? color)
    {
        string? normalized = NormalizeColor(color);
        if (normalized is null)
        {
            return "Amarelo";
        }

        return PresetsByKey.TryGetValue(normalized, out TextHighlightPreset? preset)
            ? preset.DisplayName
            : normalized.ToUpperInvariant();
    }

    public static string GetSwatchHex(string? color)
    {
        string? normalized = NormalizeColor(color);
        if (normalized is null)
        {
            return "#FACC15";
        }

        return PresetsByKey.TryGetValue(normalized, out TextHighlightPreset? preset)
            ? preset.SwatchHex
            : normalized;
    }

    public static bool TryResolveColors(
        string? color,
        bool isDarkTheme,
        out string backgroundHex,
        out string foregroundHex)
    {
        backgroundHex = string.Empty;
        foregroundHex = string.Empty;

        string? normalized = NormalizeColor(color);
        if (normalized is null)
        {
            return false;
        }

        if (PresetsByKey.TryGetValue(normalized, out TextHighlightPreset? preset))
        {
            backgroundHex = isDarkTheme ? preset.DarkBackgroundHex : preset.LightBackgroundHex;
            foregroundHex = isDarkTheme ? preset.DarkForegroundHex : preset.LightForegroundHex;
            return true;
        }

        if (TryParseHexRgb(normalized, out byte r, out byte g, out byte b))
        {
            double luminance = (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
            backgroundHex = normalized;
            foregroundHex = luminance > 0.56 ? "#111827" : "#F9FAFB";
            return true;
        }

        return false;
    }

    public static bool TryResolveEditableBackdropHex(
        string? color,
        bool isDarkTheme,
        out string backgroundHex)
    {
        backgroundHex = string.Empty;
        string? normalized = NormalizeColor(color);
        if (normalized is null)
        {
            return false;
        }

        if (PresetsByKey.TryGetValue(normalized, out TextHighlightPreset? preset))
        {
            backgroundHex = isDarkTheme ? preset.DarkBackgroundHex : preset.LightBackgroundHex;
            return true;
        }

        if (TryParseHexRgb(normalized, out byte r, out byte g, out byte b))
        {
            double luminance = (0.2126 * r + 0.7152 * g + 0.0722 * b) / 255.0;
            // In dark mode TextBox uses light foreground, so soften bright custom colors with alpha
            // to preserve readable contrast without forcing inline foreground color changes.
            backgroundHex = isDarkTheme && luminance > 0.52
                ? string.Concat("#70", normalized.AsSpan(1))
                : normalized;
            return true;
        }

        return false;
    }

    public static bool IsValidHexColor(string value)
    {
        if (value.Length != 7 || value[0] != '#')
        {
            return false;
        }

        for (int i = 1; i < value.Length; i++)
        {
            if (!Uri.IsHexDigit(value[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryParseHexRgb(string hex, out byte r, out byte g, out byte b)
    {
        r = 0;
        g = 0;
        b = 0;
        if (!IsValidHexColor(hex))
        {
            return false;
        }

        return byte.TryParse(hex.AsSpan(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out r) &&
               byte.TryParse(hex.AsSpan(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out g) &&
               byte.TryParse(hex.AsSpan(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out b);
    }
}
