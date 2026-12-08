using ClosedXML.Excel;
using OnionProcOparetor.Server.Models;
using OnionProcOparetor.Server.Services;

namespace OnionProcOparetor.Server.Exam;

/// <summary>สร้างไฟล์ Excel ของระบบสอบ (P2-E5): ไฟล์ตัวอย่างโจทย์ · ส่งออกคลังโจทย์ · ส่งออกผลสอบ</summary>
public static class ExamExcel
{
    public const string QuestionSheet = "โจทย์";
    private const string ThaiLetters = "กขคงจฉชซ";

    public static string TypeLabel(Question q) => q.Type switch
    {
        QuestionType.Choice => q.MultiSelect ? "ปรนัยหลายคำตอบ" : "ปรนัย",
        QuestionType.TrueFalse => "ถูก/ผิด",
        QuestionType.ShortAnswer => "เติมคำ",
        _ => "อัตนัย"
    };

    private static string AnswerText(Question q) => q.Type switch
    {
        QuestionType.Choice => string.Join(";", q.Options
            .Select((o, i) => (o, i)).Where(x => q.CorrectOptionIds.Contains(x.o.Id)).Select(x => ThaiLetters[Math.Min(x.i, 7)].ToString())),
        QuestionType.TrueFalse => q.TrueFalseAnswer == true ? "ถูก" : q.TrueFalseAnswer == false ? "ผิด" : "",
        QuestionType.ShortAnswer => string.Join("|", q.AcceptedAnswers),
        _ => ""
    };

    private static List<string> Headers(int optionCount)
    {
        var h = new List<string> { "ประเภท", "หมวด", "โจทย์" };
        h.AddRange(Enumerable.Range(0, optionCount).Select(i => ThaiLetters[i].ToString()));
        h.AddRange(new[] { "เฉลย", "คะแนน", "คำอธิบาย", "รูป" });
        return h;
    }

    private static void WriteQuestionRow(IXLWorksheet ws, int row, int optionCount, string type, string? category, string text,
        IList<string> options, string answer, double points, string? explanation, string? image)
    {
        var c = 1;
        SpreadsheetFile.SetText(ws.Cell(row, c++), type);
        SpreadsheetFile.SetText(ws.Cell(row, c++), category);
        SpreadsheetFile.SetText(ws.Cell(row, c++), text);
        for (var i = 0; i < optionCount; i++) SpreadsheetFile.SetText(ws.Cell(row, c++), i < options.Count ? options[i] : "");
        SpreadsheetFile.SetText(ws.Cell(row, c++), answer);
        ws.Cell(row, c++).SetValue(points);
        SpreadsheetFile.SetText(ws.Cell(row, c++), explanation);
        SpreadsheetFile.SetText(ws.Cell(row, c), image);
    }

    private static IXLWorksheet NewQuestionSheet(XLWorkbook wb, int optionCount)
    {
        var ws = wb.Worksheets.Add(QuestionSheet);
        var headers = Headers(optionCount);
        for (var i = 0; i < headers.Count; i++) ws.Cell(1, i + 1).SetValue(headers[i]);
        SpreadsheetFile.StyleHeader(ws.Range(1, 1, 1, headers.Count));
        ws.SheetView.FreezeRows(1);
        ws.Column(3).Width = 50;
        for (var i = 0; i < optionCount; i++) ws.Column(4 + i).Width = 16;
        return ws;
    }

