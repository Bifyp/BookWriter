using BookWriter.Models;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Xml;
using System.Xml.Linq;

namespace BookWriter.Services;

public sealed class ManuscriptImportService
{
    private const int MaxFileBytes = 20 * 1024 * 1024;
    private const int MaxWordXmlBytes = 12 * 1024 * 1024;
    private const int MaxTextLength = 2_000_000;
    private const int MaxParagraphs = 30_000;

    public static bool IsProject(string path)
        => string.Equals(Path.GetExtension(path), ".bookproject", StringComparison.OrdinalIgnoreCase);

    public Book Import(string path)
    {
        using var source = File.OpenRead(path);
        if (source.Length == 0) throw new InvalidDataException("Файл пуст.");
        if (source.Length > MaxFileBytes)
            throw new InvalidDataException("Импорт поддерживает файлы до 20 МБ.");

        FlowDocument document;
        switch (Path.GetExtension(path).ToLowerInvariant())
        {
            case ".txt":
            case ".md":
            case ".markdown":
                document = ReadPlainText(source);
                break;
            case ".rtf":
                document = ReadRtf(source);
                break;
            case ".docx":
                document = ReadWord(source);
                break;
            default:
                throw new InvalidDataException("Выберите .bookproject, .docx, .rtf, .txt или .md.");
        }

        if (string.IsNullOrWhiteSpace(new TextRange(document.ContentStart, document.ContentEnd).Text))
            throw new InvalidDataException("Не найден текст для импорта.");
        var chapter = new Chapter { Title = "Глава 1", Order = 0, Document = document };
        chapter.SaveDocumentToRtf();
        if (string.IsNullOrEmpty(chapter.RtfContent))
            throw new InvalidDataException("Не удалось преобразовать рукопись в редактируемый проект.");

        return new Book
        {
            Title = Path.GetFileNameWithoutExtension(path),
            Chapters = new List<Chapter> { chapter },
            FilePath = null
        };
    }

    private static FlowDocument ReadPlainText(Stream source)
    {
        var document = new FlowDocument();
        // Honor Unicode BOMs, otherwise use strict UTF-8 rather than quietly replacing letters.
        using var reader = new StreamReader(source, new UTF8Encoding(false, true), true, 4096, leaveOpen: true);
        int length = 0;
        try
        {
            while (reader.ReadLine() is { } line)
            {
                length += line.Length + 1;
                CheckTextLimits(length, document.Blocks.Count + 1);
                document.Blocks.Add(new Paragraph(new Run(line)));
            }
        }
        catch (DecoderFallbackException ex)
        {
            throw new InvalidDataException("Текст не читается. Пересохраните файл в UTF-8 и повторите импорт.", ex);
        }
        return document;
    }

    private static FlowDocument ReadRtf(Stream source)
    {
        Span<byte> signature = stackalloc byte[5];
        if (source.ReadAtLeast(signature, signature.Length, throwIfEndOfStream: false) != signature.Length ||
            !signature.SequenceEqual("{\\rtf"u8))
            throw new InvalidDataException("Не удалось распознать формат RTF.");

        source.Position = 0;
        var document = new FlowDocument();
        var range = new TextRange(document.ContentStart, document.ContentEnd);
        range.Load(source, DataFormats.Rtf);
        CheckTextLimits(range.Text.Length, document.Blocks.Count);
        return document;
    }

    private static FlowDocument ReadWord(Stream source)
    {
        using var zip = new ZipArchive(source, ZipArchiveMode.Read, leaveOpen: true);
        var entry = zip.GetEntry("word/document.xml");
        if (entry == null || entry.Length > MaxWordXmlBytes)
            throw new InvalidDataException("Основной текст DOCX отсутствует или слишком большой.");

        using var entryStream = entry.Open();
        using var reader = XmlReader.Create(entryStream, new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = MaxWordXmlBytes
        });
        var xml = XDocument.Load(reader);
        XNamespace w = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        if (xml.Root?.Name != w + "document")
        {
            w = "http://purl.oclc.org/ooxml/wordprocessingml/main";
            if (xml.Root?.Name != w + "document")
                throw new InvalidDataException("Не удалось распознать документ Word.");
        }
        var body = xml.Root?.Element(w + "body") ??
            throw new InvalidDataException("В документе Word не найден основной текст.");

        var document = new FlowDocument();
        int length = 0;
        foreach (var original in body.Descendants(w + "p"))
        {
            var paragraph = new Paragraph();
            foreach (var run in original.Descendants(w + "r"))
            {
                // Ignore tracked deletions and avoid counting a nested text box twice.
                if (run.Ancestors(w + "p").FirstOrDefault() != original ||
                    run.Ancestors(w + "del").Any() || run.Ancestors(w + "moveFrom").Any())
                    continue;

                var text = string.Concat(run.Elements().Select(node =>
                    node.Name == w + "t" ? node.Value :
                    node.Name == w + "tab" ? "\t" :
                    node.Name == w + "br" || node.Name == w + "cr" ? "\n" :
                    string.Empty));
                if (text.Length == 0) continue;
                length += text.Length;
                CheckTextLimits(length, document.Blocks.Count + 1);
                var inline = new Run(text);
                var properties = run.Element(w + "rPr");
                if (IsOn(properties?.Element(w + "b"), w)) inline.FontWeight = FontWeights.Bold;
                if (IsOn(properties?.Element(w + "i"), w)) inline.FontStyle = FontStyles.Italic;
                paragraph.Inlines.Add(inline);
            }

            var style = (string?)original.Element(w + "pPr")?.Element(w + "pStyle")?.Attribute(w + "val");
            if (style is "Title" or "Heading1" or "Heading2" or "Heading3")
            {
                paragraph.FontWeight = FontWeights.SemiBold;
                paragraph.FontSize = style is "Title" or "Heading1" ? 22 : 17;
            }
            CheckTextLimits(length, document.Blocks.Count + 1);
            document.Blocks.Add(paragraph);
        }
        return document;
    }

    private static bool IsOn(XElement? element, XNamespace w)
        => element != null && (string?)element.Attribute(w + "val") is not ("0" or "false" or "off");

    private static void CheckTextLimits(int length, int paragraphs)
    {
        if (length > MaxTextLength || paragraphs > MaxParagraphs)
            throw new InvalidDataException("Рукопись слишком большая. Разделите её на несколько файлов.");
    }
}
