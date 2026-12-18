using System.Buffers.Binary;

namespace Reglet;

/// <summary>A placed image in the PDF (resource name and display size in points).</summary>
internal sealed record PdfImageHandle(string ResourceName, double Width, double Height);

/// <summary>
/// embeds images as XObjects: JPEG directly via DCTDecode, PNG decoded via zlib (with a soft
/// mask for transparency).
/// unsupported formats are clearly rejected; the place of a PNG with damaged data stays empty (reported).
/// </summary>
internal sealed class PdfImageManager
{
    private readonly PdfFileWriter _file;
    private readonly PdfResourceManager _resources;
    private readonly ResourceLimits _limits;
    private readonly UnsupportedFeatureHandler _handler;
    private readonly bool _pdfA;
    private readonly Dictionary<ImageBlock, PdfImageHandle> _images = new();

    // The resource of each picture written, by its type and bytes: two blocks of one picture (an image that stands twice in an
    // HTML document) share it.
    private readonly Dictionary<string, string> _written = new(StringComparer.Ordinal);

    public PdfImageManager(PdfFileWriter file, PdfResourceManager resources, ResourceLimits limits, UnsupportedFeatureHandler handler, bool pdfA = false)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentNullException.ThrowIfNull(limits);
        ArgumentNullException.ThrowIfNull(handler);
        _file = file;
        _resources = resources;
        _limits = limits;
        _handler = handler;
        _pdfA = pdfA;
    }

    public PdfImageHandle GetImage(ImageBlock image)
    {
        ArgumentNullException.ThrowIfNull(image);

        if (_images.TryGetValue(image, out var existing))
        {
            return existing;
        }

        var (width, height) = ImageLayout.Resolve(image);
        Check(image);
        var data = image.RawData;
        var key = image.MediaType + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data.Span));
        if (!_written.TryGetValue(key, out var resourceName))
        {
            var objectNumber = _file.ReserveObject();
            if (image.MediaType == ImageMediaType.Jpeg)
            {
                WriteJpeg(objectNumber, data.Span);
            }
            else
            {
                WritePng(objectNumber, data.Span);
            }

            resourceName = _resources.AddImage($"image:{_written.Count + 1}", objectNumber);
            _written[key] = resourceName;
        }

        var handle = new PdfImageHandle(resourceName, width.Points, height.Points);
        _images[image] = handle;
        return handle;
    }

    public void Check(ImageBlock image) => ImageGuard.Check(image, _limits);

    private void WriteJpeg(int objectNumber, ReadOnlySpan<byte> data)
    {
        var metadata = ImageMetadataReader.Read(data, ImageMediaType.Jpeg);
        var colorSpace = metadata.Components switch
        {
            1 => "/DeviceGray",
            3 => "/DeviceRGB",

            // The output intent of PDF/A is sRGB, which allows no DeviceCMYK. Adobe's programs store CMYK inverted and
            // mark it (APP14).
            4 when !_pdfA => "/DeviceCMYK" + (HasAdobeMarker(data) ? " /Decode [1 0 1 0 1 0 1 0]" : string.Empty),
            4 => throw new UnsupportedFeatureException("A CMYK JPEG is not allowed in PDF/A with an sRGB output intent."),
            _ => throw new UnsupportedFeatureException(
                $"Only grayscale, RGB and CMYK JPEG are supported (found: {metadata.Components} components)."),
        };

        _file.WriteStreamObject(
            objectNumber,
            data,
            $"/Type /XObject /Subtype /Image /Width {metadata.PixelWidth} /Height {metadata.PixelHeight} "
            + $"/ColorSpace {colorSpace} /BitsPerComponent 8 /Filter /DCTDecode");
    }

    private static bool HasAdobeMarker(ReadOnlySpan<byte> data)
    {
        for (var offset = 2; offset + 9 <= data.Length && data[offset] == 0xFF && data[offset + 1] != 0xDA;)
        {
            if (data[offset + 1] == 0xFF)
            {
                offset++; // a fill byte
                continue;
            }

            if (data[offset + 1] == 0xEE && data.Slice(offset + 4, 5).SequenceEqual("Adobe"u8))
            {
                return true;
            }

            offset += 2 + BinaryPrimitives.ReadUInt16BigEndian(data[(offset + 2)..]);
        }

        return false;
    }

    private void WritePng(int objectNumber, ReadOnlySpan<byte> data)
    {
        PdfImageData decoded;
        try
        {
            decoded = PdfPngDecoder.Decode(data);
        }
        catch (ImageException exception)
        {
            // One damaged picture does not cost the document: an empty form XObject keeps its place and alternative text.
            _handler.ReportOnce($"PDF: a damaged PNG image is left out ({exception.Message})");
            _file.WriteStreamObject(objectNumber, [], "/Type /XObject /Subtype /Form /BBox [0 0 1 1]");
            return;
        }

        var compressed = PdfStreamCompressor.Compress(decoded.Samples);

        // Transparency becomes a soft mask (ISO 32000-1, 11.6.5.3) instead of being laid over
        // white, so that a logo keeps the background it is placed on.
        var softMask = string.Empty;
        if (decoded.Alpha is { } alpha)
        {
            var maskObject = _file.ReserveObject();
            _file.WriteStreamObject(
                maskObject,
                PdfStreamCompressor.Compress(alpha),
                $"/Type /XObject /Subtype /Image /Width {decoded.Width} /Height {decoded.Height} "
                + "/ColorSpace /DeviceGray /BitsPerComponent 8 /Filter /FlateDecode");
            softMask = $" /SMask {maskObject} 0 R";
        }

        _file.WriteStreamObject(
            objectNumber,
            compressed,
            $"/Type /XObject /Subtype /Image /Width {decoded.Width} /Height {decoded.Height} "
            + $"/ColorSpace {decoded.ColorSpace} /BitsPerComponent 8 /Filter /FlateDecode{softMask}");
    }
}
