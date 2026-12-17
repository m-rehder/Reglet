namespace Reglet;

/// <summary>Result of a font selection: the matching style and the attributes still to be simulated.</summary>
/// <param name="Face">The chosen style.</param>
/// <param name="SyntheticBold">Bold is requested, but the style is not bold (is simulated).</param>
/// <param name="SyntheticItalic">Italic is requested, but the style is not italic (is simulated).</param>
public sealed record FontMatch(FontFace Face, bool SyntheticBold, bool SyntheticItalic);

/// <summary>
/// an immutable collection of caller-provided fonts, grouped by family
/// and style (normal, bold, italic, bold-italic). Family names are compared without regard
/// case-insensitively compared; the empty name stands for the default font of text
/// without its own family. Every change yields a new collection.
/// </summary>
/// <example>
/// <code>
/// var fonts = FontCollection.Empty
///     .Add(FontFace.LoadFile("NotoSans-Regular.ttf"))
///     .Add(FontFace.LoadFile("NotoSans-Bold.ttf"))
///     .AddDefault(FontFace.LoadFile("NotoSans-Regular.ttf"));
/// </code>
/// </example>
public sealed class FontCollection
{
    private readonly Dictionary<string, Dictionary<(bool Bold, bool Italic), FontFace>> _families;
    private readonly string[] _fallbacks;

    private FontCollection(Dictionary<string, Dictionary<(bool Bold, bool Italic), FontFace>> families, string[]? fallbacks = null)
    {
        _families = families;
        _fallbacks = fallbacks ?? [];
    }

    /// <summary>An empty collection.</summary>
    public static FontCollection Empty { get; } = new(new(StringComparer.OrdinalIgnoreCase));

    /// <summary>The family names of the collection (the empty name stands for the default font).</summary>
    public IReadOnlyCollection<string> Families => _families.Keys;

    /// <summary>
    /// The fallback families in the order they were added (<see cref="AddFallback(FontFace)"/>): for a character the
    /// requested font does not have, the PDF takes the first of them that has it, as Word falls back to a font of the
    /// character's script.
    /// </summary>
    public IReadOnlyList<string> FallbackFamilies => _fallbacks;

    /// <summary>Number of styles across all families.</summary>
    public int Count => _families.Values.Sum(faces => faces.Count);

    /// <summary>
    /// Loads all <c>.ttf</c> files and every font of the <c>.ttc</c> collections of a directory (non-recursive) under
    /// their family name. When several fonts claim the same family and style (Light, Condensed and Regular of one
    /// family are all "normal"), one is chosen as described at <see cref="FromSystem"/>. Fonts that cannot be used
    /// (CFF outlines, a corrupted file) are skipped, as in <see cref="FromSystem"/>: a font directory in the wild
    /// usually holds some.
    /// </summary>
    /// <exception cref="FontException">The directory cannot be read, or none of its font files can.</exception>
    public static FontCollection FromDirectory(string directory)
    {
        ArgumentException.ThrowIfNullOrEmpty(directory);

        string[] files;
        try
        {
            files = FontFiles(directory, SearchOption.TopDirectoryOnly);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            throw new FontException("The font directory could not be read.", exception);
        }

        var faces = LoadUsable(files, installed: false, out var readError);
        if (faces.Count == 0 && readError is not null)
        {
            // Not one font file could be read (no permission, an I/O error): that is no empty directory.
            throw new FontException("The font files could not be read.", readError);
        }

        return Choose(faces);
    }

    /// <summary>
    /// Loads the installed TrueType fonts from the standard font directories of the platform.
    /// Files that are not TrueType outlines or are corrupted are skipped; directories that cannot be read are ignored.
    /// When several fonts claim the same family and style, the one whose weight is closest to 400 (700 for bold) wins,
    /// then the one with a plain style name (Regular, Bold, Italic, …), then the first in file order.
    /// A font's data is read when it is first needed; a font removed before that then gives a <see cref="FontException"/>.
    /// </summary>
    public static FontCollection FromSystem() => FromDirectories(SystemFontDirectories());

