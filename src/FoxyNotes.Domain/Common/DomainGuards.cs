using System.Text.RegularExpressions;

namespace FoxyNotes.Domain.Common;

internal static partial class DomainGuards
{
    [GeneratedRegex("^#[0-9A-Fa-f]{6}$")]
    private static partial Regex HexColorRegex();

    public static string RequireNonEmptyTrimmed(string? value, string fieldName, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new DomainException($"{fieldName} cannot be empty.");
        }

        string trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new DomainException($"{fieldName} cannot exceed {maxLength} characters.");
        }

        return trimmed;
    }

    public static string? NormalizeOptional(string? value, string fieldName, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        string trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new DomainException($"{fieldName} cannot exceed {maxLength} characters.");
        }

        return trimmed;
    }

    public static string NormalizeHexColor(string? colorHex, string fallbackHex)
    {
        if (string.IsNullOrWhiteSpace(colorHex))
        {
            return fallbackHex;
        }

        string trimmed = colorHex.Trim();
        if (!HexColorRegex().IsMatch(trimmed))
        {
            throw new DomainException($"Invalid hex color '{colorHex}'. Expected format #RRGGBB.");
        }

        return trimmed.ToUpperInvariant();
    }
}
