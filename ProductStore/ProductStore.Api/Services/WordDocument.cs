using System.IO.Compression;
using System.Net;
using System.Text;

namespace ProductStore.Api.Services;

public sealed record WordSection(string Title, string Intro, string[] Headers, IReadOnlyList<string[]> Rows);

/// Word opens a plain WordprocessingML package, so the backup needs no Office library on the server.
public static class WordDocument
{
    private const int ContentWidth = 9638;

    public static byte[] Build(string title, string subtitle, IReadOnlyList<WordSection> sections)
    {
        var body = new StringBuilder();
        body.Append(Paragraph(title, bold: true, size: 36, color: "21182D"));
        body.Append(Paragraph(subtitle, size: 20, color: "75667F"));
        foreach (var section in sections)
        {
            body.Append(Paragraph(section.Title, bold: true, size: 26, color: "7C3AED"));
            if (section.Intro.Length > 0) body.Append(Paragraph(section.Intro, size: 18, color: "75667F"));
            body.Append(Table(section.Headers, section.Rows));
            body.Append(Paragraph("", size: 16));
        }
        var document = $"""
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>{body}<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1134" w:right="1134" w:bottom="1134" w:left="1134" w:header="708" w:footer="708" w:gutter="0"/></w:sectPr></w:body></w:document>
        """;

        using var stream = new MemoryStream();
        using (var zip = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            Write(zip, "[Content_Types].xml", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/></Types>
            """);
            Write(zip, "_rels/.rels", """
            <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
            """);
            Write(zip, "word/document.xml", document);
        }
        return stream.ToArray();
    }

    private static void Write(ZipArchive zip, string name, string content)
    {
        var entry = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(content);
    }

    private static string Table(string[] headers, IReadOnlyList<string[]> rows)
    {
        var width = ContentWidth / Math.Max(1, headers.Length);
        var cells = headers.Select(header => Cell(header, width, bold: true, shade: "EFE7FF"));
        var head = $"<w:tr>{string.Concat(cells)}</w:tr>";
        var text = rows.Select(row => $"<w:tr>{string.Concat(headers.Select((_, index) =>
            Cell(index < row.Length ? row[index] : "", width, bold: false, shade: "")))}</w:tr>");
        return $"""
        <w:tbl><w:tblPr><w:tblW w:w="5000" w:type="pct"/><w:tblBorders><w:top w:val="single" w:sz="4" w:space="0" w:color="DDD6F3"/><w:left w:val="single" w:sz="4" w:space="0" w:color="DDD6F3"/><w:bottom w:val="single" w:sz="4" w:space="0" w:color="DDD6F3"/><w:right w:val="single" w:sz="4" w:space="0" w:color="DDD6F3"/><w:insideH w:val="single" w:sz="4" w:space="0" w:color="EEE8F8"/><w:insideV w:val="single" w:sz="4" w:color="EEE8F8"/></w:tblBorders><w:tblCellMar><w:top w:w="70" w:type="dxa"/><w:left w:w="100" w:type="dxa"/><w:bottom w:w="70" w:type="dxa"/><w:right w:w="100" w:type="dxa"/></w:tblCellMar></w:tblPr><w:tblGrid>{string.Concat(headers.Select(_ => $"<w:gridCol w:w=\"{width}\"/>"))}</w:tblGrid>{head}{string.Concat(text)}</w:tbl>
        """;
    }

    private static string Cell(string value, int width, bool bold, string shade) =>
        $"<w:tc><w:tcPr><w:tcW w:w=\"{width}\" w:type=\"dxa\"/>" +
        (shade.Length > 0 ? $"<w:shd w:val=\"clear\" w:color=\"auto\" w:fill=\"{shade}\"/>" : "") +
        $"</w:tcPr>{Paragraph(value, bold, 18, "21182D")}</w:tc>";

    private static string Paragraph(string value, bool bold = false, int size = 20, string color = "21182D")
    {
        var safe = (value ?? "").Replace("\r", " ").Replace("\n", " ");
        return $"<w:p><w:pPr><w:spacing w:before=\"40\" w:after=\"40\"/></w:pPr><w:r><w:rPr>" +
            (bold ? "<w:b/>" : "") + $"<w:sz w:val=\"{size}\"/><w:color w:val=\"{color}\"/></w:rPr>" +
            $"<w:t xml:space=\"preserve\">{WebUtility.HtmlEncode(safe)}</w:t></w:r></w:p>";
    }
}