    internal static FontCollection FromDirectories(IEnumerable<string> directories)
    {
        ArgumentNullException.ThrowIfNull(directories);
        var faces = new List<FontFace>();
        foreach (var directory in directories
                     .Where(path => !string.IsNullOrWhiteSpace(path))
                     .Distinct(StringComparer.OrdinalIgnoreCase)
                     .OrderBy(path => path, StringComparer.Ordinal))
        {
            string[] files;
            try
            {
                files = FontFiles(directory, SearchOption.AllDirectories);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
            {
                continue;
            }

            faces.AddRange(LoadUsable(files, installed: true, out _));
        }

        return Choose(faces);
    }

    /// <summary>
    /// The fonts of the files that can be used, installed ones without their data; CFF outlines, broken files and
    /// unreadable files are skipped.
    /// </summary>
    private static List<FontFace> LoadUsable(IEnumerable<string> files, bool installed, out Exception? readError)
    {
        var faces = new List<FontFace>();
        readError = null;
        foreach (var file in files)
        {
            byte[] data;
            IReadOnlyList<int>? offsets;
            try
            {
                data = File.ReadAllBytes(file);
                offsets = TrueTypeFont.CollectionOffsets(data);
                foreach (var start in offsets ?? [])
                {
                    TrueTypeFont.MemberTables(data, start); // one broken directory skips the whole file
                }
            }
            catch (Exception exception) when (exception is FontException or IOException or UnauthorizedAccessException)
            {
                readError ??= exception is FontException ? null : exception;
                continue;
            }

            for (var index = 0; index < (offsets?.Count ?? 1); index++)
            {
                try
                {
                    faces.Add(installed ? FontFace.Installed(data, offsets?[index] ?? 0, file, index)
                        : FontFace.Of(offsets is null ? data : TrueTypeFont.ExtractMember(data, offsets[index])));
                }
                catch (Exception exception) when (exception is FontException or UnsupportedFeatureException or DocumentValidationException)
                {
                    // One unusable font of a collection is skipped, the others stay.
                }
            }
        }

        return faces;
    }

    private static readonly HashSet<string> PlainStyles = new(StringComparer.OrdinalIgnoreCase)
    {
        "Regular", "Normal", "Plain", "Roman", "Book", "Bold", "Italic", "Oblique", "Bold Italic", "Bold Oblique",
    };

    /// <summary>
    /// One font per family and style from fonts in file order: the weight closest to 400 (700 for bold), then a plain
    /// style name, then the first. A family's Light, Condensed and Regular all claim "normal"; the first was taken
    /// before, so Chalkboard SE came out as Light.
    /// </summary>
    private static FontCollection Choose(IEnumerable<FontFace> faces)
    {
        var chosen = faces
            .Select((face, order) => (Face: face, Order: order))
            .GroupBy(entry => (Family: entry.Face.FamilyName.ToUpperInvariant(), entry.Face.IsBold, entry.Face.IsItalic))
            .Select(group => group
                .OrderBy(entry => Math.Abs(entry.Face.Weight - (entry.Face.IsBold ? 700 : 400)))
                .ThenBy(entry => PlainStyles.Contains(entry.Face.StyleName.Trim()) ? 0 : 1)
                .ThenBy(entry => entry.Order)
                .First())
            .OrderBy(entry => entry.Order);
        var collection = Empty;
        foreach (var (face, _) in chosen)
        {
            collection = collection.Add(face);
        }

        return collection;
    }

    /// <summary>The <c>.ttf</c> and <c>.ttc</c> files of a directory, sorted so the result does not depend on the file system order.</summary>
    private static string[] FontFiles(string directory, SearchOption option)
    {
        var files = Directory.GetFiles(directory, "*.ttf", option).Concat(Directory.GetFiles(directory, "*.ttc", option)).ToArray();
        Array.Sort(files, StringComparer.Ordinal);
        return files;
    }

    private static IEnumerable<string> SystemFontDirectories()
    {
        if (OperatingSystem.IsWindows())
        {
            var fonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            if (!string.IsNullOrEmpty(fonts))
            {
                yield return fonts;
            }

            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(local))
            {
                yield return Path.Combine(local, "Microsoft", "Windows", "Fonts");
            }

            yield break;
        }

        if (OperatingSystem.IsMacOS())
        {
            yield return "/System/Library/Fonts";
            yield return "/Library/Fonts";
            yield return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Fonts");
            yield break;
        }

        yield return "/usr/share/fonts";
        yield return "/usr/local/share/fonts";
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        yield return Path.Combine(home, ".fonts");
        yield return Path.Combine(home, ".local", "share", "fonts");
    }

    /// <summary>Adds a style under its own family name.</summary>
    /// <exception cref="DocumentValidationException">The style is already taken in the family.</exception>
    public FontCollection Add(FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        return Add(face.FamilyName, face);
    }

    /// <summary>Adds a style under a freely chosen family name (e.g. the name used in the document).</summary>
    /// <exception cref="DocumentValidationException">The style is already taken in the family.</exception>
    public FontCollection Add(string family, FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        return Add(family, face, face.IsBold, face.IsItalic);
    }

