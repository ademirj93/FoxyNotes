using System.Buffers;
using System.Buffers.Text;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FoxyNotes.Domain.Documents;

public sealed record NoteDocument(
    int SchemaVersion,
    IReadOnlyList<NoteBlock> Blocks)
{
    public const int CurrentSchemaVersion = 1;

    private const string BrotliPrefix = "br:";
    private const int BrotliMinByteThreshold = 160;
    private const int BrotliQuality = 6;
    private const int BrotliWindowBits = 22;
    private const int MaxDecompressedBytes = 16 * 1024 * 1024;

    private static readonly JsonSerializerOptions LegacySerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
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

    public string ToJson()
    {
        var buffer = new ArrayBufferWriter<byte>(Math.Max(64, Blocks.Count * 32));
        using (var writer = new Utf8JsonWriter(buffer))
        {
            WriteCompactJson(writer);
        }

        ReadOnlySpan<byte> utf8Compact = buffer.WrittenSpan;
        if (utf8Compact.Length >= BrotliMinByteThreshold)
        {
            int maxCompressedLength = BrotliEncoder.GetMaxCompressedLength(utf8Compact.Length);
            byte[] rented = ArrayPool<byte>.Shared.Rent(maxCompressedLength);
            try
            {
                if (BrotliEncoder.TryCompress(utf8Compact, rented, out int bytesWritten, BrotliQuality, BrotliWindowBits))
                {
                    string encoded = Base64Url.EncodeToString(rented.AsSpan(0, bytesWritten));
                    if (BrotliPrefix.Length + encoded.Length < utf8Compact.Length)
                    {
                        return string.Concat(BrotliPrefix, encoded);
                    }
                }
            }
            finally
            {
                ArrayPool<byte>.Shared.Return(rented);
            }
        }

        return Encoding.UTF8.GetString(utf8Compact);
    }

    public static NoteDocument FromJson(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return Empty();
        }

        string payload = json.StartsWith(BrotliPrefix, StringComparison.Ordinal)
            ? DecompressBrotliPayload(json.AsSpan(BrotliPrefix.Length))
            : json;

        using JsonDocument doc = JsonDocument.Parse(payload);
        JsonElement root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object)
        {
            return Empty();
        }

        // Legacy camelCase/PascalCase schema compatibility ("blocks" / "Blocks")
        if (root.TryGetProperty("blocks", out _) || root.TryGetProperty("Blocks", out _))
        {
            NoteDocument? legacy = JsonSerializer.Deserialize<NoteDocument>(payload, LegacySerializerOptions);
            return legacy is null || legacy.Blocks.Count == 0 ? Empty() : legacy;
        }

        return ParseCompactDocument(root);
    }

    private void WriteCompactJson(Utf8JsonWriter writer)
    {
        writer.WriteStartObject();
        if (SchemaVersion != CurrentSchemaVersion)
        {
            writer.WriteNumber("v", SchemaVersion);
        }

        writer.WriteStartArray("b");
        for (int i = 0; i < Blocks.Count; i++)
        {
            WriteCompactBlock(writer, Blocks[i]);
        }
        writer.WriteEndArray();
        writer.WriteEndObject();
    }

    private static void WriteCompactBlock(Utf8JsonWriter writer, NoteBlock block)
    {
        // Most note lines are plain single-run paragraphs; store them directly as a JSON string.
        if (block.Type == NoteBlockType.Paragraph &&
            !block.IsChecked &&
            block.Language is null &&
            !block.AttachmentId.HasValue &&
            block.Caption is null &&
            (block.ExtraItems is null || block.ExtraItems.Count == 0) &&
            (block.Runs.Count == 0 || (block.Runs.Count == 1 && IsPlainRun(block.Runs[0]))))
        {
            writer.WriteStringValue(block.Runs.Count == 1 ? block.Runs[0].Text : string.Empty);
            return;
        }

        writer.WriteStartObject();

        if (block.Type != NoteBlockType.Paragraph)
        {
            writer.WriteNumber("t", (int)block.Type);
        }

        WriteCompactRunsFields(writer, block.Runs);

        if (block.IsChecked)
        {
            writer.WriteBoolean("c", true);
        }

        if (block.Language is not null)
        {
            writer.WriteString("g", block.Language);
        }

        if (block.AttachmentId.HasValue)
        {
            writer.WriteString("a", EncodeCompactGuid(block.AttachmentId.Value));
        }

        if (block.Caption is not null)
        {
            writer.WriteString("p", block.Caption);
        }

        if (block.ExtraItems is { Count: > 0 })
        {
            writer.WriteStartArray("m");
            foreach (NoteBlockItem item in block.ExtraItems)
            {
                if (!item.IsChecked &&
                    (item.Runs.Count == 0 || (item.Runs.Count == 1 && IsPlainRun(item.Runs[0]))))
                {
                    writer.WriteStringValue(item.Runs.Count == 1 ? item.Runs[0].Text : string.Empty);
                    continue;
                }

                writer.WriteStartObject();
                WriteCompactRunsFields(writer, item.Runs);
                if (item.IsChecked)
                {
                    writer.WriteBoolean("c", true);
                }

                writer.WriteEndObject();
            }
            writer.WriteEndArray();
        }

        writer.WriteEndObject();
    }

    private static void WriteCompactRunsFields(Utf8JsonWriter writer, IReadOnlyList<TextRun> runs)
    {
        if (runs.Count == 1 && IsPlainRun(runs[0]))
        {
            if (!string.IsNullOrEmpty(runs[0].Text))
            {
                writer.WriteString("x", runs[0].Text);
            }
        }
        else if (runs.Count > 0)
        {
            writer.WriteStartArray("r");
            for (int i = 0; i < runs.Count; i++)
            {
                WriteCompactRun(writer, runs[i]);
            }
            writer.WriteEndArray();
        }
    }

    private static void WriteCompactRun(Utf8JsonWriter writer, TextRun run)
    {
        if (IsPlainRun(run))
        {
            writer.WriteStringValue(run.Text);
            return;
        }

        writer.WriteStartObject();
        if (!string.IsNullOrEmpty(run.Text))
        {
            writer.WriteString("t", run.Text);
        }

        int flags = EncodeRunFlags(run);
        if (flags != 0)
        {
            writer.WriteNumber("f", flags);
        }

        if (run.LinkUrl is not null)
        {
            writer.WriteString("l", run.LinkUrl);
        }

        writer.WriteEndObject();
    }

    private static NoteDocument ParseCompactDocument(JsonElement root)
    {
        int schemaVersion = root.TryGetProperty("v", out JsonElement vProp) && vProp.TryGetInt32(out int parsedVersion)
            ? parsedVersion
            : CurrentSchemaVersion;

        if (!root.TryGetProperty("b", out JsonElement bProp) || bProp.ValueKind != JsonValueKind.Array)
        {
            return Empty();
        }

        var blocks = new List<NoteBlock>(bProp.GetArrayLength());
        int index = 0;
        foreach (JsonElement elem in bProp.EnumerateArray())
        {
            blocks.Add(ParseCompactBlock(elem, index++));
        }

        return blocks.Count == 0 ? Empty() : new NoteDocument(schemaVersion, blocks);
    }

    private static NoteBlock ParseCompactBlock(JsonElement elem, int index)
    {
        if (elem.ValueKind == JsonValueKind.String)
        {
            return new NoteBlock(
                CreateDeterministicBlockId(index),
                NoteBlockType.Paragraph,
                [new TextRun(elem.GetString() ?? string.Empty)]);
        }

        if (elem.ValueKind != JsonValueKind.Object)
        {
            return new NoteBlock(CreateDeterministicBlockId(index), NoteBlockType.Paragraph, [new TextRun(string.Empty)]);
        }

        Guid blockId = TryReadCompactGuid(elem, "i") ?? CreateDeterministicBlockId(index);

        NoteBlockType type = elem.TryGetProperty("t", out JsonElement tProp) &&
                             tProp.TryGetInt32(out int typeInt) &&
                             Enum.IsDefined(typeof(NoteBlockType), typeInt)
            ? (NoteBlockType)typeInt
            : NoteBlockType.Paragraph;

        bool isChecked = elem.TryGetProperty("c", out JsonElement cProp) && cProp.ValueKind == JsonValueKind.True;
        string? language = elem.TryGetProperty("g", out JsonElement gProp) && gProp.ValueKind == JsonValueKind.String
            ? gProp.GetString()
            : null;
        Guid? attachmentId = TryReadCompactGuid(elem, "a");
        string? caption = elem.TryGetProperty("p", out JsonElement pProp) && pProp.ValueKind == JsonValueKind.String
            ? pProp.GetString()
            : null;

        IReadOnlyList<TextRun> runs = ParseCompactRuns(elem, type);

        IReadOnlyList<NoteBlockItem>? extraItems = null;
        if (elem.TryGetProperty("m", out JsonElement mProp) && mProp.ValueKind == JsonValueKind.Array && mProp.GetArrayLength() > 0)
        {
            var items = new List<NoteBlockItem>(mProp.GetArrayLength());
            int itemIdx = 0;
            foreach (JsonElement itemEl in mProp.EnumerateArray())
            {
                Guid itemId = CreateDeterministicBlockId((index + 1) * 1000 + (++itemIdx));
                if (itemEl.ValueKind == JsonValueKind.String)
                {
                    items.Add(new NoteBlockItem(itemId, [new TextRun(itemEl.GetString() ?? string.Empty)]));
                }
                else if (itemEl.ValueKind == JsonValueKind.Object)
                {
                    bool itemChecked = itemEl.TryGetProperty("c", out JsonElement icProp) && icProp.ValueKind == JsonValueKind.True;
                    IReadOnlyList<TextRun> itemRuns = ParseCompactRuns(itemEl, NoteBlockType.Paragraph);
                    items.Add(new NoteBlockItem(itemId, itemRuns, itemChecked));
                }
            }

            if (items.Count > 0)
            {
                extraItems = items;
            }
        }

        return new NoteBlock(blockId, type, runs, isChecked, language, attachmentId, caption, extraItems);
    }

    private static IReadOnlyList<TextRun> ParseCompactRuns(JsonElement elem, NoteBlockType type)
    {
        if (elem.TryGetProperty("x", out JsonElement xProp) && xProp.ValueKind == JsonValueKind.String)
        {
            return [new TextRun(xProp.GetString() ?? string.Empty)];
        }

        if (elem.TryGetProperty("r", out JsonElement rProp) && rProp.ValueKind == JsonValueKind.Array)
        {
            var runList = new List<TextRun>(rProp.GetArrayLength());
            foreach (JsonElement runEl in rProp.EnumerateArray())
            {
                runList.Add(ParseCompactRun(runEl));
            }
            return runList;
        }

        return type is NoteBlockType.Divider or NoteBlockType.Image or NoteBlockType.Attachment
            ? []
            : [new TextRun(string.Empty)];
    }

    private static TextRun ParseCompactRun(JsonElement runEl)
    {
        if (runEl.ValueKind == JsonValueKind.String)
        {
            return new TextRun(runEl.GetString() ?? string.Empty);
        }

        if (runEl.ValueKind != JsonValueKind.Object)
        {
            return new TextRun(string.Empty);
        }

        string text = runEl.TryGetProperty("t", out JsonElement rt) && rt.ValueKind == JsonValueKind.String
            ? (rt.GetString() ?? string.Empty)
            : string.Empty;

        int flags = runEl.TryGetProperty("f", out JsonElement rf) && rf.TryGetInt32(out int parsedFlags)
            ? parsedFlags
            : 0;

        string? linkUrl = runEl.TryGetProperty("l", out JsonElement rl) && rl.ValueKind == JsonValueKind.String
            ? rl.GetString()
            : null;

        return new TextRun(
            text,
            IsBold: (flags & 1) != 0,
            IsItalic: (flags & 2) != 0,
            IsUnderline: (flags & 4) != 0,
            IsStrikethrough: (flags & 8) != 0,
            IsCode: (flags & 16) != 0,
            LinkUrl: linkUrl);
    }

    private static bool IsPlainRun(TextRun run) =>
        !run.IsBold &&
        !run.IsItalic &&
        !run.IsUnderline &&
        !run.IsStrikethrough &&
        !run.IsCode &&
        run.LinkUrl is null;

    private static int EncodeRunFlags(TextRun run)
    {
        int flags = 0;
        if (run.IsBold) flags |= 1;
        if (run.IsItalic) flags |= 2;
        if (run.IsUnderline) flags |= 4;
        if (run.IsStrikethrough) flags |= 8;
        if (run.IsCode) flags |= 16;
        return flags;
    }

    private static string EncodeCompactGuid(Guid guid)
    {
        Span<byte> bytes = stackalloc byte[16];
        guid.TryWriteBytes(bytes);
        return Base64Url.EncodeToString(bytes);
    }

    private static Guid? TryReadCompactGuid(JsonElement parent, string propertyName)
    {
        if (!parent.TryGetProperty(propertyName, out JsonElement prop) || prop.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        string? raw = prop.GetString();
        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        Span<byte> decoded = stackalloc byte[16];
        if (raw.Length == 22 && Base64Url.TryDecodeFromChars(raw, decoded, out int bytesWritten) && bytesWritten == 16)
        {
            return new Guid(decoded);
        }

        return Guid.TryParse(raw, out Guid parsed) ? parsed : null;
    }

    private static Guid CreateDeterministicBlockId(int index) =>
        new(index + 1, 0, 0, 0x46, 0x6f, 0x78, 0x79, 0x42, 0x6c, 0x6b, 0x00);

    private static string DecompressBrotliPayload(ReadOnlySpan<char> encodedSpan)
    {
        byte[] compressed = Base64Url.DecodeFromChars(encodedSpan);
        using var decoder = new BrotliDecoder();
        using var output = new MemoryStream();
        byte[] buffer = ArrayPool<byte>.Shared.Rent(16384);
        try
        {
            ReadOnlySpan<byte> input = compressed;
            while (true)
            {
                OperationStatus status = decoder.Decompress(input, buffer, out int bytesConsumed, out int bytesWritten);
                if (bytesWritten > 0)
                {
                    if (output.Length + bytesWritten > MaxDecompressedBytes)
                    {
                        throw new InvalidDataException("Note document exceeds maximum allowed decompressed size.");
                    }
                    output.Write(buffer, 0, bytesWritten);
                }

                input = input[bytesConsumed..];
                if (status == OperationStatus.Done)
                {
                    break;
                }

                if (status != OperationStatus.DestinationTooSmall)
                {
                    throw new InvalidDataException($"Invalid compressed note payload (status={status}).");
                }
            }

            return Encoding.UTF8.GetString(output.GetBuffer(), 0, (int)output.Length);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
