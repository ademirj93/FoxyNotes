using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using FoxyNotes.Domain.Documents;

namespace FoxyNotes.UI.Controls;

public sealed class InkSurfaceControl : Control
{
    public static readonly StyledProperty<InkCanvasData?> InkDataProperty =
        AvaloniaProperty.Register<InkSurfaceControl, InkCanvasData?>(nameof(InkData));

    public static readonly StyledProperty<int> PageIndexProperty =
        AvaloniaProperty.Register<InkSurfaceControl, int>(nameof(PageIndex), 0);

    public static readonly StyledProperty<bool> NormalizedCoordinatesProperty =
        AvaloniaProperty.Register<InkSurfaceControl, bool>(nameof(NormalizedCoordinates), false);

    public static readonly StyledProperty<CanvasPaperStyle> PaperStyleProperty =
        AvaloniaProperty.Register<InkSurfaceControl, CanvasPaperStyle>(nameof(PaperStyle), CanvasPaperStyle.Blank);

    public static readonly StyledProperty<bool> DrawPaperBackgroundProperty =
        AvaloniaProperty.Register<InkSurfaceControl, bool>(nameof(DrawPaperBackground), true);

    public static readonly StyledProperty<InkToolKind> ActiveToolProperty =
        AvaloniaProperty.Register<InkSurfaceControl, InkToolKind>(nameof(ActiveTool), InkToolKind.Pen);

    public static readonly StyledProperty<string> ActiveColorHexProperty =
        AvaloniaProperty.Register<InkSurfaceControl, string>(nameof(ActiveColorHex), "#1E293B");

    public static readonly StyledProperty<double> StrokeWidthProperty =
        AvaloniaProperty.Register<InkSurfaceControl, double>(nameof(StrokeWidth), 3.0);

    public static readonly StyledProperty<bool> IsEraserActiveProperty =
        AvaloniaProperty.Register<InkSurfaceControl, bool>(nameof(IsEraserActive), false);

    public static readonly StyledProperty<bool> IsPenOnlyModeProperty =
        AvaloniaProperty.Register<InkSurfaceControl, bool>(nameof(IsPenOnlyMode), false);

    private readonly List<InkPoint> _activePoints = [];
    private readonly Stack<IReadOnlyList<InkStroke>> _undoStack = new();
    private readonly Stack<IReadOnlyList<InkStroke>> _redoStack = new();
    private readonly Dictionary<Guid, (Size Size, string Color, double Width, Geometry Geo)> _geometryCache = [];

    private IPointer? _capturedPointer;
    private bool _isDrawingStroke;
    private bool _isErasingDrag;
    private bool _eraseMutatedThisDrag;
    private IReadOnlyList<InkStroke>? _preEraseSnapshot;
    private Point _lastScreenPoint;
    private float _lastSmoothedPressure = 0.5f;
    private long _lastPointTicks;
    private bool _stylusDetected;

    static InkSurfaceControl()
    {
        AffectsRender<InkSurfaceControl>(
            InkDataProperty,
            PageIndexProperty,
            PaperStyleProperty,
            DrawPaperBackgroundProperty);
    }

    public InkSurfaceControl()
    {
        ClipToBounds = true;
    }

    public InkCanvasData? InkData
    {
        get => GetValue(InkDataProperty);
        set => SetValue(InkDataProperty, value);
    }

    public int PageIndex
    {
        get => GetValue(PageIndexProperty);
        set => SetValue(PageIndexProperty, value);
    }

    public bool NormalizedCoordinates
    {
        get => GetValue(NormalizedCoordinatesProperty);
        set => SetValue(NormalizedCoordinatesProperty, value);
    }

    public CanvasPaperStyle PaperStyle
    {
        get => GetValue(PaperStyleProperty);
        set => SetValue(PaperStyleProperty, value);
    }

    public bool DrawPaperBackground
    {
        get => GetValue(DrawPaperBackgroundProperty);
        set => SetValue(DrawPaperBackgroundProperty, value);
    }

    public InkToolKind ActiveTool
    {
        get => GetValue(ActiveToolProperty);
        set => SetValue(ActiveToolProperty, value);
    }

