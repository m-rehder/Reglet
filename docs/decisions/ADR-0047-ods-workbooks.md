# ADR-0047: Workbooks as ODS (LibreOffice Calc)

Status: Accepted (2026-11-30, product owner: ODS as the next step; the details are recommended defaults); all six steps done (2026-12-01).

## Context

ADR-0043 put the workbook model (`Workbook`, `Worksheet`, `WorksheetCell`, `CellStyle`, `RichText`, `WorksheetImage`,
`SheetPageSetup`) into Reglet.Core so an ODS writer could follow without moving types. Today a workbook is XLSX only
(`Reglet.Xlsx`). Documents already go to ODT, so a user who chose OpenDocument for text has no matching format for
calculations. `Reglet.Validation` already validates ODS against the ODF 1.3/1.4 RELAX NG schemas.

## Decision

1. **A new package `Reglet.Ods`** (→ Core) with `OdsWorkbookWriter` and `OdsWorkbookReader`, shaped like the XLSX
   classes, so a caller switches format by switching the class. Reglet.Ods has its own small ODF package writer
   (stored `mimetype` first, `META-INF/manifest.xml`): Reglet.Odt's is tied to ODT encryption, and moving it would change
   Reglet.Odt for nothing ODS needs yet (changed in step 1; share one in Core when ODS needs encryption).
   The facade does not reference Reglet.Ods.
2. **Same model, same rules.** Nothing in the model changes. What XLSX writes, ODS writes; what one cannot show is
   reported, not dropped silently.
3. **Values**: `office:value-type` float, date (`office:date-value`), boolean, string; rich text as `text:span` in the
   cell's `text:p`. A date without a number format gets the locale's short date, as in XLSX.
4. **Formulas are translated** from the model's Excel syntax to OpenFormula (`of:=`), because ODF does not read Excel
   formulas: cell and range references (`A1`, `$A$1`, `A1:B2`, `A:C`, `1:3`) become `[.A1]`, `[.$A$1]`, `[.A1:.B2]`;
   sheet references (`'Sheet 2'!A1`) become `['Sheet 2'.A1]`; argument separators become `;`; string literals are kept.
   Function names are written as they are (Excel and OpenFormula share the common ones); a formula the translator
   cannot read is written as text in the cell and reported. **No cached values**, as in XLSX: LibreOffice 26.8 calculates
   a formula without `office:value` on load (checked in step 2). The `of` namespace must be declared on the document, or
   LibreOffice reads every formula as Err:510. Functions Excel added from 2010 on (`IFS`, `XLOOKUP`, `CONCAT`,
   `STDEV.S`, …) need the prefix `COM.MICROSOFT.`; older dotted names (`ERROR.TYPE`, `DAYS360`) fail with it, so the
   writer keeps a list of the 99 functions LibreOffice writes with the prefix, and a table of the 12 whose ODF name differs
   (`FORMULATEXT` is `FORMULA`, `SKEW.P` is `SKEWP`, Excel's old statistics functions are `LEGACY.*`), both taken from
   LibreOffice's own save of 513 Excel functions (2026-12-01).
5. **Number formats are translated** from Excel format codes to ODF data styles (`number:number-style`,
   `number:percentage-style`, `number:currency-style`, `number:date-style`, `number:time-style`): digits, decimals,
   grouping, percent, scientific, literals, currency tokens, dates and times, sections (positive; negative;
   zero) through `style:map`, and a red negative section. Codes outside that subset are reported and the cell is
   written with the default format. `GetFormattedText` stays the reference for what a code shows. Step 3 added General
   (a number element without decimal places, as LibreOffice writes its standard format), fractions, scaling, embedded
   text and explicit conditions; a date without a format gets an `automatic-order` date style, which LibreOffice shows
   in the reader's language, as Excel shows its built-in short date.
6. **Styles** become automatic cell styles: font (`style:text-properties`), fill, borders per side, horizontal and
   vertical alignment, wrap, indent. Equal styles are shared, as in `styles.xml` for XLSX.
7. **Geometry**: merged ranges (`table:number-columns-spanned`/`-rows-spanned` and `table:covered-table-cell`), column
   widths converted from Excel's character units with the same rule ADR-0046 uses, row heights in points.
8. **Images**: PNG/JPEG as `draw:frame` anchored to a cell, sized as in XLSX.
9. **Page setup**: a page layout per sheet with orientation, paper (A4, Letter), margins and fit to N × M pages
   (`style:scale-to-X`/`-Y`); print area (`table:print-ranges`) and repeated rows (`table:table-header-rows`).
10. **Reader, narrow on purpose**, as for XLSX: sheets, cells with value, formula (translated back to Excel syntax),
    number format (data styles translated back to a format code where the subset allows), style, merged ranges, column
    widths, row heights, PNG/JPEG images and the page setup; enough to read back what the writer writes and to read a
    simple workbook saved by LibreOffice. Repeated rows and columns (`table:number-rows-repeated`) are expanded up to
    the workbook limits.
11. **Checks**: every written file passes `DocumentValidator` (ODF 1.3 RELAX NG); LibreOffice opens it and shows the
    values, formulas and formats (headless conversion to PDF compared by eye, then a round trip LibreOffice → reader).
12. **Out of scope**, as for XLSX: a calculation engine, charts, conditional formatting, data validation, other named
    ranges, filters, hyperlinks, comments, protection, frozen panes, outlines, encryption; and for ODS: flat ODS
    (`.fods`).

## Steps

Each step is one commit with tests, docs (feature matrix, README table, `llms.txt`) and the Swift port in the same
step, as usual:

1. Package, ODF package writer, writer for values, rich text, styles and geometry; validator green.
2. Formula translation (both directions) and the recalculation check with LibreOffice (decision 4).
3. Number formats to data styles (and back).
4. Images and page setup.
5. Reader.
6. MCP: `create_workbook` and `read_workbook` accept `.ods`.

## Consequences

- One more package; the zero-dependency and dependency-boundary checks cover it (Reglet.Ods → Core).
- The formula and number-format translations are the risky parts: they are tested against LibreOffice, not only
  against the schema.
- The workbook model stays format-neutral; a later change to it now has two writers to keep equal.
