#!/usr/bin/env bash
#
# Builds and runs the example gallery (examples/Gallery) into a temporary directory. The gallery reads every file it
# writes back, so a broken example fails here. The browser apps (examples/LivePreview, apps/Reglet.Converter) are only
# compiled.
#
# Usage:  build/run-examples.sh
#
set -euo pipefail

root="$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)"
cd "$root"

out="$(mktemp -d)"
trap 'rm -rf "$out"' EXIT

dotnet build Reglet.sln --configuration Release --verbosity quiet --nologo

# Not run here (they need a browser), but they have to keep compiling; the converter is published from main.
dotnet build examples/LivePreview --configuration Release --verbosity quiet --nologo
dotnet build apps/Reglet.Converter --configuration Release --verbosity quiet --nologo

dotnet run --project examples/Gallery --configuration Release --verbosity quiet -- --out "$out"

# Spot checks: the first and the most complete examples exist in every format.
for file in basics-hello-world.docx basics-hello-world.odt basics-hello-world.pdf basics-one-model-four-formats.html \
            showcase-invoice.pdf showcase-report.docx showcase-business-letter.odt pdf-digital-signature.pdf \
            workbooks-calculation.xlsx workbooks-open-document-spreadsheet.ods layout-positioned-area.pdf \
            validation-validate-files.txt; do
  if [ ! -f "$out/$file" ]; then
    echo "ERROR: example output missing: $file" >&2
    exit 1
  fi
done

count="$(find "$out" -type f | wc -l | tr -d ' ')"
echo "Examples OK ($count files)."
