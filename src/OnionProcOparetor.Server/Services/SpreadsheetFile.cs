using System.Globalization;
using System.Text;
using ClosedXML.Excel;

namespace OnionProcOparetor.Server.Services;

/// <summary>
/// อ่าน/เขียนไฟล์ Excel (.xlsx) ด้วย ClosedXML (MIT) - P2-E5 · ใช้ร่วมกันทั้งคลังโจทย์ รายชื่อนักเรียน ผลสอบ
/// ฝั่ง Console/RosterManager ส่งไบต์ของไฟล์มาให้ Server แปลง ไม่ต้องพึ่ง library ฝั่ง client
/// </summary>
public static class SpreadsheetFile
{
    public const int MaxBytes = 8 * 1024 * 1024;
    public const string XlsxContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";

    /// <summary>ชีตคำอธิบายในไฟล์ตัวอย่าง - ไม่เลือกเป็นชีตข้อมูลอัตโนมัติ</summary>
    public const string HelpSheetName = "คำอธิบาย";

    public static bool IsXlsx(byte[] bytes) => bytes.Length > 4 && bytes[0] == 0x50 && bytes[1] == 0x4B; // "PK" (zip)

    /// <summary>
    /// อ่านชีตเป็นตารางข้อความ · แถวที่ i (0-based) = แถวที่ i+1 ใน Excel จริง (แถวว่างคงไว้เป็นลิสต์ว่าง เพื่อให้เลขแถวที่แจ้งตรงกับที่ครูเห็น)
    /// sheet = null → ชีตแรกที่ไม่ใช่ชีตคำอธิบาย · คืนรายชื่อชีตทั้งหมดด้วย
    /// </summary>
    public static (List<List<string>> Rows, string SheetName, List<string> Sheets) ReadRows(byte[] bytes, string? sheet)
    {
        using var wb = new XLWorkbook(new MemoryStream(bytes));
        IXLWorksheet? ws = null;
        if (!string.IsNullOrWhiteSpace(sheet)) wb.TryGetWorksheet(sheet, out ws);
        ws ??= wb.Worksheets.FirstOrDefault(w => w.Name != HelpSheetName) ?? wb.Worksheets.First();
        var sheets = wb.Worksheets.Select(w => w.Name).ToList();

        var rows = new List<List<string>>();
        var used = ws.RangeUsed(XLCellsUsedOptions.Contents);
        if (used is null) return (rows, ws.Name, sheets);
        var lastRow = used.LastRow().RowNumber();
        var lastCol = used.LastColumn().ColumnNumber();
        for (var r = 1; r <= lastRow; r++)
        {
            var row = new List<string>(lastCol);
            for (var c = 1; c <= lastCol; c++) row.Add(CellText(ws.Cell(r, c)));
            rows.Add(row);
        }
        return (rows, ws.Name, sheets);
    }

    /// <summary>ค่าในเซลล์เป็นข้อความ · วันที่ = ISO (yyyy-MM-dd) · ตัวเลขไม่มีทศนิยมเกิน (7 → "7")</summary>
    private static string CellText(IXLCell cell)
    {
        if (cell.IsEmpty()) return string.Empty;
        var v = cell.Value;
        if (v.IsDateTime)
        {
            var d = v.GetDateTime();
            return d.TimeOfDay == TimeSpan.Zero ? d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : d.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        }
        if (v.IsNumber) return v.GetNumber().ToString("0.###############", CultureInfo.InvariantCulture);
        if (v.IsBoolean) return v.GetBoolean() ? "true" : "false";
        if (v.IsError) return string.Empty;
        return (v.IsText ? v.GetText() : cell.GetFormattedString()).Trim();
    }

    /// <summary>แปลงตารางเป็นข้อความ CSV (ให้ตัวนำเข้ารายชื่อเดิมใช้ต่อ) · แถวว่างเป็น ",,," เพื่อคงเลขแถว · เริ่มที่แถวหัวคอลัมน์</summary>
    public static string ToCsv(List<List<string>> rows)
    {
        var first = rows.FindIndex(r => r.Any(c => c.Length > 0));
        if (first < 0) return string.Empty;
        var width = rows.Max(r => r.Count);
        var sb = new StringBuilder();
        for (var i = first; i < rows.Count; i++)
        {
            var cells = Enumerable.Range(0, width).Select(c => c < rows[i].Count ? rows[i][c] : string.Empty);
            sb.Append(string.Join(",", cells.Select(CsvEscape))).Append("\r\n");
        }
        return sb.ToString();
    }

    private static string CsvEscape(string s) =>
        s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;

    // ---------- เขียน ----------

    /// <summary>เขียนข้อความลงเซลล์เป็น "ข้อความ" เสมอ (ไม่ตีเป็นสูตร/ตัวเลข) เช่น รหัสนักเรียน 00123 ไม่เสียศูนย์นำหน้า</summary>
    public static void SetText(IXLCell cell, string? value)
    {
        cell.Style.NumberFormat.Format = "@";
        cell.SetValue(value ?? string.Empty);
    }

    public static void StyleHeader(IXLRange header)
    {
        header.Style.Font.Bold = true;
        header.Style.Fill.BackgroundColor = XLColor.FromHtml("#E8EAED");
        header.Style.Border.BottomBorder = XLBorderStyleValues.Thin;
    }

    public static byte[] ToBytes(XLWorkbook wb)
    {
        using var ms = new MemoryStream();
        wb.SaveAs(ms);
        return ms.ToArray();
    }

    /// <summary>ชีต "คำอธิบาย": บรรทัดละข้อความ (บรรทัดแรกเป็นหัวเรื่อง)</summary>
    public static void AddHelpSheet(XLWorkbook wb, IEnumerable<string> lines)
    {
        var ws = wb.Worksheets.Add(HelpSheetName);
        var r = 1;
        foreach (var line in lines)
        {
            var cell = ws.Cell(r, 1);
            SetText(cell, line);
            cell.Style.Alignment.WrapText = true;
            if (r == 1) cell.Style.Font.Bold = true;
            r++;
        }
        ws.Column(1).Width = 110;
    }
}
