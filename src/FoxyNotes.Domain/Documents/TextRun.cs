namespace FoxyNotes.Domain.Documents;

public sealed record TextRun(
    string Text,
    bool IsBold = false,
    bool IsItalic = false,
    bool IsUnderline = false,
    bool IsStrikethrough = false,
    bool IsCode = false,
    string? LinkUrl = null,
    string? HighlightColor = null);
