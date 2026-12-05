# ADR-0053: Conversion engine, more formats in small phases

Status: Proposed (2026-12-05); moves the row "Conversion engine: other formats" of the feature matrix's
[Out of scope](../feature-matrix.md#out-of-scope) into scope once accepted, phase by phase

## Context

Reglet reads and writes DOCX, ODT, PDF and HTML through one format-neutral model, so it already converts between
them (ADR-0032, ADR-0033). The feature matrix lists the rest of a conversion engine as out of scope (size XL):
Markdown beyond the MCP server's subset, TXT, RTF, XPS, DOC, flat OPC, the images EMF/WMF/TIFF/GIF/BMP, HTML to PDF
with a CSS layout, DOCX to image and a layout engine that follows Word. Taken as one piece this is larger than the
library so far; taken as phases most of it is small, because each new format only needs a reader or a writer of the
model that is already there.

## Decision

1. **The engine stays in this repository and under the MIT license.** New formats are new packages beside the
   existing ones (`Reglet.Markdown`, `Reglet.Rtf`, `Reglet.Imaging`, later `Reglet.Doc`), with access to the internals
   of `Reglet.Core` (`ReaderGuard`, limits, fonts) as the other format packages have. They plug into `DocumentFormat`,
   `DocumentReader`, `DocumentWriter`, the MCP tool `convert_document` and the cross-parity tests with the Swift port.
   Small packages join the facade `Reglet`; large ones (DOC, the rasterizer, a CSS layout) stay optional, so an
   application that only writes PDFs does not load them. A separate repository was considered for a different
   license; no license reports who uses the code, which was the reason to consider it, so MIT stays.
2. **Each phase is one release** with its own gate: no dependencies, a fidelity report (what is carried over, what is
   reported), round-trip tests, a check with a foreign reader where one exists (LibreOffice, poppler, Word on request),
   the reader limits of `docs/hardening.md` with a fuzz test, feature matrix, README, `llms.txt`, then the Swift port.
3. **The phases, in this order:**

   | Phase | Content | Size |
   | --- | --- | --- |
   | 1 | Markdown (CommonMark with GitHub tables, task lists and strikethrough) read and written; plain text (TXT) read and written; the MCP server uses the package instead of its own subset | S |
   | 2 | Flat OPC (a DOCX package as one XML file, `.xml` from Word) read and written | S |
   | 3 | BMP, GIF (first frame) and TIFF (baseline: none, PackBits, LZW, Deflate) read and stored as PNG, so every writer takes them | S–M |
   | 4 | RTF written | S–M |
   | 5 | RTF read: character and paragraph formatting, lists, tables, images, fields as text | M |
   | 6 | EMF and WMF translated to the drawing model and drawn in the PDF as vectors; what cannot be translated is reported | M |
   | 7a | Rasterizer, paths: a PDF page from Reglet's own renderer as PNG, filled and stroked paths with anti-aliasing | M |
   | 7b | Rasterizer, text: TrueType and CFF outlines | M |
   | 7c | Rasterizer, images and transparency; DOCX/ODT/HTML to image through the PDF renderer | M |
   | 8 | XPS written from the same page layout as the PDF | M |
   | 9 | DOC (Word 97–2003) read: text, character and paragraph formatting, tables, images; not written | L |
   | 10 | HTML to PDF with a CSS layout: CSS 2.1 block, inline, tables, floats, positioning and paged media; no flexbox or grid | L–XL |

   Phases 1 to 3 start once this ADR is accepted; 4 to 6 follow; from 7 on a phase starts only for a concrete need,
   since each one is as large as a whole format so far.
4. **Stays out**, also after this ADR: a layout engine that follows Word's line and page breaks (the compatibility
   promise of `scope.md` excludes pixel-identical output), writing DOC, reading XPS, OCR, and every other format
   without a documented subset and fidelity report.

## Consequences

- Reglet becomes a converter between the common office formats without a new repository, package line or license.
- The model will grow where RTF, DOC and EMF need what it lacks; such changes go into the phase that needs them.
- The facade grows by the small packages only; the size of an application that writes PDFs stays as it is.
- Every phase adds work to the Swift port; it follows each release as before.
