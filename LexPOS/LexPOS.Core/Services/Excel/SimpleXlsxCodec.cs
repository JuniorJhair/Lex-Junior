using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using LexPOS.Core.Security;

namespace LexPOS.Core.Services.Excel;

public sealed record XlsxSheetData(
    string Name,
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows,
    bool NeutralizeFormulas = true
);

public sealed record ParsedSpreadsheetTable(
    IReadOnlyList<string> Headers,
    IReadOnlyList<IReadOnlyList<string>> Rows
);

/// <summary>
/// Lector y escritor nativo OpenXML (.xlsx) usando ZipArchive y XML estricto sin dependencias externas.
/// Protegido contra Zip-Bomb, XXE (DTD prohibido) y corrupción de códigos de barra largos en Excel.
/// </summary>
public static class SimpleXlsxCodec
{
    public const int MaxFileBytes = 8 * 1024 * 1024;
    private const long MaxUncompressedBytes = 24 * 1024 * 1024;
    public const int MaxImportRows = 15_000;

    public static byte[] BuildWorkbook(IReadOnlyList<XlsxSheetData> sheets)
    {
        if (sheets == null || sheets.Count == 0)
            throw new ArgumentException("Se requiere al menos una hoja Excel.");

        var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var sanitizedSheets = new List<XlsxSheetData>(sheets.Count);
        foreach (var s in sheets)
        {
            string cleanName = SanitizeSheetName(s.Name, usedNames);
            usedNames.Add(cleanName);
            sanitizedSheets.Add(s with { Name = cleanName });
        }

        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            WriteZipXml(zip, "[Content_Types].xml", BuildContentTypesXml(sanitizedSheets.Count));
            WriteZipXml(zip, "_rels/.rels", BuildRootRelsXml());
            WriteZipXml(zip, "xl/workbook.xml", BuildWorkbookXml(sanitizedSheets));
            WriteZipXml(zip, "xl/_rels/workbook.xml.rels", BuildWorkbookRelsXml(sanitizedSheets.Count));
            WriteZipXml(zip, "xl/styles.xml", BuildStylesXml());

            for (int i = 0; i < sanitizedSheets.Count; i++)
            {
                WriteZipXml(zip, $"xl/worksheets/sheet{i + 1}.xml", BuildSheetXml(sanitizedSheets[i]));
            }
        }
        return ms.ToArray();
    }

    public static ParsedSpreadsheetTable ParseSpreadsheet(string fileName, byte[] bytes)
    {
        if (bytes == null || bytes.Length == 0)
            throw new ArgumentException("El archivo está vacío.");
        if (bytes.Length > MaxFileBytes)
            throw new ArgumentException("El archivo supera el límite máximo permitido de 8 MB.");

        string ext = Path.GetExtension(fileName ?? "").ToLowerInvariant();
        if (ext == ".csv" || ext == ".txt")
            return ParseCsv(bytes);

        if (ext != ".xlsx" && (bytes.Length < 2 || bytes[0] != 0x50 || bytes[1] != 0x4B))
            throw new ArgumentException("Formato no soportado. Usa un archivo .xlsx o .csv válido.");

        return ParseXlsx(bytes);
    }

    public static ParsedSpreadsheetTable ParseXlsx(byte[] xlsxBytes)
    {
        using var ms = new MemoryStream(xlsxBytes, writable: false);
        using var zip = new ZipArchive(ms, ZipArchiveMode.Read, leaveOpen: false);

        long totalUncompressed = 0;
        foreach (var entry in zip.Entries)
        {
            if (entry.Length < 0 || entry.Length > MaxUncompressedBytes)
                throw new InvalidOperationException("El archivo Excel excede los límites seguros de descompresión.");
            totalUncompressed = checked(totalUncompressed + entry.Length);
            if (totalUncompressed > MaxUncompressedBytes)
                throw new InvalidOperationException("Archivo comprimido anormalmente grande (protección Zip-Bomb).");
        }

        var sharedStrings = new List<string>();
        var ssEntry = zip.GetEntry("xl/sharedStrings.xml");
        if (ssEntry != null)
        {
            var ssDoc = LoadSecureXml(ssEntry);
            XNamespace ns = ssDoc.Root?.Name.Namespace ?? XNamespace.None;
            foreach (var si in ssDoc.Root?.Elements(ns + "si") ?? Enumerable.Empty<XElement>())
            {
                // Concatena <t> directo o varios <r><t> de texto enriquecido
                string val = string.Concat(si.Descendants(ns + "t").Select(t => t.Value));
                sharedStrings.Add(val);
            }
        }

        // Resolver primera hoja desde workbook.xml o sheet1.xml
        ZipArchiveEntry? firstSheet = zip.GetEntry("xl/worksheets/sheet1.xml")
            ?? zip.Entries
                .Where(e => e.FullName.StartsWith("xl/worksheets/sheet", StringComparison.OrdinalIgnoreCase) && e.FullName.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .OrderBy(e => e.FullName, StringComparer.OrdinalIgnoreCase)
                .FirstOrDefault();

        if (firstSheet == null)
            throw new InvalidOperationException("No se encontró ninguna hoja de datos dentro del .xlsx.");

        var doc = LoadSecureXml(firstSheet);
        XNamespace sNs = doc.Root?.Name.Namespace ?? XNamespace.None;
        var sheetData = doc.Root?.Element(sNs + "sheetData")
            ?? throw new InvalidOperationException("Hoja Excel inválida.");

        var allRows = new List<List<string>>();
        int maxCols = 0;

        foreach (var rowEl in sheetData.Elements(sNs + "row"))
        {
            if (allRows.Count > MaxImportRows + 1)
                throw new InvalidOperationException($"El archivo supera el máximo permitido de {MaxImportRows} filas por lote.");

            var rowValues = new List<string>();
            int fallbackColIdx = 0;

            foreach (var cEl in rowEl.Elements(sNs + "c"))
            {
                string? refAttr = cEl.Attribute("r")?.Value;
                int colIdx = !string.IsNullOrEmpty(refAttr) ? ColumnRefToIndex(refAttr) : fallbackColIdx;
                fallbackColIdx = colIdx + 1;

                while (rowValues.Count <= colIdx)
                    rowValues.Add(string.Empty);

                string cellType = cEl.Attribute("t")?.Value ?? "";
                string value = ExtractCellValue(cEl, sNs, cellType, sharedStrings);
                rowValues[colIdx] = value;
            }

            if (rowValues.Any(v => !string.IsNullOrWhiteSpace(v)))
            {
                maxCols = Math.Max(maxCols, rowValues.Count);
                allRows.Add(rowValues);
            }
        }

        if (allRows.Count == 0)
            throw new InvalidOperationException("La hoja Excel no contiene encabezados ni filas.");

        var headers = NormalizeRowWidth(allRows[0], maxCols)
            .Select((h, i) => string.IsNullOrWhiteSpace(h) ? $"Columna{i + 1}" : TextSanitizer.SanitizeSingleLine(h, 80))
            .ToList();

        var dataRows = new List<IReadOnlyList<string>>(Math.Max(0, allRows.Count - 1));
        for (int i = 1; i < allRows.Count; i++)
        {
            dataRows.Add(NormalizeRowWidth(allRows[i], maxCols));
        }

        return new ParsedSpreadsheetTable(headers, dataRows);
    }

    public static ParsedSpreadsheetTable ParseCsv(byte[] bytes)
    {
        string text = DecodeTextAuto(bytes);
        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var nonEmpty = lines.Where(l => !string.IsNullOrWhiteSpace(l)).Take(MaxImportRows + 2).ToList();
        if (nonEmpty.Count == 0)
            throw new InvalidOperationException("El archivo CSV está vacío.");
        if (nonEmpty.Count > MaxImportRows + 1)
            throw new InvalidOperationException($"El CSV supera el máximo de {MaxImportRows} filas por lote.");

        char delimiter = DetectCsvDelimiter(nonEmpty[0]);
        var parsedRows = nonEmpty.Select(l => SplitCsvLine(l, delimiter)).ToList();
        int maxCols = parsedRows.Max(r => r.Count);

        var headers = NormalizeRowWidth(parsedRows[0], maxCols)
            .Select((h, i) => string.IsNullOrWhiteSpace(h) ? $"Columna{i + 1}" : TextSanitizer.SanitizeSingleLine(h, 80))
            .ToList();
        var dataRows = parsedRows.Skip(1).Select(r => (IReadOnlyList<string>)NormalizeRowWidth(r, maxCols)).ToList();
        return new ParsedSpreadsheetTable(headers, dataRows);
    }

    private static string ExtractCellValue(XElement cEl, XNamespace ns, string cellType, List<string> sharedStrings)
    {
        if (cellType == "inlineStr")
        {
            var isEl = cEl.Element(ns + "is");
            if (isEl == null) return string.Empty;
            return string.Concat(isEl.Descendants(ns + "t").Select(t => t.Value));
        }

        string rawV = cEl.Element(ns + "v")?.Value ?? string.Empty;
        if (cellType == "s" && int.TryParse(rawV, NumberStyles.Integer, CultureInfo.InvariantCulture, out int ssIdx))
        {
            return ssIdx >= 0 && ssIdx < sharedStrings.Count ? sharedStrings[ssIdx] : string.Empty;
        }
        if (cellType == "b")
        {
            return rawV == "1" ? "SI" : "NO";
        }
        return rawV;
    }

    private static XDocument LoadSecureXml(ZipArchiveEntry entry)
    {
        using var stream = entry.Open();
        using var capped = new MemoryStream();
        byte[] buffer = new byte[16384];
        long read = 0;
        int n;
        while ((n = stream.Read(buffer, 0, buffer.Length)) > 0)
        {
            read += n;
            if (read > MaxUncompressedBytes)
                throw new InvalidOperationException("XML interno excede tamaño seguro.");
            capped.Write(buffer, 0, n);
        }
        capped.Position = 0;

        var settings = new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 20_000_000,
            MaxCharactersFromEntities = 1024
        };
        using var reader = XmlReader.Create(capped, settings);
        return XDocument.Load(reader);
    }

    private static int ColumnRefToIndex(string cellRef)
    {
        int col = 0;
        foreach (char ch in cellRef)
        {
            if (ch >= 'A' && ch <= 'Z')
                col = col * 26 + (ch - 'A' + 1);
            else if (ch >= 'a' && ch <= 'z')
                col = col * 26 + (ch - 'a' + 1);
            else
                break;
        }
        return Math.Max(0, col - 1);
    }

    private static string IndexToColumnLetters(int index)
    {
        int dividend = index + 1;
        var sb = new StringBuilder();
        while (dividend > 0)
        {
            int modulo = (dividend - 1) % 26;
            sb.Insert(0, (char)('A' + modulo));
            dividend = (dividend - modulo) / 26;
        }
        return sb.ToString();
    }

    private static List<string> NormalizeRowWidth(IReadOnlyList<string> row, int width)
    {
        var list = new List<string>(width);
        for (int i = 0; i < width; i++)
            list.Add(i < row.Count ? row[i].Trim() : string.Empty);
        return list;
    }

    private static string DecodeTextAuto(byte[] bytes)
    {
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch
        {
            return Encoding.Latin1.GetString(bytes);
        }
    }

    private static char DetectCsvDelimiter(string headerLine)
    {
        int semi = headerLine.Count(c => c == ';');
        int comma = headerLine.Count(c => c == ',');
        return semi > comma ? ';' : ',';
    }

    private static List<string> SplitCsvLine(string line, char sep)
    {
        var result = new List<string>();
        var cur = new StringBuilder();
        bool inQuotes = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < line.Length && line[i + 1] == '"') { cur.Append('"'); i++; }
                    else inQuotes = false;
                }
                else cur.Append(c);
            }
            else
            {
                if (c == '"') inQuotes = true;
                else if (c == sep) { result.Add(cur.ToString()); cur.Clear(); }
                else cur.Append(c);
            }
        }
        result.Add(cur.ToString());
        return result;
    }

    private static string SanitizeSheetName(string raw, HashSet<string> used)
    {
        string clean = new string((raw ?? "Hoja").Where(c => c is not ('[' or ']' or ':' or '*' or '?' or '/' or '\\')).ToArray()).Trim();
        if (string.IsNullOrWhiteSpace(clean)) clean = "Hoja";
        if (clean.Length > 28) clean = clean[..28];
        string candidate = clean;
        int n = 2;
        while (used.Contains(candidate))
        {
            string suffix = $"_{n++}";
            candidate = clean[..Math.Min(clean.Length, 31 - suffix.Length)] + suffix;
        }
        return candidate;
    }

    private static void WriteZipXml(ZipArchive zip, string entryPath, string xmlContent)
    {
        var entry = zip.CreateEntry(entryPath, CompressionLevel.Optimal);
        using var s = entry.Open();
        using var sw = new StreamWriter(s, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        sw.Write(xmlContent);
    }

    private static string BuildContentTypesXml(int sheetCount)
    {
        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        sb.Append("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">""");
        sb.Append("""<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>""");
        sb.Append("""<Default Extension="xml" ContentType="application/xml"/>""");
        sb.Append("""<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>""");
        sb.Append("""<Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>""");
        for (int i = 1; i <= sheetCount; i++)
        {
            sb.Append($"""<Override PartName="/xl/worksheets/sheet{i}.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>""");
        }
        sb.Append("</Types>");
        return sb.ToString();
    }

    private static string BuildRootRelsXml() => """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
          <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
        </Relationships>
        """.Trim();

    private static string BuildWorkbookXml(IReadOnlyList<XlsxSheetData> sheets)
    {
        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        sb.Append("""<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><sheets>""");
        for (int i = 0; i < sheets.Count; i++)
        {
            sb.Append($"""<sheet name="{EscapeXmlAttr(sheets[i].Name)}" sheetId="{i + 1}" r:id="rId{i + 1}"/>""");
        }
        sb.Append("</sheets></workbook>");
        return sb.ToString();
    }

    private static string BuildWorkbookRelsXml(int sheetCount)
    {
        var sb = new StringBuilder();
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        sb.Append("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""");
        for (int i = 1; i <= sheetCount; i++)
        {
            sb.Append($"""<Relationship Id="rId{i}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet{i}.xml"/>""");
        }
        sb.Append($"""<Relationship Id="rId{sheetCount + 1}" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>""");
        sb.Append("</Relationships>");
        return sb.ToString();
    }

    private static string BuildStylesXml() => """
        <?xml version="1.0" encoding="UTF-8" standalone="yes"?>
        <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
          <fonts count="2">
            <font><sz val="11"/><name val="Calibri"/></font>
            <font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font>
          </fonts>
          <fills count="3">
            <fill><patternFill patternType="none"/></fill>
            <fill><patternFill patternType="gray125"/></fill>
            <fill><patternFill patternType="solid"><fgColor rgb="FF1E293B"/><bgColor indexed="64"/></patternFill></fill>
          </fills>
          <borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
          <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
          <cellXfs count="3">
            <xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
            <xf numFmtId="49" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1" applyNumberFormat="1"/>
            <xf numFmtId="49" fontId="0" fillId="0" borderId="0" xfId="0" applyNumberFormat="1"/>
          </cellXfs>
        </styleSheet>
        """.Trim();

    private static string BuildSheetXml(XlsxSheetData sheet)
    {
        var sb = new StringBuilder(16 * 1024);
        sb.Append("""<?xml version="1.0" encoding="UTF-8" standalone="yes"?>""");
        sb.Append("""<worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>""");

        // Encabezados en fila 1 (estilo 1 = negrita fondo oscuro)
        sb.Append("""<row r="1">""");
        for (int c = 0; c < sheet.Headers.Count; c++)
        {
            string cellRef = IndexToColumnLetters(c) + "1";
            string val = StripInvalidXmlChars(sheet.NeutralizeFormulas ? TextSanitizer.EscapeSpreadsheetCell(sheet.Headers[c]) : sheet.Headers[c]);
            sb.Append($"""<c r="{cellRef}" s="1" t="inlineStr"><is><t xml:space="preserve">{EscapeXmlText(val)}</t></is></c>""");
        }
        sb.Append("</row>");

        // Filas de datos (estilo 2 = formato texto '@' para preservar ceros y códigos EAN-13 largos)
        for (int r = 0; r < sheet.Rows.Count; r++)
        {
            int excelRow = r + 2;
            sb.Append($"""<row r="{excelRow}">""");
            var row = sheet.Rows[r];
            for (int c = 0; c < row.Count; c++)
            {
                string cellRef = IndexToColumnLetters(c) + excelRow.ToString(CultureInfo.InvariantCulture);
                string raw = row[c] ?? string.Empty;
                string safe = StripInvalidXmlChars(sheet.NeutralizeFormulas ? TextSanitizer.EscapeSpreadsheetCell(raw) : raw);
                sb.Append($"""<c r="{cellRef}" s="2" t="inlineStr"><is><t xml:space="preserve">{EscapeXmlText(safe)}</t></is></c>""");
            }
            sb.Append("</row>");
        }

        sb.Append("</sheetData></worksheet>");
        return sb.ToString();
    }

    private static string StripInvalidXmlChars(string s)
    {
        if (string.IsNullOrEmpty(s)) return string.Empty;
        var sb = new StringBuilder(s.Length);
        foreach (char ch in s)
        {
            if (ch == 0x9 || ch == 0xA || ch == 0xD || (ch >= 0x20 && ch <= 0xD7FF) || (ch >= 0xE000 && ch <= 0xFFFD))
                sb.Append(ch);
        }
        return sb.ToString();
    }

    private static string EscapeXmlText(string s)
        => s.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;");

    private static string EscapeXmlAttr(string s)
        => EscapeXmlText(s).Replace("\"", "&quot;").Replace("'", "&apos;");
}