    /// <summary>
    /// adds a style with an explicitly specified style, for example when the information in
    /// the font file do not match.
    /// </summary>
    /// <exception cref="DocumentValidationException">The style is already taken in the family.</exception>
    public FontCollection Add(string family, FontFace face, bool bold, bool italic)
    {
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(face);

        var families = new Dictionary<string, Dictionary<(bool Bold, bool Italic), FontFace>>(_families.Comparer);
        foreach (var (name, faces) in _families)
        {
            families[name] = faces;
        }

        var updated = families.TryGetValue(family, out var existing)
            ? new Dictionary<(bool Bold, bool Italic), FontFace>(existing)
            : [];
        if (!updated.TryAdd((bold, italic), face))
        {
            throw new DocumentValidationException(
                $"The family '{family}' already has a style {StyleText(bold, italic)}.", nameof(face));
        }

        families[family] = updated;
        return new FontCollection(families, _fallbacks);
    }

    /// <summary>A collection with only the faces that satisfy <paramref name="predicate"/>.</summary>
    internal FontCollection Where(Func<FontFace, bool> predicate)
    {
        ArgumentNullException.ThrowIfNull(predicate);

        var families = new Dictionary<string, Dictionary<(bool Bold, bool Italic), FontFace>>(_families.Comparer);
        foreach (var (name, faces) in _families)
        {
            var kept = faces.Where(entry => predicate(entry.Value)).ToDictionary(entry => entry.Key, entry => entry.Value);
            if (kept.Count > 0)
            {
                families[name] = kept;
            }
        }

        return new FontCollection(families, _fallbacks.Where(families.ContainsKey).ToArray());
    }

    /// <summary>
    /// Adds a style under its own family name and makes the family a fallback (<see cref="FallbackFamilies"/>), for
    /// example a Japanese or Chinese font for text whose font has no East Asian characters. Adding a further style of a
    /// family that is a fallback already keeps its place.
    /// </summary>
    /// <exception cref="DocumentValidationException">The style is already taken in the family.</exception>
    public FontCollection AddFallback(FontFace face)
    {
        ArgumentNullException.ThrowIfNull(face);
        var added = Add(face);
        return _fallbacks.Contains(face.FamilyName, StringComparer.OrdinalIgnoreCase)
            ? added
            : new FontCollection(added._families, [.. _fallbacks, face.FamilyName]);
    }

    /// <summary>Sets the default font for text without its own family (family name "").</summary>
    /// <exception cref="DocumentValidationException">The style is already taken.</exception>
    public FontCollection AddDefault(FontFace face) => Add(string.Empty, face);

    /// <summary>Whether the family is contained in the collection.</summary>
    public bool Contains(string family)
    {
        ArgumentNullException.ThrowIfNull(family);
        return _families.ContainsKey(family);
    }

    /// <summary>The styles of a family (empty if the family is missing).</summary>
    public IReadOnlyList<FontFace> GetFaces(string family)
    {
        ArgumentNullException.ThrowIfNull(family);
        return _families.TryGetValue(family, out var faces)
            ? faces.OrderBy(entry => entry.Key.Bold).ThenBy(entry => entry.Key.Italic).Select(entry => entry.Value).ToList()
            : [];
    }

    /// <summary>
    /// chooses the best style of a family. Order: exact style; for bold-italic
    /// first bold, then italic; then normal; finally any style of the family. Missing
    /// attributes are marked as synthetic in the result.
    /// </summary>
    /// <param name="family">Family name; <see langword="null"/> or empty for the default font.</param>
    /// <param name="bold">Bold requested.</param>
    /// <param name="italic">Italic requested.</param>
    /// <returns>The selection, or <see langword="null"/> if the family is missing.</returns>
    public FontMatch? Match(string? family, bool bold, bool italic)
    {
        if (!_families.TryGetValue(family ?? string.Empty, out var faces))
        {
            return null;
        }

        (bool Bold, bool Italic)[] preferences =
        [
            (bold, italic),
            (bold, false),
            (false, italic),
            (false, false),
            (true, false),
            (false, true),
            (true, true),
        ];

        foreach (var slot in preferences)
        {
            if (faces.TryGetValue(slot, out var face))
            {
                return new FontMatch(face, bold && !slot.Bold, italic && !slot.Italic);
            }
        }

        return null;
    }

    private static string StyleText(bool bold, bool italic) => (bold, italic) switch
    {
        (true, true) => "bold italic",
        (true, false) => "bold",
        (false, true) => "italic",
        _ => "normal",
    };
}