    public string ActiveColorHex
    {
        get => GetValue(ActiveColorHexProperty);
        set => SetValue(ActiveColorHexProperty, value);
    }

    public double StrokeWidth
    {
        get => GetValue(StrokeWidthProperty);
        set => SetValue(StrokeWidthProperty, value);
    }

    public bool IsEraserActive
    {
        get => GetValue(IsEraserActiveProperty);
        set => SetValue(IsEraserActiveProperty, value);
    }

    public bool IsPenOnlyMode
    {
        get => GetValue(IsPenOnlyModeProperty);
        set => SetValue(IsPenOnlyModeProperty, value);
    }

    public bool CanUndo => _undoStack.Count > 0;
    public bool CanRedo => _redoStack.Count > 0;
    public bool HasPageStrokes => GetCurrentPageStrokes().Count > 0;
    public bool StylusDetected => _stylusDetected;

    public event Action<InkCanvasData>? InkCommitted;
    public event Action? HistoryStateChanged;
    public event Action? StylusUsed;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == InkDataProperty || change.Property == PageIndexProperty)
        {
            _geometryCache.Clear();
            HistoryStateChanged?.Invoke();
        }
    }

    public void Undo()
    {
        if (_undoStack.Count == 0)
        {
            return;
        }

        IReadOnlyList<InkStroke> current = CurrentStrokes();
        _redoStack.Push(current);
        IReadOnlyList<InkStroke> previous = _undoStack.Pop();
        CommitStrokeList(previous);
    }

    public void Redo()
    {
        if (_redoStack.Count == 0)
        {
            return;
        }

        IReadOnlyList<InkStroke> current = CurrentStrokes();
        _undoStack.Push(current);
        IReadOnlyList<InkStroke> next = _redoStack.Pop();
        CommitStrokeList(next);
    }

    public void ClearCurrentPage()
    {
        IReadOnlyList<InkStroke> current = CurrentStrokes();
        int targetPage = PageIndex;
        List<InkStroke> remaining = current.Where(s => s.PageIndex != targetPage).ToList();
        if (remaining.Count == current.Count)
        {
            return;
        }

        PushUndoSnapshot(current);
        CommitStrokeList(remaining);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);

        PointerPoint currentPoint = e.GetCurrentPoint(this);
        PointerType pointerType = currentPoint.Pointer.Type;

        if (pointerType == PointerType.Pen)
        {
            if (!_stylusDetected)
            {
                _stylusDetected = true;
            }

            if (!IsPenOnlyMode)
            {
                SetCurrentValue(IsPenOnlyModeProperty, true);
            }

            StylusUsed?.Invoke();
        }
        else if (pointerType == PointerType.Touch && IsPenOnlyMode)
        {
            // Palm rejection: let touch pass through cleanly for scrolling without marking the canvas
            return;
        }

        if (pointerType == PointerType.Mouse && !currentPoint.Properties.IsLeftButtonPressed)
        {
            return;
        }

        if (Bounds.Width <= 1 || Bounds.Height <= 1)
        {
            return;
        }

        e.PreventGestureRecognition();
        e.Handled = true;
        e.Pointer.Capture(this);
        _capturedPointer = e.Pointer;

        bool wantsErase = IsEraserActive ||
                          currentPoint.Properties.IsEraser ||
                          currentPoint.Properties.IsBarrelButtonPressed;

        if (wantsErase)
        {
            _isErasingDrag = true;
            _eraseMutatedThisDrag = false;
            _preEraseSnapshot = CurrentStrokes();
            EraseAtScreenPoint(currentPoint.Position);
            return;
        }

        _isDrawingStroke = true;
        _activePoints.Clear();
        _lastScreenPoint = currentPoint.Position;
        _lastPointTicks = Environment.TickCount64;
        _lastSmoothedPressure = ExtractPressure(currentPoint, pointerType, speedPxPerMs: 0);
        AppendSample(currentPoint.Position, _lastSmoothedPressure);
        InvalidateVisual();
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);

        if (_capturedPointer != e.Pointer || (!_isDrawingStroke && !_isErasingDrag))
        {
            return;
        }

        e.Handled = true;
        IReadOnlyList<PointerPoint> samples = e.GetIntermediatePoints(this);
        if (samples.Count == 0)
        {
            samples = [e.GetCurrentPoint(this)];
        }

        if (_isErasingDrag)
        {
            foreach (PointerPoint sample in samples)
            {
                EraseAtScreenPoint(sample.Position);
            }

            return;
        }

        long nowTicks = Environment.TickCount64;
        foreach (PointerPoint sample in samples)
        {
            double dx = sample.Position.X - _lastScreenPoint.X;
            double dy = sample.Position.Y - _lastScreenPoint.Y;
            double dist = Math.Sqrt(dx * dx + dy * dy);
            if (dist < 1.1)
            {
                continue;
            }

            double dt = Math.Max(1.0, nowTicks - _lastPointTicks);
            double speed = dist / dt;
            float rawPressure = ExtractPressure(sample, sample.Pointer.Type, speed);
            _lastSmoothedPressure = (0.45f * _lastSmoothedPressure) + (0.55f * rawPressure);

            AppendSample(sample.Position, _lastSmoothedPressure);
            _lastScreenPoint = sample.Position;
            _lastPointTicks = nowTicks;
        }

        InvalidateVisual();
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (_capturedPointer != e.Pointer)
        {
            return;
        }

        FinishPointerInteraction(e.Pointer, cancelled: false);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_capturedPointer == e.Pointer)
        {
            FinishPointerInteraction(e.Pointer, cancelled: false);
        }
    }

    private void FinishPointerInteraction(IPointer pointer, bool cancelled)
    {
        if (pointer.Captured == this)
        {
            pointer.Capture(null);
        }

        _capturedPointer = null;

        if (_isErasingDrag)
        {
            _isErasingDrag = false;
            if (_eraseMutatedThisDrag && _preEraseSnapshot is not null)
            {
                PushUndoSnapshot(_preEraseSnapshot);
                NotifyInkDataChanged();
            }

            _preEraseSnapshot = null;
            _eraseMutatedThisDrag = false;
            InvalidateVisual();
            return;
        }

        if (_isDrawingStroke)
        {
            _isDrawingStroke = false;

            if (!cancelled && _activePoints.Count > 0)
            {
                if (_activePoints.Count == 1)
                {
                    InkPoint p = _activePoints[0];
                    _activePoints.Add(new InkPoint(p.X + 0.0005f, p.Y + 0.0005f, p.Pressure));
                }

                float width = (float)Math.Clamp(
                    ActiveTool == InkToolKind.Highlighter ? StrokeWidth * 3.8 : StrokeWidth,
                    1.0,
                    36.0);
                float opacity = ActiveTool == InkToolKind.Highlighter ? 0.36f : 1.0f;

                var stroke = new InkStroke(
                    Guid.CreateVersion7(),
                    ActiveTool,
                    ActiveColorHex,
                    width,
                    _activePoints.ToList(),
                    PageIndex,
                    opacity);

                IReadOnlyList<InkStroke> current = CurrentStrokes();
                PushUndoSnapshot(current);
                var next = new List<InkStroke>(current.Count + 1);
                next.AddRange(current);
                next.Add(stroke);

                _activePoints.Clear();
                CommitStrokeList(next);
            }
            else
            {
                _activePoints.Clear();
                InvalidateVisual();
            }
        }
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);

        Size boundsSize = Bounds.Size;
        if (boundsSize.Width <= 1 || boundsSize.Height <= 1)
        {
            return;
        }

        bool isDarkTheme = ActualThemeVariant == ThemeVariant.Dark;

        if (DrawPaperBackground)
        {
            RenderPaperBackground(context, boundsSize, isDarkTheme);
        }

        IReadOnlyList<InkStroke> pageStrokes = GetCurrentPageStrokes();
        foreach (InkStroke stroke in pageStrokes)
        {
            RenderCompletedStroke(context, stroke, boundsSize, isDarkTheme);
        }

        if (_isDrawingStroke && _activePoints.Count > 0)
        {
            float previewWidth = (float)Math.Clamp(
                ActiveTool == InkToolKind.Highlighter ? StrokeWidth * 3.8 : StrokeWidth,
                1.0,
                36.0);
            float previewOpacity = ActiveTool == InkToolKind.Highlighter ? 0.36f : 1.0f;
            var previewStroke = new InkStroke(
                Guid.Empty,
                ActiveTool,
                ActiveColorHex,
                previewWidth,
                _activePoints,
                PageIndex,
                previewOpacity);
            RenderStrokeUncached(context, previewStroke, boundsSize, isDarkTheme);
        }
    }

    private void RenderPaperBackground(DrawingContext context, Size size, bool isDarkTheme)
    {
        Color paperBg = isDarkTheme ? Color.Parse("#151A24") : Color.Parse("#FFFFFF");
        context.FillRectangle(new SolidColorBrush(paperBg), new Rect(size));

        if (PaperStyle == CanvasPaperStyle.Blank)
        {
            return;
        }

        Color lineColor = isDarkTheme ? Color.Parse("#242C3D") : Color.Parse("#E2E8F0");
        var linePen = new Pen(new SolidColorBrush(lineColor), 1.0);

        if (PaperStyle == CanvasPaperStyle.Ruled)
        {
            double step = 30.0;
            for (double y = step; y < size.Height; y += step)
            {
                context.DrawLine(linePen, new Point(0, y), new Point(size.Width, y));
            }

            Color marginColor = isDarkTheme ? Color.Parse("#4C1D24") : Color.Parse("#FECACA");
            var marginPen = new Pen(new SolidColorBrush(marginColor), 1.2);
            double marginX = Math.Min(54.0, size.Width * 0.12);
            context.DrawLine(marginPen, new Point(marginX, 0), new Point(marginX, size.Height));
        }
        else if (PaperStyle == CanvasPaperStyle.Grid)
        {
            double step = 24.0;
            for (double x = step; x < size.Width; x += step)
            {
                context.DrawLine(linePen, new Point(x, 0), new Point(x, size.Height));
            }

            for (double y = step; y < size.Height; y += step)
            {
                context.DrawLine(linePen, new Point(0, y), new Point(size.Width, y));
            }
        }
        else if (PaperStyle == CanvasPaperStyle.Dotted)
        {
            Color dotColor = isDarkTheme ? Color.Parse("#334155") : Color.Parse("#CBD5E1");
            var dotBrush = new SolidColorBrush(dotColor);
            double step = 22.0;
            for (double y = step; y < size.Height; y += step)
            {
                for (double x = step; x < size.Width; x += step)
                {
                    context.DrawEllipse(dotBrush, null, new Point(x, y), 1.15, 1.15);
                }
            }
        }
    }

    private void RenderCompletedStroke(DrawingContext context, InkStroke stroke, Size boundsSize, bool isDarkTheme)
    {
        Color color = ResolveInkColor(stroke.ColorHex, isDarkTheme);
        if (stroke.Tool == InkToolKind.Highlighter)
        {
            var brush = new SolidColorBrush(color, stroke.Opacity);
            double scaledWidth = stroke.BaseWidth * GetWidthScale(boundsSize);
            var pen = new Pen(brush, scaledWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            Geometry geo = GetOrBuildCachedGeometry(stroke, boundsSize, isRibbon: false);
            context.DrawGeometry(null, pen, geo);
            return;
        }

        Geometry ribbon = GetOrBuildCachedGeometry(stroke, boundsSize, isRibbon: true);
        context.DrawGeometry(new SolidColorBrush(color, stroke.Opacity), null, ribbon);
    }

    private void RenderStrokeUncached(DrawingContext context, InkStroke stroke, Size boundsSize, bool isDarkTheme)
    {
        Color color = ResolveInkColor(stroke.ColorHex, isDarkTheme);
        if (stroke.Tool == InkToolKind.Highlighter)
        {
            var brush = new SolidColorBrush(color, stroke.Opacity);
            double scaledWidth = stroke.BaseWidth * GetWidthScale(boundsSize);
            var pen = new Pen(brush, scaledWidth, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            Geometry geo = BuildSmoothPolylineGeometry(stroke.Points, boundsSize);
            context.DrawGeometry(null, pen, geo);
            return;
        }

        Geometry ribbon = BuildVariableWidthRibbonGeometry(stroke, boundsSize);
        context.DrawGeometry(new SolidColorBrush(color, stroke.Opacity), null, ribbon);
    }

    private Geometry GetOrBuildCachedGeometry(InkStroke stroke, Size boundsSize, bool isRibbon)
    {
        if (stroke.Id != Guid.Empty &&
            _geometryCache.TryGetValue(stroke.Id, out (Size Size, string Color, double Width, Geometry Geo) cached) &&
            Math.Abs(cached.Size.Width - boundsSize.Width) < 0.5 &&
            Math.Abs(cached.Size.Height - boundsSize.Height) < 0.5 &&
            cached.Width == stroke.BaseWidth)
        {
            return cached.Geo;
        }

        Geometry geo = isRibbon
            ? BuildVariableWidthRibbonGeometry(stroke, boundsSize)
            : BuildSmoothPolylineGeometry(stroke.Points, boundsSize);

        if (stroke.Id != Guid.Empty)
        {
            _geometryCache[stroke.Id] = (boundsSize, stroke.ColorHex, stroke.BaseWidth, geo);
        }

        return geo;
    }

    private Geometry BuildSmoothPolylineGeometry(IReadOnlyList<InkPoint> points, Size boundsSize)
    {
        var geometry = new StreamGeometry();
        if (points.Count == 0)
        {
            return geometry;
        }

        using StreamGeometryContext ctx = geometry.Open();
        Point first = ToScreenPoint(points[0], boundsSize);
        ctx.BeginFigure(first, isFilled: false);

        if (points.Count == 1)
        {
            ctx.LineTo(new Point(first.X + 0.2, first.Y + 0.2));
            ctx.EndFigure(isClosed: false);
            return geometry;
        }

        for (int i = 1; i < points.Count - 1; i++)
        {
            Point p1 = ToScreenPoint(points[i], boundsSize);
            Point p2 = ToScreenPoint(points[i + 1], boundsSize);
            var mid = new Point((p1.X + p2.X) * 0.5, (p1.Y + p2.Y) * 0.5);
            ctx.QuadraticBezierTo(p1, mid);
        }

        Point last = ToScreenPoint(points[^1], boundsSize);
        ctx.LineTo(last);
        ctx.EndFigure(isClosed: false);
        return geometry;
    }

    private Geometry BuildVariableWidthRibbonGeometry(InkStroke stroke, Size boundsSize)
    {
        IReadOnlyList<InkPoint> raw = stroke.Points;
        if (raw.Count == 0)
        {
            return new StreamGeometry();
        }

        double widthScale = GetWidthScale(boundsSize);
        double baseWidth = Math.Max(0.8, stroke.BaseWidth * widthScale);

        if (raw.Count == 1)
        {
            Point c = ToScreenPoint(raw[0], boundsSize);
            double r = ComputeHalfRadius(baseWidth, raw[0].Pressure, stroke.Tool);
            return new EllipseGeometry(new Rect(c.X - r, c.Y - r, r * 2, r * 2));
        }

        int count = raw.Count;
        var screenPts = new Point[count];
        var radii = new double[count];

        for (int i = 0; i < count; i++)
        {
            screenPts[i] = ToScreenPoint(raw[i], boundsSize);
            radii[i] = ComputeHalfRadius(baseWidth, raw[i].Pressure, stroke.Tool);
        }

        var leftSide = new Point[count];
        var rightSide = new Point[count];

        for (int i = 0; i < count; i++)
        {
            Point prev = screenPts[Math.Max(0, i - 1)];
            Point next = screenPts[Math.Min(count - 1, i + 1)];
            double dx = next.X - prev.X;
            double dy = next.Y - prev.Y;
            double len = Math.Sqrt(dx * dx + dy * dy);

            double nx;
            double ny;
            if (len < 0.001)
            {
                nx = 0;
                ny = -1;
            }
            else
            {
                nx = -dy / len;
                ny = dx / len;
            }

            if (stroke.Tool == InkToolKind.Calligraphy)
            {
                // Chisel-nib calligraphy angle (~35 deg) blends slant into perpendicular normal
                const double nibNx = -0.5736;
                const double nibNy = 0.8192;
                nx = (nx * 0.45) + (nibNx * 0.55);
                ny = (ny * 0.45) + (nibNy * 0.55);
                double nLen = Math.Sqrt(nx * nx + ny * ny);
                if (nLen > 0.001)
                {
                    nx /= nLen;
                    ny /= nLen;
                }
            }

            double r = radii[i];
            leftSide[i] = new Point(screenPts[i].X + (nx * r), screenPts[i].Y + (ny * r));
            rightSide[i] = new Point(screenPts[i].X - (nx * r), screenPts[i].Y - (ny * r));
        }

        var geometry = new StreamGeometry();
        using StreamGeometryContext ctx = geometry.Open();

        // Rounded start cap via quadratic arc + smooth left contour + rounded end cap + right contour
        ctx.BeginFigure(leftSide[0], isFilled: true);

        for (int i = 1; i < count - 1; i++)
        {
            var mid = new Point(
                (leftSide[i].X + leftSide[i + 1].X) * 0.5,
                (leftSide[i].Y + leftSide[i + 1].Y) * 0.5);
            ctx.QuadraticBezierTo(leftSide[i], mid);
        }

        ctx.LineTo(leftSide[count - 1]);

        // Round end cap
        double endCapOffset = radii[count - 1] * 1.1;
        double endDx = screenPts[count - 1].X - screenPts[Math.Max(0, count - 2)].X;
        double endDy = screenPts[count - 1].Y - screenPts[Math.Max(0, count - 2)].Y;
        double endLen = Math.Sqrt(endDx * endDx + endDy * endDy);
        if (endLen > 0.001)
        {
            var endTip = new Point(
                screenPts[count - 1].X + ((endDx / endLen) * endCapOffset),
                screenPts[count - 1].Y + ((endDy / endLen) * endCapOffset));
            ctx.QuadraticBezierTo(endTip, rightSide[count - 1]);
        }
        else
        {
            ctx.LineTo(rightSide[count - 1]);
        }

        for (int i = count - 2; i >= 1; i--)
        {
            var mid = new Point(
                (rightSide[i].X + rightSide[i - 1].X) * 0.5,
                (rightSide[i].Y + rightSide[i - 1].Y) * 0.5);
            ctx.QuadraticBezierTo(rightSide[i], mid);
        }

        ctx.LineTo(rightSide[0]);

        // Round start cap back to leftSide[0]
        double startCapOffset = radii[0] * 1.1;
        double startDx = screenPts[0].X - screenPts[Math.Min(count - 1, 1)].X;
        double startDy = screenPts[0].Y - screenPts[Math.Min(count - 1, 1)].Y;
        double startLen = Math.Sqrt(startDx * startDx + startDy * startDy);
        if (startLen > 0.001)
        {
            var startTip = new Point(
                screenPts[0].X + ((startDx / startLen) * startCapOffset),
                screenPts[0].Y + ((startDy / startLen) * startCapOffset));
            ctx.QuadraticBezierTo(startTip, leftSide[0]);
        }

        ctx.EndFigure(isClosed: true);
        return geometry;
    }

    private static double ComputeHalfRadius(double baseWidth, float pressure, InkToolKind tool)
    {
        double clampedP = Math.Clamp(pressure, 0.12f, 1.0f);
        double factor = tool == InkToolKind.Calligraphy
            ? 0.40 + (1.45 * Math.Pow(clampedP, 0.80))
            : 0.35 + (1.30 * Math.Pow(clampedP, 0.85));
        return Math.Max(0.45, baseWidth * factor * 0.5);
    }

    private void EraseAtScreenPoint(Point screenPos)
    {
        Size boundsSize = Bounds.Size;
        if (boundsSize.Width <= 1 || boundsSize.Height <= 1)
        {
            return;
        }

        double eraserRadius = Math.Max(10.0, StrokeWidth * 3.2);
        int targetPage = PageIndex;
        IReadOnlyList<InkStroke> current = CurrentStrokes();
        var kept = new List<InkStroke>(current.Count);
        bool removedAny = false;

        foreach (InkStroke stroke in current)
        {
            if (stroke.PageIndex != targetPage)
            {
                kept.Add(stroke);
                continue;
            }

            if (HitTestsStroke(stroke, screenPos, eraserRadius, boundsSize))
            {
                removedAny = true;
                _geometryCache.Remove(stroke.Id);
            }
            else
            {
                kept.Add(stroke);
            }
        }

        if (removedAny)
        {
            _eraseMutatedThisDrag = true;
            InkCanvasData baseData = EnsureInkData();
            InkCanvasData updated = baseData with { Strokes = kept };
            InkData = updated;
            InvalidateVisual();
        }
    }

    private bool HitTestsStroke(InkStroke stroke, Point point, double radius, Size boundsSize)
    {
        double hitRadius = radius + (stroke.BaseWidth * GetWidthScale(boundsSize) * 0.5);
        double hitRadiusSq = hitRadius * hitRadius;
        IReadOnlyList<InkPoint> pts = stroke.Points;
        if (pts.Count == 0)
        {
            return false;
        }

        Point prev = ToScreenPoint(pts[0], boundsSize);
        if (DistanceSquared(prev, point) <= hitRadiusSq)
        {
            return true;
        }

        for (int i = 1; i < pts.Count; i++)
        {
            Point curr = ToScreenPoint(pts[i], boundsSize);
            if (PointToSegmentDistanceSquared(point, prev, curr) <= hitRadiusSq)
            {
                return true;
            }

            prev = curr;
        }

        return false;
    }

    private static double PointToSegmentDistanceSquared(Point p, Point a, Point b)
    {
        double vx = b.X - a.X;
        double vy = b.Y - a.Y;
        double lenSq = (vx * vx) + (vy * vy);
        if (lenSq <= 0.0001)
        {
            return DistanceSquared(p, a);
        }

        double t = (((p.X - a.X) * vx) + ((p.Y - a.Y) * vy)) / lenSq;
        t = Math.Clamp(t, 0.0, 1.0);
        double projX = a.X + (t * vx);
        double projY = a.Y + (t * vy);
        double dx = p.X - projX;
        double dy = p.Y - projY;
        return (dx * dx) + (dy * dy);
    }

    private static double DistanceSquared(Point a, Point b)
    {
        double dx = a.X - b.X;
        double dy = a.Y - b.Y;
        return (dx * dx) + (dy * dy);
    }

    private void AppendSample(Point screenPoint, float pressure)
    {
        Size size = Bounds.Size;
        if (NormalizedCoordinates)
        {
            float nx = (float)Math.Clamp(screenPoint.X / Math.Max(1.0, size.Width), 0.0, 1.0);
            float ny = (float)Math.Clamp(screenPoint.Y / Math.Max(1.0, size.Height), 0.0, 1.0);
            _activePoints.Add(new InkPoint(nx, ny, pressure));
            return;
        }

        InkCanvasData data = EnsureInkData();
        double logicalW = data.CanvasWidth > 0 ? data.CanvasWidth : InkCanvasData.DefaultCanvasWidth;
        double logicalH = data.CanvasHeight > 0 ? data.CanvasHeight : InkCanvasData.DefaultCanvasHeight;
        float lx = (float)Math.Clamp((screenPoint.X / Math.Max(1.0, size.Width)) * logicalW, 0.0, logicalW);
        float ly = (float)Math.Clamp((screenPoint.Y / Math.Max(1.0, size.Height)) * logicalH, 0.0, logicalH);
        _activePoints.Add(new InkPoint(lx, ly, pressure));
    }

    private Point ToScreenPoint(InkPoint pt, Size boundsSize)
    {
        if (NormalizedCoordinates)
        {
            return new Point(pt.X * boundsSize.Width, pt.Y * boundsSize.Height);
        }

        InkCanvasData? data = InkData;
        double logicalW = data is { CanvasWidth: > 0 } ? data.CanvasWidth : InkCanvasData.DefaultCanvasWidth;
        double logicalH = data is { CanvasHeight: > 0 } ? data.CanvasHeight : InkCanvasData.DefaultCanvasHeight;
        return new Point(
            (pt.X / logicalW) * boundsSize.Width,
            (pt.Y / logicalH) * boundsSize.Height);
    }

    private double GetWidthScale(Size boundsSize)
    {
        if (NormalizedCoordinates)
        {
            return Math.Clamp(boundsSize.Width / 820.0, 0.45, 2.2);
        }

        InkCanvasData? data = InkData;
        double logicalW = data is { CanvasWidth: > 0 } ? data.CanvasWidth : InkCanvasData.DefaultCanvasWidth;
        return Math.Clamp(boundsSize.Width / logicalW, 0.45, 2.0);
    }

    private static float ExtractPressure(PointerPoint point, PointerType pointerType, double speedPxPerMs)
    {
        float raw = point.Properties.Pressure;
        if (pointerType == PointerType.Pen && raw > 0.001f)
        {
            return Math.Clamp(raw, 0.08f, 1.0f);
        }

        if (raw > 0.001f && raw <= 1.0f && pointerType != PointerType.Mouse)
        {
            return Math.Clamp(raw, 0.12f, 1.0f);
        }

        // Natural speed-modulated weight when using PC mouse or finger touch without pressure sensors
        float speedFactor = (float)Math.Clamp(0.66 - (speedPxPerMs * 0.14), 0.34, 0.68);
        return speedFactor;
    }

    private Color ResolveInkColor(string colorHex, bool isDarkTheme)
    {
        if (DrawPaperBackground && isDarkTheme &&
            (string.Equals(colorHex, "#1E293B", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(colorHex, "#0F172A", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(colorHex, "#000000", StringComparison.OrdinalIgnoreCase)))
        {
            return Color.Parse("#F1F5F9");
        }

        if (!DrawPaperBackground &&
            (string.Equals(colorHex, "#F1F5F9", StringComparison.OrdinalIgnoreCase) ||
             string.Equals(colorHex, "#FFFFFF", StringComparison.OrdinalIgnoreCase)))
        {
            return Color.Parse("#1E293B");
        }

        return Color.TryParse(colorHex, out Color parsed) ? parsed : Color.Parse("#1E293B");
    }

    private IReadOnlyList<InkStroke> CurrentStrokes() =>
        InkData?.Strokes ?? [];

    private IReadOnlyList<InkStroke> GetCurrentPageStrokes()
    {
        IReadOnlyList<InkStroke> all = CurrentStrokes();
        int targetPage = PageIndex;
        if (all.Count == 0)
        {
            return all;
        }

        return all.Where(s => s.PageIndex == targetPage).ToList();
    }

    private InkCanvasData EnsureInkData()
    {
        if (InkData is { } existing)
        {
            return existing;
        }

        return NormalizedCoordinates
            ? InkCanvasData.CreateForPdf()
            : InkCanvasData.CreateDefaultCanvas(PaperStyle);
    }

    private void PushUndoSnapshot(IReadOnlyList<InkStroke> snapshot)
    {
        _undoStack.Push(snapshot.ToList());
        _redoStack.Clear();
    }

    private void CommitStrokeList(IReadOnlyList<InkStroke> strokes)
    {
        InkCanvasData baseData = EnsureInkData();
        InkCanvasData updated = baseData with { Strokes = strokes };
        InkData = updated;
        NotifyInkDataChanged(updated);
    }

    private void NotifyInkDataChanged(InkCanvasData? data = null)
    {
        InkCanvasData current = data ?? EnsureInkData();
        HistoryStateChanged?.Invoke();
        InkCommitted?.Invoke(current);
        InvalidateVisual();
    }
}
