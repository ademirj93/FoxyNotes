namespace FoxyNotes.Domain.Documents;

public readonly record struct TextHighlightSpan(int Start, int Length, string ColorKey);
