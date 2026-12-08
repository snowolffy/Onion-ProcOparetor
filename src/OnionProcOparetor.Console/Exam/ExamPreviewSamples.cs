#if DEBUG
using System.Windows;
using OnionProcOparetor.Console.Models;

namespace OnionProcOparetor.Console.Exam;

// P2-C1: ข้อมูลตัวอย่างสำหรับถ่ายภาพตรวจ UI (--dialog=exam-bank / exam-grade / exam-grade-essay) เฉพาะ Debug build
// ไม่ต่อ Server จริง · ExamGradePage ยังใช้ทดสอบบั๊กสลับแท็บตรวจอัตนัยซ้ำ (InvalidOperationException) ได้ด้วย

public sealed partial class ExamBankPage
{
    internal static ExamBankPage CreatePreview(bool math = false)
    {
        var page = new ExamBankPage();
        page._questions = new List<ExamQuestionDto>
        {
            new() { Id = 1, Type = "Choice", Category = "ตัวแปร", Text = "ข้อใดคือชนิดข้อมูลของตัวแปร x ในโค้ด x = 3.14", Points = 2,
                Options = { new() { Id = 11, Text = "int" }, new() { Id = 12, Text = "float" }, new() { Id = 13, Text = "string" }, new() { Id = 14, Text = "bool" } },
                CorrectOptionIds = { 12 }, Explanation = "3.14 เป็นเลขทศนิยม" },
            new() { Id = 2, Type = "Choice", MultiSelect = true, Category = "ตัวแปร", Text = "เลือกชื่อตัวแปรที่ถูกต้องตามกฎของภาษา (ตอบได้หลายข้อ)", Points = 2,
                Options = { new() { Id = 21, Text = "total_1" }, new() { Id = 22, Text = "1total" }, new() { Id = 23, Text = "_count" } }, CorrectOptionIds = { 21, 23 } },
            new() { Id = 3, Type = "Essay", Category = "ลูป", Text = "จงอธิบายความแตกต่างระหว่าง for กับ while พร้อมยกตัวอย่างการใช้งานของแต่ละแบบ", Points = 5 },
            new() { Id = 4, Type = "TrueFalse", Category = "ลูป", Text = "ลูป while ต้องมีเงื่อนไขที่เปลี่ยนค่าได้ ไม่เช่นนั้นจะวนไม่รู้จบ", Points = 1, TrueFalseAnswer = true },
            new() { Id = 5, Type = "ShortAnswer", Category = "พื้นฐาน", Text = "หน่วยความจำชั่วคราวของคอมพิวเตอร์เรียกว่าอะไร", Points = 1, AcceptedAnswers = { "RAM", "ram" } },
        };
        page._questions.Add(MathSample());
        page.ApplyFilter();
        page._grid.SelectedIndex = math ? page._questions.Count - 1 : 0;
        return page;
    }

    /// <summary>P2-E4: โจทย์ตัวอย่างที่มีสูตร LaTeX (รวมตัวเลือกสูตรเสีย 1 ข้อ)</summary>
    internal static ExamQuestionDto MathSample() => new()
    {
        Id = 6, Type = "Choice", Category = "สมการ", Points = 2,
        Text = @"จงหาค่าของ $x$ จากสมการ $\frac{2x+3}{5} = 4 - \frac{x}{2}$ เมื่อ $x > 0$ (ราคา \$5 ไม่เกี่ยว)",
        Options = { new() { Id = 61, Text = @"$6$" }, new() { Id = 62, Text = @"$12^2$" }, new() { Id = 63, Text = @"$\sqrt{36}+1$" }, new() { Id = 64, Text = @"สูตรเสีย $\frac{1}{$" } },
        CorrectOptionIds = { 63 }, Explanation = "แทนค่าแล้วได้ x = 6"
    };
}

