# ADR-0052: Reading, filling and flattening existing AcroForms

Status: Accepted (2026-12-03); the step ADR-0024 left for later ("writing first, filling later")

## Context

Reglet writes new form fields (ADR-0024, ADR-0051) but could not work with the forms of other PDFs: a tax form, an
application from an authority, a contract with fields. Programs need to read what fields such a form has, fill them
from data and, for archiving or sending, turn the filled fields into plain page content.

## Decision

- **`PdfForm.Read(stream)`** lists the terminal fields of `/AcroForm /Fields`: the fully qualified name (the partial
  names joined by periods), the kind (text, check box, radio button group, combo box, list box, push button,
  signature), the value, the options (display text and export value of each), read-only, required, multi-line, maximum
  length and the page of the first widget. Inherited entries (`/FT`, `/Ff`, `/V`, `/Opt`, `/DA`, `/Q`, `/MaxLen`) are
  taken from the parents; a widget without `/T` belongs to its parent field. The walk stops at 32 levels and at a
  repeated object.
- **`PdfForm.Fill(source, destination, values)`** sets values by fully qualified name and writes an **incremental
  update**: the original bytes stay unchanged, so an existing signature stays valid over its revision. Text and choice
  fields get a new value (`/V`) and a new normal appearance for each widget (Helvetica in WinAnsi, the size and colour
  of `/DA`, `0` meaning a size that fits the height, `/Q` alignment, multi-line text wrapped by words), so every viewer
  shows the value without `NeedAppearances`. A check box takes `true`/`1`/`yes`/`on` or the name of its on state, `false`,
  `0`, `off` or empty for off; a radio group the export value of one button; both set `/V` and each widget's `/AS` and
  keep the form's own appearances. A choice value must be one of the options (display text or export value) unless the
  combo box is editable.
- **`PdfForm.Flatten(source, destination, names)`** draws the normal appearance of each widget (the `/AS` state of a
  button) into the page content, placed by the rectangle as ISO 32000 places a form XObject in an annotation, wraps the
  page's existing content in `q`…`Q` so its graphics state cannot shift the drawing, and removes the widgets from the
  pages and the fields from `/AcroForm` (the whole `/AcroForm` when no field is left). Hidden widgets are removed without
  drawing. Without names every field is flattened. Also written as an incremental update.
- **Values outside WinAnsi** (2026-12-03): `PdfFormFillOptions.Fonts` names fonts to embed. A value Helvetica cannot
  show is drawn in the first embeddable font of the collection (its default, its families) that has all its characters,
  embedded as a subset (Type0/CIDFontType2, Identity-H, ToUnicode, as the PDF writer embeds; one font object per face
  and update) and shaped (ligatures, kerning, right-to-left order). `FontFamily` draws every value in one family; a
  value it cannot show is drawn as without it and reported. A font whose license forbids embedding is reported and
  skipped. Without fonts such a value is reported and not filled, as before.
- **More field kinds** (2026-12-03): a comb field (`/Ff` bit 25 with `/MaxLen`) draws each character in the middle of
  its cell; a rich text field (bit 26) gets the plain value and loses `/RV`, which viewers would otherwise show; a list
  box draws all its entries with the chosen ones on a highlight, and with multiple selection (bit 22) takes several
  entries separated by line breaks (`/V` an array of export values, `/I` their indexes). `Flatten` takes the same font
  options for the values of fields whose appearance the form leaves to the viewer.
- **Encrypted forms** (2026-12-03): `PdfFormFillOptions.Password` opens them (user or owner password; none tries the
  empty one, as forms often have only an owner password). The update encrypts its strings and streams with the file's
  own key and method (RC4, AES-128 or AES-256, the object key where the method uses one) and names `/Encrypt` in its
  trailer; checked with Reglet's AES-256 and a LibreOffice form in RC4 128 bit (poppler reads the result). Opened with
  the user password, the permissions of `/P` hold: filling needs bit 6 or 9, flattening bit 4, else an error says to use
  the owner password; the owner may do all.
- **Review (2026-12-03):** a field without `/DA` and `/Q` takes those of the AcroForm (ISO 32000-1, 12.7.3.3); a
  password field (bit 14) draws a star per character, never the value; `Flatten` leaves signature fields alone (it would
  remove the signature) and reports a named one; nothing to change returns the file unchanged, without an empty
  revision; an object of a generation other than 0 is reported (the update writes generation 0). Read, fill and flatten
  run in `ReaderGuard.Run`, like the other PDF entry points; RC4 and AES-128 updates are checked against poppler's
  `pdftotext` when it is installed.
- **Reports instead of silent loss:** an XFA form (`/XFA`: viewers that know XFA would show its data, not the filled
  fields; `Fill` and `Flatten` remove the `/XFA` entry and say so), JavaScript actions and calculation order (`/AA`, `/CO`:
  not run, so computed fields keep their old value), a value no font can show (WinAnsi, nor a font of the options; the field
  keeps its old value and appearance), a name that matches no field, a value that is no option, a signature or push button given a
  value, a rotated widget (`/MK /R`, appearance drawn unrotated), a widget that is a direct object (cannot be revised
  in an update; skipped).
- **Not done:** rich text formatting (a filled rich text field shows plain text).

## Consequences

- Forms of other programs can be read, filled and flattened with three calls; a filled form opens in every viewer with
  its values visible.
- Each call appends an update, so the file grows; `PdfRewriter.Rewrite` writes it compact again (which ends the
  validity of signatures, as any rewrite does).
