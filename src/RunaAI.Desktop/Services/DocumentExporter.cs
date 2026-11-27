using System.IO;
using System.IO.Packaging;
using System.Security;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace RunaAI.Desktop.Services;

public static class DocumentExporter
{
    public const string SaveFilter = "Word document (*.docx)|*.docx|Text file (*.txt)|*.txt";

    public static void Save(string path, string title, DateTime createdAt, string transcript)
    {
        if (Path.GetExtension(path).Equals(".txt", StringComparison.OrdinalIgnoreCase))
        {
            File.WriteAllText(path, $"{title}\r\n{createdAt:g}\r\n\r\n{transcript}\r\n", new UTF8Encoding(true));
        }
        else
        {
            WriteDocx(path, title, createdAt, transcript);
        }
    }

    /// <summary>Opens the Windows print dialog; choose "Microsoft Print to PDF" to create a PDF.</summary>
    public static void Print(string title, DateTime createdAt, string transcript)
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true) return;

        var document = new FlowDocument
        {
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = 13,
            PagePadding = new Thickness(72),
            ColumnWidth = double.PositiveInfinity,
            PageWidth = dialog.PrintableAreaWidth,
            PageHeight = dialog.PrintableAreaHeight,
        };
        document.Blocks.Add(new Paragraph(new Run(title)) { FontSize = 22, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
        document.Blocks.Add(new Paragraph(new Run(createdAt.ToString("g"))) { Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 0, 18) });
        foreach (var paragraph in SplitParagraphs(transcript))
        {
            document.Blocks.Add(new Paragraph(new Run(paragraph)) { LineHeight = 20 });
        }
        dialog.PrintDocument(((IDocumentPaginatorSource)document).DocumentPaginator, title);
    }

    private static IEnumerable<string> SplitParagraphs(string text) =>
        text.Replace("\r\n", "\n").Split('\n').Select(line => line.TrimEnd());

    private static void WriteDocx(string path, string title, DateTime createdAt, string transcript)
    {
        const string wordNamespace = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
        var body = new StringBuilder();
        body.Append(Paragraph(title, "<w:b/><w:sz w:val=\"36\"/>"));
        body.Append(Paragraph(createdAt.ToString("g"), "<w:color w:val=\"808080\"/>"));
        body.Append(Paragraph("", ""));
        foreach (var paragraph in SplitParagraphs(transcript)) body.Append(Paragraph(paragraph, ""));

        var documentXml =
            $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:document xmlns:w="{wordNamespace}"><w:body>{body}<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1440" w:right="1440" w:bottom="1440" w:left="1440" w:header="708" w:footer="708" w:gutter="0"/></w:sectPr></w:body></w:document>""";

        if (File.Exists(path)) File.Delete(path);
        using var package = Package.Open(path, FileMode.CreateNew);
        var part = package.CreatePart(
            new Uri("/word/document.xml", UriKind.Relative),
            "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml",
            CompressionOption.Normal);
        using (var writer = new StreamWriter(part.GetStream(), new UTF8Encoding(false)))
        {
            writer.Write(documentXml);
        }
        package.CreateRelationship(part.Uri, TargetMode.Internal,
            "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument");
        package.PackageProperties.Title = title;
        package.PackageProperties.Creator = "RunaAI";
    }

    private static string Paragraph(string text, string runProperties)
    {
        var properties = runProperties.Length == 0 ? "" : $"<w:rPr>{runProperties}</w:rPr>";
        return $"<w:p><w:r>{properties}<w:t xml:space=\"preserve\">{SecurityElement.Escape(text)}</w:t></w:r></w:p>";
    }
}
