using BookWriter.Models;
using BookWriter.Services;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Windows;
using System.Windows.Documents;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var dir = Directory.CreateTempSubdirectory("BookWriter-import-");
        try
        {
            var txt = Path.Combine(dir.FullName, "Рукопись.TXT");
            var md = Path.Combine(dir.FullName, "outline.md");
            var rtf = Path.Combine(dir.FullName, "scene.rtf");
            var docx = Path.Combine(dir.FullName, "draft.docx");
            File.WriteAllText(txt, "Первый абзац\n\nDrugi akapit.", Encoding.UTF8);
            File.WriteAllText(md, "# Outline\n\n- Scene 01");
            File.WriteAllText(rtf, @"{\rtf1\ansi \b A bold sentence\b0\par The second paragraph.}");
            using (var zip = ZipFile.Open(docx, ZipArchiveMode.Create))
            using (var xml = new StreamWriter(zip.CreateEntry("word/document.xml").Open()))
                xml.Write("""
                    <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main">
                      <w:body>
                        <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>Chapter One</w:t></w:r></w:p>
                        <w:p><w:r><w:rPr><w:b/></w:rPr><w:t>Bold Word</w:t></w:r><w:r><w:tab/><w:t>Second</w:t></w:r></w:p>
                      </w:body>
                    </w:document>
                    """);

            var import = new ManuscriptImportService();
            Check(import, txt, "Первый абзац", "Drugi akapit.");
            Check(import, md, "# Outline", "- Scene 01");
            Check(import, rtf, "A bold sentence", "The second paragraph.");
            var book = Check(import, docx, "Chapter One", "Bold Word");
            var bold = ((Paragraph)book.Chapters[0].Document!.Blocks.LastBlock).Inlines.FirstInline as Run;
            Require(bold?.FontWeight == FontWeights.Bold, "DOCX inline bold not preserved");

            var project = Path.Combine(dir.FullName, "draft.bookproject");
            var projects = new BookProjectService();
            projects.Save(book, project);
            var reloaded = projects.Load(project);
            Require(reloaded.Chapters.Single().GetPlainText().Contains("Bold Word"), "DOCX project round-trip failed");
            Require(ManuscriptImportService.IsProject(project), "native extension not recognised");

            var invalid = Path.Combine(dir.FullName, "invalid.docx");
            File.WriteAllText(invalid, "Not a ZIP archive");
            Reject(import, invalid);
            var blank = Path.Combine(dir.FullName, "blank.txt");
            File.WriteAllText(blank, "  ");
            Reject(import, blank);
            Console.WriteLine("Passed: TXT Unicode, Markdown, RTF, DOCX formatting, project round-trip, bad DOCX and blank TXT.");
        }
        finally { dir.Delete(recursive: true); }
    }

    private static Book Check(ManuscriptImportService import, string source, params string[] expected)
    {
        var oldBytes = File.ReadAllBytes(source);
        var book = import.Import(source);
        Require(book.FilePath == null && book.Title == Path.GetFileNameWithoutExtension(source), "import should create a new unsaved project");
        Require(File.ReadAllBytes(source).SequenceEqual(oldBytes), "source was modified");
        var text = book.Chapters.Single().GetPlainText();
        Require(expected.All(part => text.Contains(part)), "import lost expected text");
        return book;
    }

    private static void Reject(ManuscriptImportService import, string file)
    {
        try { import.Import(file); }
        catch (InvalidDataException) { return; }
        throw new Exception("Invalid file was accepted.");
    }

    private static void Require(bool expected, string message)
    {
        if (!expected) throw new Exception(message);
    }
}
