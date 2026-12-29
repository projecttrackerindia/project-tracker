using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using ProjectTracker.Api.Domain;

namespace ProjectTracker.Api.Services;

/// <summary>
/// Writes a plain Excel file with one sheet: a bold first row that stays on top, a filter on each column, real dates and numbers.
/// Text is always stored as text, so nothing somebody typed can become a formula.
/// </summary>
public static class Xlsx
{
    private const string Main = "http://schemas.openxmlformats.org/spreadsheetml/2006/main", Rel = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const int MaxText = 32_000; // Excel's own limit is 32,767

    public static byte[] Write(string sheet, IReadOnlyList<string> head, IEnumerable<object?[]> rows)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            void Part(string path, string xml) { using var w = new StreamWriter(zip.CreateEntry(path, CompressionLevel.Fastest).Open(), new UTF8Encoding(false)); w.Write("<?xml version=\"1.0\" encoding=\"UTF-8\" standalone=\"yes\"?>" + xml); }
            Part("[Content_Types].xml", """<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/></Types>""");
            Part("_rels/.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{Rel}/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Part("xl/_rels/workbook.xml.rels", $"""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="{Rel}/worksheet" Target="worksheets/sheet1.xml"/><Relationship Id="rId2" Type="{Rel}/styles" Target="styles.xml"/></Relationships>""");
            Part("xl/workbook.xml", $"""<workbook xmlns="{Main}" xmlns:r="{Rel}"><sheets><sheet name="{sheet}" sheetId="1" r:id="rId1"/></sheets></workbook>""");
            // Styles: 0 plain, 1 bold, 2 a date.
            Part("xl/styles.xml", $"""<styleSheet xmlns="{Main}"><numFmts count="1"><numFmt numFmtId="164" formatCode="d\ mmm\ yyyy"/></numFmts><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><name val="Calibri"/></font></fonts><fills count="2"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill></fills><borders count="1"><border/></borders><cellStyleXfs count="1"><xf/></cellStyleXfs><cellXfs count="3"><xf/><xf fontId="1" applyFont="1"/><xf numFmtId="164" applyNumberFormat="1"/></cellXfs></styleSheet>""");
            using var stream = zip.CreateEntry("xl/worksheets/sheet1.xml", CompressionLevel.Fastest).Open();
            using var x = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false) });
            x.WriteStartDocument(true); x.WriteStartElement("worksheet", Main);
            x.WriteRaw("""<sheetViews><sheetView workbookViewId="0"><pane ySplit="1" topLeftCell="A2" activePane="bottomLeft" state="frozen"/></sheetView></sheetViews><cols>""");
            for (var i = 1; i <= head.Count; i++) x.WriteRaw($"""<col min="{i}" max="{i}" width="{(head[i - 1] is "Title" or "Details" ? 48 : 16)}" customWidth="1"/>""");
            x.WriteRaw("</cols>");
            x.WriteStartElement("sheetData", Main);
            var n = 1;
            Row([.. head], 1);
            foreach (var r in rows) Row(r, 0);
            x.WriteEndElement();
            x.WriteRaw($"""<autoFilter ref="A1:{Column(head.Count - 1)}{n - 1}"/>""");
            x.WriteEndElement();

            void Row(IReadOnlyList<object?> cells, int style)
            {
                x.WriteStartElement("row", Main); x.WriteAttributeString("r", n.ToString(CultureInfo.InvariantCulture));
                for (var i = 0; i < cells.Count; i++)
                {
                    if (cells[i] is null or "") continue;
                    x.WriteStartElement("c", Main); x.WriteAttributeString("r", Column(i) + n);
                    if (cells[i] is DateOnly or decimal)
                    {
                        if (cells[i] is DateOnly) x.WriteAttributeString("s", "2");
                        x.WriteElementString("v", Main, cells[i] is DateOnly d ? (d.DayNumber - new DateOnly(1899, 12, 30).DayNumber).ToString(CultureInfo.InvariantCulture) : ((decimal)cells[i]!).ToString(CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        if (style > 0) x.WriteAttributeString("s", "1");
                        x.WriteAttributeString("t", "inlineStr"); x.WriteStartElement("is", Main); x.WriteStartElement("t", Main); x.WriteAttributeString("xml", "space", null, "preserve");
                        x.WriteString(Clean(cells[i]!.ToString()!)); x.WriteEndElement(); x.WriteEndElement();
                    }
                    x.WriteEndElement();
                }
                x.WriteEndElement(); n++;
            }
        }
        return ms.ToArray();
    }

    private static string Column(int i) => i < 26 ? ((char)('A' + i)).ToString() : Column(i / 26 - 1) + (char)('A' + i % 26);

    /// <summary>Leaves out what XML can't hold, such as half of an emoji cut off at a length limit.</summary>
    private static string Clean(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var r in s.EnumerateRunes()) if (r.Value is '\t' or '\n' or >= 32 and not (0xFFFD or 0xFFFE or 0xFFFF)) sb.Append(r.ToString());
        return sb.Length > MaxText ? Clean(sb.ToString(0, MaxText)) : sb.ToString();
    }
}
