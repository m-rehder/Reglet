# ADR-0050: HTML as XHTML

Status: Accepted (2026-12-03)

## Context

Programs often write HTML 4: `<meta>` and `<br>` without a closing slash, cells without end tags, unquoted
attributes, upper-case names. Browsers and Reglet's reader (ADR-0032) take it; an XML parser does not. The template
designer (RegletTemplating) edits a template as XML text, so such a document could not be opened as a template, though
Reglet reads it well (with its style sheet since ADR-0049).

## Decision

- **`HtmlDocumentReader.ToXhtml(string html)`** writes the tree the tolerant parser builds in XML syntax: lowercase
  names, quoted attributes, void elements closed (`<meta … />`), the end tags a browser implies, under
  `<!DOCTYPE html>`. One parser for reading and converting, so the XHTML holds exactly what Reglet read.
- Text and attribute values are escaped for XML; characters XML does not allow are left out. A style sheet keeps `>`
  (the child combinator) and escapes only `<` and `&`.
- XML has one root: what stands beside the `html` element (text after `</html>`) goes into the body, and a fragment
  without `html` is wrapped in `<html><body>`, as a browser places such content.
- Left out: comments, the doctype's public identifier, processing instructions, scripts (a template runs none, and the
  parser does not keep their content), and tags and attributes whose names XML cannot take, such as Word's `o:p` (their
  content stays). `xmlns` is dropped, so the elements stay in no namespace, as templates are written.

- **Bytes in their character set** (2026-12-03): `ToXhtml(byte[])` reads them as the reader does (byte order mark,
  else the `charset` of a meta tag, else UTF-8) and makes the meta tags name UTF-8, the encoding the text is saved in.

## Consequences

- An HTML 4 document converts in one call and reads the same before and after (tested).
- Comments are lost in the conversion; a template that relies on them is written as XHTML in the first place.
