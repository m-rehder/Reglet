using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Reglet;

/// <summary>
/// The ODF package of a spreadsheet: the stored <c>mimetype</c> entry first, the XML parts, and the manifest on dispose.
/// </summary>
// shortcut: its own small writer instead of Reglet.Odt's, which is tied to ODT encryption; share one in Core when ODS
// needs encryption or a second ODF format comes.
internal sealed class OdsPackageWriter : IDisposable
{
    internal const string MimeType = "application/vnd.oasis.opendocument.spreadsheet";
    internal const string ManifestNamespace = "urn:oasis:names:tc:opendocument:xmlns:manifest:1.0";

    private static readonly XmlWriterSettings XmlSettings = new()
    {
        Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        Indent = false,
        CloseOutput = false,
    };

    private static readonly DateTimeOffset FixedTimestamp = new(1980, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private readonly ZipArchive _archive;
    private readonly InvalidXmlCharacterBehavior _xmlBehavior;
    private readonly List<(string Path, string MediaType)> _parts = [];
    private bool _disposed;

    public OdsPackageWriter(Stream output, InvalidXmlCharacterBehavior xmlBehavior)
    {
        _xmlBehavior = xmlBehavior;
        _archive = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true);

        // ODF package rule: mimetype is the first entry and stored without compression.
        var mime = _archive.CreateEntry("mimetype", CompressionLevel.NoCompression);
        mime.LastWriteTime = FixedTimestamp;
        using var stream = mime.Open();
        stream.Write(Encoding.ASCII.GetBytes(MimeType));
    }

    public void AddXmlPart(string path, Action<XmlWriter> write)
    {
        var entry = _archive.CreateEntry(path, CompressionLevel.Optimal);
        entry.LastWriteTime = FixedTimestamp;
        using (var stream = entry.Open())
        using (var writer = new CleaningXmlWriter(XmlWriter.Create(stream, XmlSettings), _xmlBehavior))
        {
            try
            {
                write(writer);
            }
            catch (ArgumentException exception) when (exception.GetType() == typeof(ArgumentException))
            {
                throw new DocumentValidationException($"ODS: the workbook cannot be written: {exception.Message}");
            }
        }

        _parts.Add((path, "text/xml"));
    }

    /// <summary>Writes a binary part (an image) with its media type.</summary>
    public void AddBinaryPart(string path, string mediaType, ReadOnlySpan<byte> content)
    {
        var entry = _archive.CreateEntry(path, CompressionLevel.Optimal);
        entry.LastWriteTime = FixedTimestamp;
        using (var stream = entry.Open())
        {
            stream.Write(content);
        }

        _parts.Add((path, mediaType));
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        AddXmlPart("META-INF/manifest.xml", writer =>
        {
            writer.WriteStartElement("manifest", "manifest", ManifestNamespace);
            writer.WriteAttributeString("manifest", "version", ManifestNamespace, "1.3");
            Entry(writer, "/", MimeType, "1.3");
            foreach (var (path, mediaType) in _parts)
            {
                Entry(writer, path, mediaType, null);
            }

            writer.WriteEndElement();
        });
        _archive.Dispose();
    }

    private static void Entry(XmlWriter writer, string path, string mediaType, string? version)
    {
        writer.WriteStartElement("manifest", "file-entry", ManifestNamespace);
        writer.WriteAttributeString("manifest", "full-path", ManifestNamespace, path);
        if (version is not null)
        {
            writer.WriteAttributeString("manifest", "version", ManifestNamespace, version);
        }

        writer.WriteAttributeString("manifest", "media-type", ManifestNamespace, mediaType);
        writer.WriteEndElement();
    }
}
