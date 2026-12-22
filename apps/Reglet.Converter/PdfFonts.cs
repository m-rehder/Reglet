namespace Reglet.Converter;

/// <summary>
/// Free fonts for the characters the PDF standard fonts lack (Polish, Cyrillic, Chinese …). The browser gives no access
/// to installed fonts, so they are loaded from wwwroot/fonts, and only for a document that has such characters.
/// </summary>
internal static class PdfFonts
{
    // Everything outside WinAnsi, except what no font here has: control and private-use characters, emoji (surrogates).
    private static readonly TextQuery OutsideWinAnsi = new(@"[^\p{C}\x20-\xFF€‚ƒ„…†‡ˆ‰Š‹ŒŽ‘’“”•–—˜™š›œžŸ]+") { IsRegex = true, MatchCase = true };

    private static readonly string[] Styles = ["Regular", "Bold", "Italic", "BoldItalic"];

    /// <summary>The PDF options with the fonts the document needs; <paramref name="load"/> gets the name of a font file.</summary>
    public static async Task<PdfWriteOptions> ForAsync(PortableDocument document, Func<string, Task<byte[]>> load)
    {
        var special = DocumentSearch.Find(document, OutsideWinAnsi);
        if (special.Count == 0)
        {
            return new PdfWriteOptions();
        }

        // A family is replaced as a whole: with a fallback alone, a Polish word would change its font in the middle.
        var families = special.Select(match => match.Run.FontFamily)
            .Concat(document.Styles.Select(style => style.FontFamily))
            .Concat(document.CharacterStyles.Select(style => style.FontFamily))
            .Prepend(document.Defaults.FontFamily)
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase);
        var fonts = FontCollection.Empty;
        foreach (var group in families.GroupBy(FreeFamily))
        {
            foreach (var file in await Task.WhenAll(Styles.Select(style => load($"{group.Key}-{style}.ttf"))))
            {
                var face = FontFace.Load(file);
                fonts = fonts.AddFallback(face);
                foreach (var family in group.Where(name => !name.Equals(face.FamilyName, StringComparison.OrdinalIgnoreCase)))
                {
                    fonts = fonts.Add(family, face);
                }
            }
        }

        // Chinese, Japanese, Korean and a few symbols; one style, the PDF writer makes it bold or italic.
        var latin = fonts.GetFaces(fonts.FallbackFamilies[0])[0];
        if (special.Any(match => !latin.CanRender(match.Text)))
        {
            fonts = fonts.AddFallback(FontFace.Load(await load("DroidSansFallback.ttf")));
        }

        // As the standard fonts are written: the lines break in the same places, and in the browser it is several times faster.
        return new PdfWriteOptions { FontCollection = fonts, Kerning = false, Ligatures = false };
    }

    /// <summary>The free font as wide as the standard font the PDF writer takes for the family (PdfStandardFonts.Resolve).</summary>
    private static string FreeFamily(string family)
    {
        bool Has(string part) => family.Contains(part, StringComparison.OrdinalIgnoreCase);
        return Has("courier") || Has("mono") ? "LiberationMono"
            : !Has("sans") && (Has("times") || Has("serif")) ? "LiberationSerif"
            : "LiberationSans";
    }
}
