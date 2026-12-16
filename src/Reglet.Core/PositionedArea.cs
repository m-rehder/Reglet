namespace Reglet;

/// <summary>
/// A block of fixed size in the text flow whose shapes and text boxes are placed by hand (ADR-0048): each item's
/// <see cref="DrawingShape.OffsetX"/> and <see cref="DrawingShape.OffsetY"/> are the position of its top left corner in
/// the area. The area takes exactly its height in the flow; the text of a text box sits at its place without an inset,
/// and what does not fit is clipped. The other placement properties of the items (wrap, anchors, alignment) are not
/// used. With a <see cref="Wrap"/> the whole area floats like a <see cref="DrawingShape"/>. A form with a fixed grid is built from such areas, with tables that grow with the data between them.
/// </summary>
public sealed class PositionedArea : Block, IShapeGroup
{
    /// <summary>The most items in one area.</summary>
    public const int MaxItems = 1000;

    private IReadOnlyList<PlacedShape>? _shapes;

    /// <summary>Creates a positioned area.</summary>
    /// <param name="width">The width of the area; positive.</param>
    /// <param name="height">The height of the area; positive.</param>
    /// <param name="items">The shapes and text boxes, drawn in this order; their offsets are not negative.</param>
    /// <exception cref="ArgumentException">The size is not positive, there are more than <see cref="MaxItems"/> items, or an offset is negative.</exception>
    public PositionedArea(Length width, Length height, IEnumerable<DrawingShape> items)
    {
        if (!double.IsFinite(width.Points) || !double.IsFinite(height.Points) || width.Points <= 0 || height.Points <= 0)
        {
            throw new ArgumentException("The size of a positioned area must be finite and positive.");
        }

        Width = width;
        Height = height;
        Items = ModelCollections.Snapshot(items, nameof(items));
        if (Items.Count > MaxItems)
        {
            throw new ArgumentException($"A positioned area has at most {MaxItems} items.", nameof(items));
        }

        if (Items.Any(item => item.OffsetX?.Points < 0 || item.OffsetY?.Points < 0 || !double.IsFinite(item.OffsetX?.Points ?? 0) || !double.IsFinite(item.OffsetY?.Points ?? 0)))
        {
            throw new ArgumentException("The offsets of an item are finite and not negative.", nameof(items));
        }
    }

    /// <summary>The width of the area.</summary>
    public Length Width { get; }

    /// <summary>The height of the area; the space it takes in the flow.</summary>
    public Length Height { get; }

    /// <summary>The shapes and text boxes, in drawing order.</summary>
    public IReadOnlyList<DrawingShape> Items { get; }

    /// <summary>Alternative text for accessibility.</summary>
    public string? AltText { get; init; }

    /// <summary>Wrapping of the text around a floating area; <see cref="ImageWrap.None"/> stands in the text flow.</summary>
    public ImageWrap Wrap { get; init; } = ImageWrap.None;

    /// <summary>What <see cref="OffsetX"/> or <see cref="HorizontalAlignment"/> of a floating area counts from; the column by default.</summary>
    public HorizontalAnchor HorizontalRelativeTo { get; init; }

    /// <summary>What <see cref="OffsetY"/> or <see cref="VerticalAlignment"/> of a floating area counts from; the paragraph by default.</summary>
    public VerticalAnchor VerticalRelativeTo { get; init; }

    /// <summary>Aligns a floating area within <see cref="HorizontalRelativeTo"/>; when set, <see cref="OffsetX"/> is ignored.</summary>
    public HorizontalFloatAlignment? HorizontalAlignment { get; init; }

    /// <summary>Aligns a floating area within <see cref="VerticalRelativeTo"/>; when set, <see cref="OffsetY"/> is ignored.</summary>
    public VerticalFloatAlignment? VerticalAlignment { get; init; }

    /// <summary>Horizontal offset of a floating area; null means 0.</summary>
    public Length? OffsetX { get; init; }

    /// <summary>Vertical offset of a floating area; null means 0.</summary>
    public Length? OffsetY { get; init; }

    IReadOnlyList<PlacedShape> IShapeGroup.Shapes
        => _shapes ??= [.. Items.Select(item => new PlacedShape(item, item.OffsetX ?? Length.Zero, item.OffsetY ?? Length.Zero))];

    bool IShapeGroup.IsFigure => false;

    FloatPlacement IShapeGroup.Placement => new(HorizontalRelativeTo, VerticalRelativeTo, HorizontalAlignment, VerticalAlignment, OffsetX, OffsetY);
}
