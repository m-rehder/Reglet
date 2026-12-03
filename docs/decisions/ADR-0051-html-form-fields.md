# ADR-0051: Form fields in HTML and in positioned areas

Status: Accepted (2026-12-03); extends ADR-0024 (form fields) and ADR-0048 (positioned areas)

## Context

Reglet writes fillable form fields (`FormField`, ADR-0024) to PDF, DOCX and ODT, but the HTML reader skipped every form
control with a warning and the HTML writer reported the fields as not written. A form laid out as HTML, as the template
designer (RegletTemplating) builds it, could therefore not become a fillable PDF. Such forms place fields beside their
labels, often in positioned areas, while a text box held paragraphs and headings only.

## Decision

- **The HTML reader reads form controls as fields.** `input` of type `text` (and `email`, `tel`, `url`, `search`; `number`,
  `date` and `password` as plain text, reported), `checkbox` and `radio`, `select` (its `option`s, also in `optgroup`)
  and `textarea` (multi-line). The name is `name`, else `id`, else `Field1`, `Field2`…; a period becomes `_` (it would
  separate the levels of a PDF field name). Also read: `value`, `checked`, the selected option, `maxlength`, `readonly`
  or `disabled`, `required`, `title` as tool tip, `width` and `height` from CSS and the font size. Buttons, `hidden`,
  `file` and a `select` without options are reported and left out; a field the model rejects is reported.
- **A field is a block.** A control inside a paragraph ends the paragraph before it, as DOCX and ODT place a field in a
  paragraph of its own. A label beside a field needs a table or a positioned area.
- **A text box may hold form fields** (beside paragraphs and headings). The PDF draws a text box as a one-cell table,
  which already places fields; DOCX and ODT write the field with their block writer.
- **In a positioned area, a box that holds only a field is the field's frame:** the field takes the box's size, so the
  widget sits exactly where the box is (as an XFA `field` has its own place and size). ODT writes such a box as a
  `draw:control` member of the area's group: LibreOffice drops a control inside a text box of a group, but shows a
  control that is itself a member.
- **The HTML writer writes fields as the controls the reader reads back** (in a `div` in the flow, inside the box in an
  area), with their size and font size as CSS; read-only is `readonly` for text and `disabled` for the others.

## Consequences

- An HTML form converts to a fillable PDF in one call, and the template designer can offer fields.
- A field still cannot stand inline in a line of text; DOCX and PDF do not read positioned areas back (ADR-0048), so a
  field in an area survives a round trip through HTML and ODT only.
