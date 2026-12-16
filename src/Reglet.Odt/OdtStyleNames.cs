using System.Globalization;
using System.Text;
using System.Xml;

namespace Reglet;

/// <summary>
/// The ODF name of a model style: a style name must be an NCName, so a character it may not hold (a space, a leading
/// digit as in Word's id "1Char") is written as its hexadecimal code between underscores, as LibreOffice does
/// ("Text_20_body"), with the name itself as <c>style:display-name</c>.
/// </summary>
internal static class OdtStyleNames
{
    public static string Of(string name)
    {
        if (NumberingDefinition.IsNcName(name))
        {
            return name;
        }

        var encoded = new StringBuilder(name.Length + 8);
        foreach (var character in name)
        {
            if (encoded.Length == 0 ? XmlConvert.IsStartNCNameChar(character) : XmlConvert.IsNCNameChar(character))
            {
                encoded.Append(character);
            }
            else
            {
                encoded.Append('_').Append(((int)character).ToString("x2", CultureInfo.InvariantCulture)).Append('_');
            }
        }

        return encoded.ToString();
    }

    /// <summary>Writes <c>style:name</c> and, when the name had to be encoded, <c>style:display-name</c>.</summary>
    public static void Write(XmlWriter writer, string name)
    {
        var encoded = Of(name);
        writer.WriteAttributeString("style", "name", OdtNamespaces.Style, encoded);
        if (encoded != name)
        {
            writer.WriteAttributeString("style", "display-name", OdtNamespaces.Style, name);
        }
    }
}
