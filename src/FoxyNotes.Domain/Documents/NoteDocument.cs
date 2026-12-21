using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FoxyNotes.Domain.Documents;

public sealed record NoteDocument(
    int SchemaVersion,
    IReadOnlyList<NoteBlock> Blocks)
{
    public const int CurrentSchemaVersion = 1;

    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) }
    };

    public static NoteDocument Empty() =>
        new(CurrentSchemaVersion, [NoteBlock.Paragraph()]);

    public static NoteDocument FromPlainText(string? text, NoteDocument? previous = null)
    {
        if (string.IsNullOrEmpty(text))
        {
            Guid? firstId = previous?.Blocks.Count > 0 ? previous.Blocks[0].Id : null;
            return new NoteDocument(CurrentSchemaVersion, [new NoteBlock(firstId ?? Guid.CreateVersion7(), NoteBlockType.Paragraph, [new TextRun(string.Empty)])]);
        }

        string normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal)
                                .Replace('\r', '\n');
        string[] lines = normalized.Split('\n');
        var blocks = new List<NoteBlock>(lines.Length);
        for (int i = 0; i < lines.Length; i++)
        {
            Guid blockId = previous is not null && i < previous.Blocks.Count
                ? previous.Blocks[i].Id
                : Guid.CreateVersion7();
            blocks.Add(new NoteBlock(blockId, NoteBlockType.Paragraph, [new TextRun(lines[i])]));
        }

        return new NoteDocument(CurrentSchemaVersion, blocks);
    }

    public string ToPlainText()
    {
        if (Blocks.Count == 0)
        {
            return string.Empty;
        }

        var builder = new StringBuilder();
        for (int i = 0; i < Blocks.Count; i++)
        {
            string line = Blocks[i].ExtractPlainText();
            if (i > 0)
            {
                builder.Append('\n');
            }
            builder.Append(line);
        }

        return builder.ToString();
    }

    public string ToPreviewText(int maxLength = 180)
    {
        string plain = ToPlainText()
            .Replace("\r\n", " ", StringComparison.Ordinal)
            .Replace('\n', ' ')
            .Trim();

        while (plain.Contains("  ", StringComparison.Ordinal))
        {
            plain = plain.Replace("  ", " ", StringComparison.Ordinal);
        }

        if (plain.Length <= maxLength)
        {
            return plain;
        }

        return string.Concat(plain.AsSpan(0, maxLength - 1).TrimEnd(), "…");
    }

    public string ToJson() => JsonSerializer.Serialize(this, SerializerOptions);

    public static NoteDocument FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty();
        }

        NoteDocument? parsed = JsonSerializer.Deserialize<NoteDocument>(json, SerializerOptions);
        if (parsed is null || parsed.Blocks.Count == 0)
        {
            return Empty();
        }

        return parsed;
    }
}
