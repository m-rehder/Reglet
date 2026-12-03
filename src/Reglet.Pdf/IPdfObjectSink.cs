namespace Reglet;

/// <summary>Where PDF objects are written: a new file (<see cref="PdfFileWriter"/>) or an incremental update.</summary>
internal interface IPdfObjectSink
{
    /// <summary>Writes an object with the given number.</summary>
    void WriteObject(int objectNumber, Action<PdfTokenWriter> body);

    /// <summary>Writes a stream object with its data and further dictionary entries.</summary>
    void WriteStreamObject(int objectNumber, ReadOnlySpan<byte> data, string? extraDictionary = null);
}
