# ADR-0048: Positioned areas

Status: Accepted (2026-12-02)

## Context

A form with a fixed grid (an address in the window of an envelope, boxes for figures, a pre-printed layout) needs text
and shapes at fixed places, with the flowing text and tables before and after them. Floating text boxes
(`DrawingShape` with a wrap, ADR-0038) are placed exactly, but each block-level float carries an empty anchor paragraph
in the flow, as Word stores a shape in a paragraph of its own (19.2 pt at the default font). Several boxes move each
other and everything after them; a grid cannot be built from them.

## Decision

- **A block `PositionedArea(width, height, items)`**: a box of fixed size in the flow whose items are `DrawingShape`s.
  An item's `OffsetX`/`OffsetY` are the position of its top left corner in the area (not negative); its other placement
  properties (wrap, anchors, alignment) are not used. At most 1000 items; an empty area is allowed (a fixed gap).
- **The writers place it as a diagram (ADR-0030).** A diagram and an area are both a box of placed shapes (an internal
  `IShapeGroup`); the writers handle both on one path. An area differs where it is text rather than a figure: its
  text boxes have no inset (the text sits where it is placed, as in a browser), it takes exactly its height (no space
  after it), and in a tagged PDF it is a `Div`, not a `Figure`.
  - **PDF**: the items at their offsets below the cursor, text clipped to its box; the cursor moves by the area's
    height. Scaled down like a diagram when it is wider than the column. Also in table cells.
  - **DOCX**: an inline group (`wpg:wgp`) in a paragraph of its own with no spacing; text boxes without insets. In a
    header or footer it is reported and left out, as a diagram.
  - **ODT**: a group (`draw:g`) anchored as a character; the text of a box starts at its top.
  - **HTML**: `<div class="area" style="position:relative;width;height">` with one `position:absolute` box per item
    (text boxes with their paragraphs, rectangles and ellipses with border and background, straight horizontal and
    vertical lines as a border). A slanted line or a freeform is reported.
- **The HTML reader reads that form back**, also as a template writes it by hand: an element with `position:relative`
  and a `height` whose element children are `position:absolute` is an area. Each child is a text box at its
  `left`/`top` with its `width`/`height` (paragraphs and headings; other content is reported), a box without text a
  rectangle (when it has a border or background), a box of no width or height a line. The area's width is its CSS
  width, else as far as its items reach. Text outside the placed boxes is reported. CSS lengths in `mm`, `cm` and `in`
  are read everywhere, not only here.
- DOCX and ODT reading are unchanged: a group is read as before (reported, not mapped).

## Consequences

- Fixed-grid layouts and flowing text mix in one document; the template designer builds on it (RegletTemplating
  ADR-0004).
- An item has a fixed size; text that does not fit is clipped, not grown. Growing content belongs in the flow.
- DOCX and ODT show the area as a group, which Word and LibreOffice lay out as one inline object.

## Addition (2026-12-16): floating areas, groups read from DOCX

- An area has the placement properties of `DrawingShape` (`Wrap`, offsets, anchors, alignments). With a wrap other than
  `None` it floats as one object: an anchored `wpg:wgp` in DOCX (also in headers and footers), a `draw:g` anchored to the
  paragraph in ODT, a floating box in the PDF. Reason: a floating group of Word read as single shapes would put one empty
  anchor paragraph per shape into the text.
- The DOCX reader reads groups (`wpg:wgp`), canvases (`wpc:wpc`) and the text boxes of VML groups as areas; nested groups
  are flattened, a picture becomes the content of a text box. A `Diagram` written to DOCX therefore comes back as an area.
  Not mapped (reported): rotation and flip of a whole group, charts and ink in it.
- ODT reading is unchanged: a `draw:g` is still reported (until the addition below).

## Addition (2026-12-17): groups read from ODT

- The ODT reader reads a `draw:g` as an area. The group states no size and no place of its own in ODF, so the area is the
  box around its members and, for a floating group, the offset is the upper left corner of that box. An area written to
  ODT therefore comes back without the empty margin around its items, which LibreOffice does not show either.
- A turned member keeps the offset of its unturned box (as in the model), so the area holds both boxes; it can be larger
  than what is seen.
