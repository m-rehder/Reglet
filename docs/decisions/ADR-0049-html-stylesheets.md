# ADR-0049: Style sheets in HTML documents

Status: Accepted (2026-12-03); changes ADR-0032, which left `<style>` and classes out

## Context

HTML that programs generate for printing (reports, forms, delivery notes) mostly puts its formatting in a `<style>` block
of the head: a base font size on `html`, bold label cells by class, column widths by class. ADR-0032 read only the
`style` attribute, so such a document came out in the default size, without its bold labels and column widths, and
several times as long as a browser prints it.

## Decision

- **The rules of `<style>` elements become part of each matching element's `style` attribute**, after parsing and
  before the tree is converted: the declarations of the matching rules ordered by specificity, then by their order in
  the document, and the element's own `style` last, so it wins as in a browser. The rest of the reader stays as it is
  and understands the same properties as before (ADR-0032), now also when they come from a rule; inherited properties
  (font size, family, colour) are passed down by the reader's walk, as for the attribute.
- **Selectors:** type (`td`), `*`, `.class`, `#id`, compounds of them (`td.name`, `table.data td`), the descendant
  combinator (space) and the child combinator (`>`), and lists separated by commas. A selector with attributes,
  pseudo-classes or elements, sibling combinators or more than 32 parts is left out with a warning; the other
  selectors of its list are kept.
- **Media:** the reader writes for print, so rules for print and all media apply: a `<style>` without `media` or with
  `print`/`all`, and `@media print`/`all` blocks (also nested, up to 8 deep). Screen-only rules are left out. Other
  at-rules (`@page`, `@font-face`, `@import`) are skipped; external style sheets (`<link>`) are not loaded.
- `!important` is read as a normal declaration (the `style` attribute still wins); comments and a stray `;` between
  rules are skipped.
- **Limits** (the reader reads foreign files): rule parts times elements at most 20 million, and at most 2 million
  declarations copied into the elements (each match counts at least one), else the style sheet is left out with a
  warning; each element's classes are split once, not per rule; whether an ancestor matches a part is remembered per element, so one selector costs
  parts × elements and not every combination of ancestors; reading can be cancelled between rules.

## Consequences

- Generated print HTML reads as it prints; the template designer (RegletTemplating) can take such documents as they are.
- Still no CSS layout: `display`, floats, padding and borders from rules are ignored as before.
- Found with the same document: in an AutoFit table the PDF sized columns only by cells of one column, so a table whose
  text sat only in cells over two columns got columns as narrow as their padding (a letter per line). Such a cell's
  unbroken text now widens the columns it spans, shared in proportion to them, as in a browser; its longest word does not
  raise their minimum, so a long unbroken value breaks inside and does not squeeze the other columns.
- With the same document, three properties a print stylesheet relies on (2026-12-03):
  - `margin` (one to four values) and `margin-top`/`-bottom` on a paragraph or heading are its space before and after
    (`h1 { margin: 0 }`); a heading with only one of them keeps the default of the other. Only the element's own
    paragraph takes them: a `div`'s top margin would otherwise go to every paragraph in it. `margin-left` also comes from
    the shorthand. Percent margins (of a width the reader does not know) and `auto` are left out. Headings now keep the
    alignment and indent of their element as paragraphs do.
  - `table-layout: fixed` is `FixedColumnWidths`: the widths of the first row or the `col` elements, the rest shared
    equally, whatever the content (a long word breaks inside), as in a browser.
  - An absolute table width (`width: 21cm`, also a pixel `width` attribute) is a share of the text width of the default
    page (A4 with 1 in margins), at most 100 %: a table as wide as the sheet takes the text width.
