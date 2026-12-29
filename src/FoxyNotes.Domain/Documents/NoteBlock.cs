namespace FoxyNotes.Domain.Documents;

public sealed record NoteBlockItem(
    Guid Id,
    IReadOnlyList<TextRun> Runs,
    bool IsChecked = false)
{
    public string ExtractPlainText() =>
        Runs.Count == 0 ? string.Empty : string.Concat(Runs.Select(r => r.Text));
}

public sealed record NoteBlock(
    Guid Id,
    NoteBlockType Type,
    IReadOnlyList<TextRun> Runs,
    bool IsChecked = false,
    string? Language = null,
    Guid? AttachmentId = null,
    string? Caption = null,
    IReadOnlyList<NoteBlockItem>? ExtraItems = null,
    InkCanvasData? Ink = null)
{
    public static NoteBlock Paragraph(string text = "") =>
        new(Guid.CreateVersion7(), NoteBlockType.Paragraph, [new TextRun(text)]);

    public static NoteBlock Heading(int level, string text) => level switch
    {
        1 => new(Guid.CreateVersion7(), NoteBlockType.Heading1, [new TextRun(text)]),
        2 => new(Guid.CreateVersion7(), NoteBlockType.Heading2, [new TextRun(text)]),
        _ => new(Guid.CreateVersion7(), NoteBlockType.Heading3, [new TextRun(text)])
    };

    public static NoteBlock Checklist(string text, bool isChecked = false) =>
        new(Guid.CreateVersion7(), NoteBlockType.Checklist, [new TextRun(text)], IsChecked: isChecked);

    public static NoteBlock BulletedList(string text) =>
        new(Guid.CreateVersion7(), NoteBlockType.BulletedList, [new TextRun(text)]);

    public static NoteBlock NumberedList(string text) =>
        new(Guid.CreateVersion7(), NoteBlockType.NumberedList, [new TextRun(text)]);

    public static NoteBlock Quote(string text) =>
        new(Guid.CreateVersion7(), NoteBlockType.Quote, [new TextRun(text)]);

    public static NoteBlock Code(string text, string? language = null) =>
        new(Guid.CreateVersion7(), NoteBlockType.Code, [new TextRun(text)], Language: language);

    public static NoteBlock Divider() =>
        new(Guid.CreateVersion7(), NoteBlockType.Divider, []);

    public static NoteBlock Image(Guid attachmentId, string? caption = null) =>
        new(Guid.CreateVersion7(), NoteBlockType.Image, [], AttachmentId: attachmentId, Caption: caption);

    public static NoteBlock Attachment(Guid attachmentId, string? caption = null) =>
        new(Guid.CreateVersion7(), NoteBlockType.Attachment, [], AttachmentId: attachmentId, Caption: caption);

    public static NoteBlock InkCanvas(InkCanvasData? ink = null, string? caption = null) =>
        new(Guid.CreateVersion7(), NoteBlockType.InkCanvas, [], Caption: caption, Ink: ink ?? InkCanvasData.CreateDefaultCanvas());

    public static NoteBlock PdfDocument(Guid attachmentId, string? caption = null, InkCanvasData? annotations = null) =>
        new(Guid.CreateVersion7(), NoteBlockType.PdfDocument, [], AttachmentId: attachmentId, Caption: caption, Ink: annotations ?? InkCanvasData.CreateForPdf());

    public string ExtractPlainText()
    {
        if (Type == NoteBlockType.Divider)
        {
            return string.Empty;
        }

        if (Type == NoteBlockType.InkCanvas && Ink?.TextBoxes is { Count: > 0 } textBoxes)
        {
            List<string> boxTexts = textBoxes
                .Where(tb => !string.IsNullOrWhiteSpace(tb.Text))
                .Select(tb => tb.Text.Trim())
                .ToList();

            if (boxTexts.Count > 0)
            {
                return string.Join('\n', boxTexts);
            }
        }

        string runsText = Runs.Count == 0
            ? string.Empty
            : string.Concat(Runs.Select(r => r.Text));

        if (!string.IsNullOrWhiteSpace(Caption) && string.IsNullOrWhiteSpace(runsText))
        {
            return Caption.Trim();
        }

        if (ExtraItems is null || ExtraItems.Count == 0)
        {
            return runsText;
        }

        return string.Join(
            '\n',
            new[] { runsText }.Concat(ExtraItems.Select(item => item.ExtractPlainText())));
    }
}