    /// <summary>ไฟล์ตัวอย่าง: ชีต "โจทย์" (หัวคอลัมน์ + แถวตัวอย่างครบทุกแบบ) + ชีต "คำอธิบาย"</summary>
    public static byte[] BuildSample()
    {
        using var wb = new XLWorkbook();
        var ws = NewQuestionSheet(wb, 4);
        WriteQuestionRow(ws, 2, 4, "ปรนัย", "Excel", "ข้อใดคือผลลัพธ์ของ =SUM(A1:A3) เมื่อ A1=2, A2=5, A3=8", new[] { "10", "15", "16", "40" }, "ข", 1, "2+5+8 = 15", null);
        WriteQuestionRow(ws, 3, 4, "ปรนัยหลายคำตอบ", "Word", "เลือกคีย์ลัดที่ใช้คัดลอก (ตอบได้หลายข้อ)", new[] { "Ctrl+C", "Ctrl+Insert", "Ctrl+V", "Ctrl+X" }, "ก;ข", 2, null, null);
        WriteQuestionRow(ws, 4, 4, "ถูก/ผิด", "พื้นฐาน", "Ctrl+Z ใช้ยกเลิกคำสั่งล่าสุด", Array.Empty<string>(), "ถูก", 1, null, null);
        WriteQuestionRow(ws, 5, 4, "เติมคำ", "Excel", "เซลล์ B2 อยู่คอลัมน์ใด", Array.Empty<string>(), "B|b|คอลัมน์ B", 1, null, null);
        WriteQuestionRow(ws, 6, 4, "อัตนัย", "Excel", "อธิบายความต่างของ SUM กับ AVERAGE", Array.Empty<string>(), "", 5, null, null);

        SpreadsheetFile.AddHelpSheet(wb, new[]
        {
            "วิธีกรอกไฟล์นำเข้าโจทย์",
            "แถวแรกของชีต \"โจทย์\" คือหัวคอลัมน์ ห้ามเปลี่ยนชื่อหัวคอลัมน์ (ลำดับคอลัมน์สลับได้) · ลบแถวตัวอย่างออกแล้วกรอกโจทย์ของตัวเองต่อได้เลย",
            "ประเภท: ปรนัย · ปรนัยหลายคำตอบ · ถูก/ผิด · เติมคำ · อัตนัย (เว้นว่าง = ปรนัย)",
            "โจทย์: ข้อความโจทย์ (จำเป็น) · หมวด: ไม่บังคับ ใช้สุ่มข้อสอบต่อหมวด · คะแนน: เว้นว่าง = 1",
            "ก ข ค ง: ตัวเลือกของปรนัย (ต้องมีอย่างน้อย 2 ข้อ) · เพิ่มคอลัมน์ จ ฉ ช ซ ได้สูงสุด 8 ตัวเลือก",
            "เฉลย (ปรนัย): ตัวอักษรของตัวเลือกที่ถูก เช่น ข · ถ้าถูกหลายข้อคั่นด้วย ; เช่น ก;ค (ใช้ A B C หรือเลข 1 2 3 แทนก็ได้)",
            "เฉลย (ถูก/ผิด): พิมพ์ ถูก หรือ ผิด · เฉลย (เติมคำ): คำตอบที่ยอมรับ คั่นหลายคำตอบด้วย | เช่น กรุงเทพ|กรุงเทพมหานคร · อัตนัย: ไม่ต้องใส่เฉลย (ครูตรวจเอง)",
            "คำอธิบาย: คำอธิบายเฉลย (ไม่บังคับ นักเรียนไม่เห็นระหว่างสอบ) · รูป: ชื่อไฟล์รูปที่อัปโหลดไว้แล้วในระบบ (ปกติใส่รูปทีหลังในหน้าแก้โจทย์)",
            "แถวที่มีปัญหาจะถูกข้ามและบอกเหตุผลเป็นรายแถวในหน้าตรวจก่อนนำเข้า · แถวอื่นยังนำเข้าได้ตามปกติ",
            "ไฟล์ .csv (UTF-8) ก็นำเข้าได้ด้วยหัวคอลัมน์ชุดเดียวกัน",
        });
        return SpreadsheetFile.ToBytes(wb);
    }

    /// <summary>ส่งออกโจทย์ทั้งคลัง ในรูปแบบเดียวกับไฟล์ตัวอย่าง (นำเข้ากลับได้)</summary>
    public static byte[] BuildBankExport(List<Question> questions)
    {
        using var wb = new XLWorkbook();
        var optionCount = Math.Clamp(questions.Select(q => q.Options.Count).DefaultIfEmpty(0).Max(), 4, 8);
        var ws = NewQuestionSheet(wb, optionCount);
        var row = 2;
        foreach (var q in questions.OrderBy(q => q.SortOrder).ThenBy(q => q.Id))
        {
            WriteQuestionRow(ws, row++, optionCount, TypeLabel(q), q.Category, q.Text, q.Options.Select(o => o.Text).ToList(),
                AnswerText(q), q.Points, q.Explanation, q.Image);
        }
        return SpreadsheetFile.ToBytes(wb);
    }

    /// <summary>ส่งออกผลสอบ (คอลัมน์เดียวกับ CSV) · วันเวลาเป็นเซลล์วันที่รูปแบบ ISO yyyy-MM-dd HH:mm:ss (UTC) เรียงใน Excel ถูก</summary>
    public static byte[] BuildResults(List<string> header, List<List<object?>> rows)
    {
        using var wb = new XLWorkbook();
        var ws = wb.Worksheets.Add("ผลสอบ");
        for (var i = 0; i < header.Count; i++) ws.Cell(1, i + 1).SetValue(header[i]);
        SpreadsheetFile.StyleHeader(ws.Range(1, 1, 1, header.Count));
        ws.SheetView.FreezeRows(1);
        var r = 2;
        foreach (var row in rows)
        {
            for (var c = 0; c < row.Count; c++)
            {
                var cell = ws.Cell(r, c + 1);
                switch (row[c])
                {
                    case null: break;
                    case DateTime d:
                        cell.SetValue(d);
                        cell.Style.DateFormat.Format = "yyyy-mm-dd hh:mm:ss";
                        break;
                    case double or int or long or decimal:
                        cell.SetValue(Convert.ToDouble(row[c]));
                        break;
                    default:
                        SpreadsheetFile.SetText(cell, Convert.ToString(row[c], System.Globalization.CultureInfo.InvariantCulture));
                        break;
                }
            }
            r++;
        }
        for (var c = 1; c <= Math.Min(header.Count, 17); c++) ws.Column(c).Width = c <= 2 ? 22 : 14; // ไม่ใช้ AdjustToContents (ต้องใช้ฟอนต์ของเครื่อง Server)
        return SpreadsheetFile.ToBytes(wb);
    }
}
