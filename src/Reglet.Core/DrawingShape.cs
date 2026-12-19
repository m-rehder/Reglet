namespace Reglet;

/// <summary>The kind of a <see cref="DrawingShape"/> (ADR-0022).</summary>
public enum ShapeKind
{
    /// <summary>A straight line from the top left to the bottom right corner of the bounding box.</summary>
    Line,

    /// <summary>A rectangle.</summary>
    Rectangle,

    /// <summary>A rectangle with rounded corners.</summary>
    RoundRectangle,

    /// <summary>An ellipse (a circle for equal width and height).</summary>
    Ellipse,

    /// <summary>A free path of <see cref="ShapePathStep"/>s.</summary>
    Freeform,

    /// <summary>A rectangle that holds paragraphs.</summary>
    TextBox,
}

/// <summary>The dash pattern of the outline of a shape.</summary>
public enum ShapeDash
{
    /// <summary>A continuous line.</summary>
    Solid,

    /// <summary>Dashes.</summary>
    Dash,

    /// <summary>Dots.</summary>
    Dot,
}

/// <summary>The mark at an end of a line or an open path, as Word (<c>a:headEnd</c>, <c>a:tailEnd</c>) and LibreOffice draw it.</summary>
public enum ShapeArrow
{
    /// <summary>No mark: the line ends plainly.</summary>
    None,

    /// <summary>A filled triangle.</summary>
    Triangle,

    /// <summary>A filled arrowhead with a notch at its back.</summary>
    Stealth,

    /// <summary>A filled diamond.</summary>
    Diamond,

    /// <summary>A filled circle.</summary>
    Oval,

    /// <summary>An open arrowhead: two strokes.</summary>
    Open,
}

/// <summary>
/// The width or length of an arrowhead relative to the line, as Word's <c>w</c> and <c>len</c> (<c>sm</c>, <c>med</c>,
/// <c>lg</c>): two, three or five times the line width.
/// </summary>
public enum ShapeArrowSize
{
    /// <summary>Medium: three times the line width (the default).</summary>
    Medium,

    /// <summary>Small: twice the line width.</summary>
    Small,

    /// <summary>Large: five times the line width.</summary>
    Large,
}

/// <summary>The command of a <see cref="ShapePathStep"/>.</summary>
public enum ShapePathCommand
{
    /// <summary>Starts a new sub path at the point.</summary>
    MoveTo,

    /// <summary>A straight line to the point.</summary>
    LineTo,

    /// <summary>A cubic Bézier curve to the point with two control points.</summary>
    CubicTo,

    /// <summary>Closes the current sub path; the points are ignored.</summary>
    Close,
}

/// <summary>
/// One step of the path of a freeform. Coordinates are measured from the top left corner of the
/// bounding box of the shape.
/// </summary>
/// <param name="Command">The command.</param>
/// <param name="X">The x coordinate of the end point.</param>
/// <param name="Y">The y coordinate of the end point.</param>
/// <param name="X1">The x coordinate of the first control point (<see cref="ShapePathCommand.CubicTo"/>).</param>
/// <param name="Y1">The y coordinate of the first control point.</param>
/// <param name="X2">The x coordinate of the second control point.</param>
/// <param name="Y2">The y coordinate of the second control point.</param>
public readonly record struct ShapePathStep(
    ShapePathCommand Command, Length X, Length Y, Length X1 = default, Length Y1 = default, Length X2 = default, Length Y2 = default);

/// <summary>
/// A vector shape or a text box (ADR-0022), inline or anchored like an <see cref="ImageBlock"/>. In
/// version 1 the fill is a solid color; a text box holds paragraphs, headings, form fields, lists and tables.
/// </summary>
public sealed class DrawingShape : Block
{
    private Length _outlineWidth = Length.FromPoints(1);

    /// <summary>Creates a shape.</summary>
    /// <param name="kind">The kind.</param>
    /// <param name="width">The width of the bounding box (may be zero for a vertical line).</param>
    /// <param name="height">The height of the bounding box (may be zero for a horizontal line).</param>
    /// <param name="content">
    /// The paragraphs, headings, form fields, lists and tables of a <see cref="ShapeKind.TextBox"/>; the label of a
    /// <see cref="ShapeKind.Line"/> or <see cref="ShapeKind.Freeform"/> (paragraphs, headings and form fields), or null; null
    /// for another kind.
    /// </param>
    /// <param name="path">The steps of a <see cref="ShapeKind.Freeform"/>; null for another kind.</param>
    /// <exception cref="ArgumentOutOfRangeException">The kind is unknown or a size is negative or not finite.</exception>
    /// <exception cref="ArgumentException">
    /// Both sizes are zero (or one is zero for a kind other than a line), content or a path is given for
    /// the wrong kind or missing, or the content has a block other than a paragraph or heading.
    /// </exception>
    public DrawingShape(
        ShapeKind kind, Length width, Length height,
        IEnumerable<Block>? content = null, IEnumerable<ShapePathStep>? path = null)
    {
        if (!Enum.IsDefined(kind))
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown shape kind.");
        }