public sealed partial class ExamGradePage
{
    internal static ExamGradePage CreatePreview(bool essayTab)
    {
        var page = new ExamGradePage();
        var essay = new ExamQuestionDto { Id = 3, Type = "Essay", Text = "จงอธิบายความแตกต่างระหว่าง for กับ while", Points = 5 };
        var essay2 = new ExamQuestionDto { Id = 6, Type = "Essay", Text = "อธิบายประโยชน์ของการสำรองข้อมูล", Points = 5 };
        ExamAttemptDetailDto D(int id, string name, string machine, string state, double? manual) => new()
        {
            Attempt = new ExamAttemptSummaryDto
            {
                Id = id, DisplayName = name, MachineName = machine, State = state, IdentityKind = "Roster",
                TotalScore = 3 + (manual ?? 0), MaxScore = 13, NeedsManualGrading = manual is null && state != "InProgress",
            },
            Items =
            {
                new() { Index = 0, Question = essay, Answer = new ExamAnswerDto { Text = "for ใช้เมื่อรู้จำนวนรอบ ส่วน while ใช้เมื่อไม่รู้จำนวนรอบ", ManualPoints = manual } },
                new() { Index = 1, Question = essay2, Answer = new ExamAnswerDto { Text = "กันข้อมูลหาย" } },
            }
        };
        page._details = new List<ExamAttemptDetailDto>
        {
            D(1, "สมหญิง รักเรียน", "COM-01", "Submitted", null),
            D(2, "สมชาย ใจดี", "COM-02", "Submitted", 4),
            D(3, "มานี มีตา", "COM-03", "InProgress", null),
        };
        page.SetButtons(true);
        page.RefreshAll();
        // ทดสอบบั๊กเดิม: สลับเข้า-ออกแท็บตรวจอัตนัยหลายรอบต้องไม่ throw
        page.ShowTab(1);
        page.ShowTab(0);
        page.ShowTab(1);
        page.ShowTab(2);
        page.ShowTab(essayTab ? 1 : 0);
        return page;
    }
}

// P2-E5: ภาพตรวจหน้าต่างนำเข้า (--dialog=exam-import) ข้อมูลเลียนแบบ wireframe p2-excel-import
internal sealed partial class ImportQuestionsDialog
{
    internal static ImportQuestionsDialog CreatePreview()
    {
        var d = new ImportQuestionsDialog(new Services.ApiClient(), 1, "คลังข้อสอบคอมพิวเตอร์ ม.1");
        ExamImportPreviewRowDto R(int row, string type, string text, string[] opts, string ans, string pts, string? issue = null) =>
            new() { Row = row, Type = type, Text = text, Options = opts.ToList(), Answer = ans, Points = pts, Issue = issue };
        var rows = new List<ExamImportPreviewRowDto>
        {
            R(2, "ปรนัย", "ข้อใดคือชนิดข้อมูลของ x ในโค้ด x = 3.14 ซึ่งเป็นโจทย์ที่ยาวมากเพื่อทดสอบการตัดข้อความท้ายแถว", new[] { "int", "float", "str", "bool" }, "ข", "1"),
            R(3, "ปรนัย", "ผลลัพธ์ของ 7 // 2 คือ", new[] { "3", "3.5", "4", "1" }, "ก", "1"),
            R(4, "ปรนัย", "ข้อใดเป็นลูป", new[] { "for", "if", "", "" }, "จ", "1", "เฉลย \"จ\" ไม่มีในตัวเลือก"),
            R(5, "ถูก/ผิด", "Python แยกตัวพิมพ์เล็ก-ใหญ่", new string[0], "ถูก", "1"),
            R(6, "อัตนัย", "", new string[0], "", "5", "ไม่มีข้อความโจทย์"),
            R(7, "อัตนัย", "อธิบายความต่างของ list กับ tuple", new string[0], "", "5"),
            R(8, "เติมคำ", "เมืองหลวงของประเทศไทยคือ", new string[0], "กรุงเทพ|กรุงเทพมหานคร", "1"),
            R(9, "ปรนัยหลายคำตอบ", "เลือกจำนวนเฉพาะ", new[] { "2", "3", "4", "9" }, "ก;ข", "2"),
        };
        d._fileName = "โจทย์บทที่3.xlsx";
        d._xlsx = new byte[] { 0x50, 0x4B };
        d.ApplyReport(new ExamImportReportDto { TotalRows = 40, ValidRows = 38, Rows = rows, Sheet = "โจทย์", Sheets = { "โจทย์", "คำอธิบาย" } });
        d._importButton.Content = "นำเข้า 38 ข้อ";
        d._importButton.IsEnabled = true;
        d.SetStep(2);
        return d;
    }
}
#endif
