using ClosedXML.Excel;

namespace OnionProcOparetor.Server.Services;

/// <summary>ไฟล์ตัวอย่างรายชื่อนักเรียน (P2-E5) - ชีต "รายชื่อ" + ชีต "คำอธิบาย"</summary>
public static class RosterExcel
{
    public static byte[] BuildSample()
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("รายชื่อ");
        var headers = new[] { "รหัสนักเรียน", "ชื่อ-สกุล", "ชั้น/ห้อง", "อีเมล", "วันเกิด" };
        for (var i = 0; i < headers.Length; i++) ws.Cell(1, i + 1).SetValue(headers[i]);
        SpreadsheetFile.StyleHeader(ws.Range(1, 1, 1, headers.Length));
        ws.SheetView.FreezeRows(1);
        var samples = new[]
        {
            new[] { "00123", "สมชาย ใจดี", "ม.4/1", "somchai@school.ac.th", "2009-05-14" },
            new[] { "00124", "สมหญิง รักเรียน", "ม.4/1", "", "2009-11-02" },
            new[] { "00125", "ชัยวัฒน์ มั่นคง", "ม.4/2", "", "" },
        };
        for (var r = 0; r < samples.Length; r++)
            for (var c = 0; c < headers.Length; c++)
                SpreadsheetFile.SetText(ws.Cell(r + 2, c + 1), samples[r][c]);
        for (var c = 1; c <= headers.Length; c++) ws.Column(c).Width = c == 4 ? 28 : 18;

        SpreadsheetFile.AddHelpSheet(wb, new[]
        {
            "วิธีกรอกไฟล์นำเข้ารายชื่อนักเรียน",
            "แถวแรกคือหัวคอลัมน์ ลบแถวตัวอย่างแล้วกรอกรายชื่อจริงต่อได้เลย · ชื่อหัวคอลัมน์เปลี่ยนได้ เพราะขั้นต่อไปจะให้เลือกจับคู่คอลัมน์อีกครั้ง",
            "รหัสนักเรียน (จำเป็น): ห้ามซ้ำกัน · ตั้งช่องเป็นข้อความไว้แล้ว เพื่อไม่ให้ศูนย์นำหน้า เช่น 00123 หายไป",
            "ชื่อ-สกุล (จำเป็น) · ชั้น/ห้อง (จำเป็น) เช่น ม.4/1",
            "อีเมล (ไม่บังคับ): ต้องมี @ และห้ามซ้ำกับคนอื่น",
            "วันเกิด (ไม่บังคับ): ใช้สร้างรหัสผ่านเริ่มต้นเมื่อเลือกแบบ \"วันเกิด\" · พิมพ์เป็น ปี-เดือน-วัน แบบ ค.ศ. เช่น 2009-05-14 หรือใช้เซลล์วันที่ของ Excel",
            "แถวที่มีปัญหาจะถูกข้ามและบอกเหตุผลเป็นรายแถวในหน้าตรวจก่อนนำเข้า · แถวอื่นนำเข้าได้ตามปกติ",
            "ไฟล์ .csv (UTF-8) ก็นำเข้าได้เหมือนกัน",
        });
        return SpreadsheetFile.ToBytes(wb);
    }
}