        CheckSize(width, nameof(width));
        CheckSize(height, nameof(height));
        var flat = width.Points == 0 || height.Points == 0;
        if (width.Points == 0 && height.Points == 0 || flat && kind != ShapeKind.Line)
        {
            throw new ArgumentException("Only a line may have a size of zero in one direction.");
        }

        if (kind == ShapeKind.TextBox ? content is null : content is not null && kind is not (ShapeKind.Line or ShapeKind.Freeform))
        {
            throw new ArgumentException("A text box needs content; only a line or freeform may have it as a label.", nameof(content));
        }

        if ((path is not null) != (kind == ShapeKind.Freeform))
        {
            throw new ArgumentException("Only a freeform has a path, and a freeform needs it.", nameof(path));
        }

        Kind = kind;
        Width = width;
        Height = height;
        if (content is not null)
        {
            Content = ModelCollections.Snapshot(content, nameof(content));
            // A form field in a text box places it in a positioned area (ADR-0051).
            // A text box holds lists and tables too (Word's and LibreOffice's templates put tables in boxes); a label does not.
            if (kind == ShapeKind.TextBox ? !TextBoxContent.Holds(Content) : Content.Any(block => block is not (Paragraph or Heading or FormField)))
            {
                throw new ArgumentException("A text box holds paragraphs, headings, form fields, and lists and tables of them only; a label paragraphs, headings and form fields.", nameof(content));
            }
        }

