using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;

namespace Algosafe.Core.Search;

/// <summary>
/// Texte d'un fichier, pour l'index de recherche : fichiers texte, documents Office (docx, xlsx, pptx) et OpenDocument
/// (odt, ods, odp). Tout se fait en mémoire : rien n'est écrit sur le disque.
/// </summary>
public static partial class TextExtractor
{
    /// <summary>Taille maximale d'un fichier indexé : au-delà, seul son nom est cherchable.</summary>
    public const long MaxFileSize = 32L << 20;
    private const int MaxChars = 4 << 20;
    private const long MaxZipEntry = 64L << 20; // garde-fou contre une « bombe » zip

    private static readonly HashSet<string> PlainText = new(StringComparer.OrdinalIgnoreCase)
        { ".txt", ".csv", ".tsv", ".md", ".log", ".ini", ".json", ".xml", ".html", ".htm" };
    private static readonly HashSet<string> Markup = new(StringComparer.OrdinalIgnoreCase) { ".xml", ".html", ".htm" };

    /// <summary>Ce type de fichier peut-il être indexé ?</summary>
    public static bool Supports(string name)
    {
        var ext = Path.GetExtension(name);
        return PlainText.Contains(ext) || OfficeParts(ext) is not null;
    }

    /// <summary>Texte du fichier <paramref name="name"/> (null : type non pris en charge ou fichier illisible).</summary>
    public static string? Extract(string name, Stream content)
    {
        var ext = Path.GetExtension(name);
        try
        {
            if (PlainText.Contains(ext))
            {
                var text = Decode(content);
                return Markup.Contains(ext) ? Tags().Replace(text, " ") : text;
            }
            if (OfficeParts(ext) is { } parts) return FromZip(content, parts);
        }
        catch (Exception ex) when (ex is InvalidDataException or XmlException or IOException or DecoderFallbackException or NotSupportedException) { }
        return null;
    }

    /// <summary>Parties XML qui portent le texte, selon le type de document.</summary>
    private static Func<string, bool>? OfficeParts(string ext) => ext.ToLowerInvariant() switch
    {
        ".docx" or ".docm" => p => p == "word/document.xml" || p.StartsWith("word/header", StringComparison.Ordinal)
                                   || p.StartsWith("word/footer", StringComparison.Ordinal) || p is "word/footnotes.xml" or "word/endnotes.xml",
        ".xlsx" or ".xlsm" => p => p == "xl/sharedStrings.xml" || (p.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal) && p.EndsWith(".xml", StringComparison.Ordinal)),
        ".pptx" or ".pptm" => p => (p.StartsWith("ppt/slides/slide", StringComparison.Ordinal) || p.StartsWith("ppt/notesSlides/", StringComparison.Ordinal))
                                   && p.EndsWith(".xml", StringComparison.Ordinal),
        ".odt" or ".ods" or ".odp" => p => p == "content.xml",
        _ => null,
    };

    private static string FromZip(Stream content, Func<string, bool> wanted)
    {
        var text = new StringBuilder();
        using var zip = new ZipArchive(content, ZipArchiveMode.Read, leaveOpen: true);
        foreach (var entry in zip.Entries.Where(e => wanted(e.FullName)).OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            if (entry.Length > MaxZipEntry) continue;
            using var part = entry.Open();
            XmlText(part, text);
            text.Append(' ');
            if (text.Length >= MaxChars) break;
        }
        return text.ToString();
    }

    /// <summary>
    /// Éléments qui séparent deux mots : paragraphe, titre, cellule, tabulation, saut de ligne. Les autres (morceaux de
    /// texte d'une même ligne, <c>w:r</c>, <c>text:span</c>…) peuvent couper un mot en deux : ils n'ajoutent pas d'espace.
    /// </summary>
    private static readonly HashSet<string> Separators = new(StringComparer.Ordinal)
        { "p", "h", "tab", "ptab", "br", "cr", "line-break", "tc", "tr", "table-cell", "table-row", "c", "v", "f", "si", "s",
          "footnote", "endnote", "note", "note-citation", "annotation", "noBreakHyphen", "drawing", "pict", "instrText", "delText", "rPh" };

    /// <summary>Contenu textuel d'un document XML, un espace entre deux paragraphes ou cellules (sinon leurs mots se colleraient).</summary>
    private static void XmlText(Stream xml, StringBuilder text)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, IgnoreComments = true, IgnoreProcessingInstructions = true };
        using var reader = XmlReader.Create(xml, settings);
        while (reader.Read() && text.Length < MaxChars)
        {
            switch (reader.NodeType)
            {
                case XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.SignificantWhitespace:
                    text.Append(reader.Value);
                    break;
                case XmlNodeType.Element or XmlNodeType.EndElement:
                    if (Separators.Contains(reader.LocalName) && text.Length > 0 && text[^1] != ' ') text.Append(' ');
                    break;
            }
        }
    }

    /// <summary>UTF-8 (ou UTF-16 avec sa marque) ; à défaut, Latin-1 (fichiers anciens de Windows).</summary>
    private static string Decode(Stream content)
    {
        using var buffer = new MemoryStream();
        content.CopyTo(buffer);
        var bytes = buffer.GetBuffer().AsSpan(0, (int)Math.Min(buffer.Length, MaxChars));
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFF, 0xFE])) return Encoding.Unicode.GetString(bytes[2..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xFE, 0xFF])) return Encoding.BigEndianUnicode.GetString(bytes[2..]);
        if (bytes.StartsWith((ReadOnlySpan<byte>)[0xEF, 0xBB, 0xBF])) bytes = bytes[3..];
        // Texte plus long que la limite : un caractère coupé en deux à la fin ne doit pas faire prendre tout le texte pour du Latin-1.
        if (buffer.Length > MaxChars)
            for (int back = 1; back <= 3 && back < bytes.Length; back++)
                if ((bytes[^back] & 0xC0) == 0xC0) { bytes = bytes[..^back]; break; }
        try { return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes); }
        catch (DecoderFallbackException) { return Encoding.Latin1.GetString(bytes); }
    }

    [GeneratedRegex("<[^>]*>")]
    private static partial Regex Tags();

    // ---------- Mots ----------

    private const int MinTerm = 2, MaxTerm = 40;

    /// <summary>Mots distincts du texte, en minuscules et sans accents (« Été » → « ete »).</summary>
    public static HashSet<string> Terms(string text, int max = 50_000)
    {
        var terms = new HashSet<string>(StringComparer.Ordinal);
        foreach (var w in Words(text, MinTerm))
        {
            terms.Add(w);
            if (terms.Count >= max) break;
        }
        return terms;
    }

    /// <summary>Mots d'une recherche, normalisés comme ceux de l'index (un seul caractère accepté).</summary>
    public static string[] QueryWords(string query) => Words(query, 1).Distinct(StringComparer.Ordinal).ToArray();

    private static IEnumerable<string> Words(string text, int min)
    {
        var word = new StringBuilder();
        foreach (var c in text.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark) continue;
            if (char.IsLetterOrDigit(c)) { word.Append(char.ToLowerInvariant(c)); continue; }
            if (word.Length >= min && word.Length <= MaxTerm) yield return word.ToString();
            word.Clear();
        }
        if (word.Length >= min && word.Length <= MaxTerm) yield return word.ToString();
    }
}
