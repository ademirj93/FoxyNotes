namespace FoxyNotes.Domain.Documents;

public enum InkToolKind
{
    Pen = 0,
    Highlighter = 1,
    Calligraphy = 2
}

public enum CanvasPaperStyle
{
    Blank = 0,
    Ruled = 1,
    Grid = 2,
    Dotted = 3
}

public readonly record struct InkPoint(
    float X,
    float Y,
    float Pressure = 0.5f);

public sealed record InkStroke(
    Guid Id,
    InkToolKind Tool,
    string ColorHex,
    float BaseWidth,
    IReadOnlyList<InkPoint> Points,
    int PageIndex = 0,
    float Opacity = 1.0f);

public sealed record InkTextBox(
    Guid Id,
    double X,
    double Y,
    double Width,
    string Text,
    double FontSize = 16.0,
    string ColorHex = "#1E293B");

public sealed record InkCanvasData(
    CanvasPaperStyle PaperStyle,
    double CanvasWidth,
    double CanvasHeight,
    IReadOnlyList<InkStroke> Strokes,
    IReadOnlyList<InkTextBox>? TextBoxes = null)
{
    public const double DefaultCanvasWidth = 920.0;
    public const double DefaultCanvasHeight = 420.0;
    public const double DefaultWhiteboardWidth = 1280.0;
    public const double DefaultWhiteboardHeight = 1400.0;

    public static InkCanvasData CreateDefaultCanvas(CanvasPaperStyle paperStyle = CanvasPaperStyle.Ruled) =>
        new(paperStyle, DefaultCanvasWidth, DefaultCanvasHeight, [], []);

    public static InkCanvasData CreateWhiteboardCanvas(CanvasPaperStyle paperStyle = CanvasPaperStyle.Ruled) =>
        new(paperStyle, DefaultWhiteboardWidth, DefaultWhiteboardHeight, [], []);

    public static InkCanvasData CreateForPdf() =>
        new(CanvasPaperStyle.Blank, 1.0, 1.0, [], []);
}
