namespace Reglet;

/// <summary>
/// Encrypts the strings and streams of objects as they are written: of a new file (<see cref="PdfStandardSecurity"/>)
/// or of an incremental update of an encrypted file with its own key and method (<see cref="PdfDecryptor"/>).
/// </summary>
internal interface IPdfEncryptor
{
    /// <summary>Encrypts a string of the object.</summary>
    byte[] Encrypt(byte[] data, int objectNumber);

    /// <summary>Encrypts the data of a stream object.</summary>
    byte[] EncryptStream(byte[] data, int objectNumber);
}