        if (path is not null)
        {
            Path = ModelCollections.Snapshot(path, nameof(path));
            if (Path.Count == 0 || Path[0].Command != ShapePathCommand.MoveTo
                || Path.Any(step => !Enum.IsDefined(step.Command)
                    || !double.IsFinite(step.X.Points) || !double.IsFinite(step.Y.Points)
                    || !double.IsFinite(step.X1.Points) || !double.IsFinite(step.Y1.Points)
                    || !double.IsFinite(step.X2.Points) || !double.IsFinite(step.Y2.Points)))
            {
                throw new ArgumentException("A path starts with MoveTo and has finite coordinates.", nameof(path));
            }
        }
    }

    /// <summary>The kind of the shape.</summary>
    public ShapeKind Kind { get; }

    /// <summary>The width of the bounding box.</summary>
    public Length Width { get; }

    /// <summary>The height of the bounding box.</summary>
    public Length Height { get; }

    /// <summary>
    /// The paragraphs of a text box, or the label of a line or freeform: text centred on the middle of its bounding box, as
    /// LibreOffice draws the text of a connector. Null for a shape without text.
    /// </summary>
    public IReadOnlyList<Block>? Content { get; }

    /// <summary>The path of a freeform; null for another kind.</summary>
    public IReadOnlyList<ShapePathStep>? Path { get; }

    /// <summary>The fill color; null means no fill.</summary>
    public Color? Fill { get; init; }

    /// <summary>The outline color; null means no outline.</summary>
    public Color? Outline { get; init; }

    /// <summary>The outline width (default one point).</summary>
    /// <exception cref="ArgumentOutOfRangeException">The width is not positive or not finite.</exception>
    public Length OutlineWidth
    {
        get => _outlineWidth;
        init
        {
            if (!double.IsFinite(value.Points) || value.Points <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(OutlineWidth), "The outline width must be positive.");
            }

            _outlineWidth = value;
        }
    }

    /// <summary>The dash pattern of the outline.</summary>
    public ShapeDash Dash { get; init; } = ShapeDash.Solid;

    /// <summary>
    /// The mark at the start of a <see cref="ShapeKind.Line"/> (its top left end) or of an open <see cref="ShapeKind.Freeform"/>
    /// (its first point); other kinds draw none.
    /// </summary>
    public ShapeArrow StartArrow { get; init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(StartArrow)); }

    /// <summary>The mark at the end of a line (its bottom right end) or of an open freeform (its last point).</summary>
    public ShapeArrow EndArrow { get; init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(EndArrow)); }

    /// <summary>The width of the start mark across the line.</summary>
    public ShapeArrowSize StartArrowWidth { get; init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(StartArrowWidth)); }

    /// <summary>The length of the start mark along the line.</summary>
    public ShapeArrowSize StartArrowLength { get; init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(StartArrowLength)); }

    /// <summary>The width of the end mark across the line.</summary>
    public ShapeArrowSize EndArrowWidth { get; init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(EndArrowWidth)); }

    /// <summary>The length of the end mark along the line.</summary>
    public ShapeArrowSize EndArrowLength { get; init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(EndArrowLength)); }

    /// <summary>Where the label (<see cref="Content"/> of a line or freeform) stands across its bounding box: centred by default.</summary>
    public HorizontalFloatAlignment LabelHorizontalAlignment
    {
        get;
        init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(LabelHorizontalAlignment));
    } = HorizontalFloatAlignment.Center;

    /// <summary>Where the label stands up and down its bounding box: centred by default.</summary>
    public VerticalFloatAlignment LabelVerticalAlignment
    {
        get;
        init => field = Enum.IsDefined(value) ? value : throw new ArgumentOutOfRangeException(nameof(LabelVerticalAlignment));
    } = VerticalFloatAlignment.Center;

    /// <summary>
    /// Moves the label from its aligned place to the right (negative: to the left), as the padding of LibreOffice's text area
    /// does; it may move the label outside the box.
    /// </summary>
    public Length LabelOffsetX { get; init => field = double.IsFinite(value.Points) ? value : throw new ArgumentOutOfRangeException(nameof(LabelOffsetX)); }

    /// <summary>Moves the label from its aligned place down (negative: up).</summary>
    public Length LabelOffsetY { get; init => field = double.IsFinite(value.Points) ? value : throw new ArgumentOutOfRangeException(nameof(LabelOffsetY)); }

    /// <summary>Whether the label stands elsewhere than on the middle of the box.</summary>
    internal bool HasLabelPlacement => LabelHorizontalAlignment != HorizontalFloatAlignment.Center || LabelVerticalAlignment != VerticalFloatAlignment.Center
        || LabelOffsetX.Points != 0 || LabelOffsetY.Points != 0;

    /// <summary>Rotation in degrees, clockwise.</summary>
    public double Rotation { get; init; }

    /// <summary>Wrapping of the text; <see cref="ImageWrap.None"/> is inline.</summary>
    public ImageWrap Wrap { get; init; } = ImageWrap.None;

    /// <summary>What <see cref="OffsetX"/> or <see cref="HorizontalAlignment"/> of a floating object counts from; the column by default.</summary>
    public HorizontalAnchor HorizontalRelativeTo { get; init; }

    /// <summary>What <see cref="OffsetY"/> or <see cref="VerticalAlignment"/> of a floating object counts from; the paragraph by default.</summary>
    public VerticalAnchor VerticalRelativeTo { get; init; }

    /// <summary>Aligns a floating object within <see cref="HorizontalRelativeTo"/>; when set, <see cref="OffsetX"/> is ignored.</summary>
    public HorizontalFloatAlignment? HorizontalAlignment { get; init; }

    /// <summary>
    /// Aligns a floating object within <see cref="VerticalRelativeTo"/>; when set, <see cref="OffsetY"/> is ignored. The PDF writer
    /// aligns within the page or the margin; relative to the paragraph or line it places the object at the top.
    /// </summary>
    public VerticalFloatAlignment? VerticalAlignment { get; init; }

    /// <summary>Horizontal offset of an anchored shape; null means 0.</summary>
    public Length? OffsetX { get; init; }

    /// <summary>Vertical offset of an anchored shape; null means 0.</summary>
    public Length? OffsetY { get; init; }

    /// <summary>Alternative text for accessibility.</summary>
    public string? AltText { get; init; }

    /// <summary>
    /// The space between the edge of a <see cref="ShapeKind.TextBox"/> and its text. Null means the default of the
    /// format written: Word's 0.1 in left and right and 0.05 in top and bottom in DOCX and RTF, 0.14 cm (4 pt) in ODT and PDF.
    /// The readers set it as the source means it, so a text box keeps the room for its text across formats.
    /// </summary>
    public PageMargins? TextInsets { get; init; }

    /// <summary>
    /// Whether a <see cref="ShapeKind.TextBox"/> grows with its text: <see cref="Height"/> is then the least height and the
    /// box is as tall as its text needs (ODT fo:min-height, DOCX a:spAutoFit). Without it the text is cut off at the height.
    /// </summary>
    public bool GrowsWithText { get; init; }

    private static void CheckSize(Length size, string name)
    {
        if (!double.IsFinite(size.Points) || size.Points < 0)
        {
            throw new ArgumentOutOfRangeException(name, "A size must be finite and not negative.");
        }
    }
}
