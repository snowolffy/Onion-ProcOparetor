using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console.Exam;

/// <summary>
/// P2-E6: แก้รายการโปรแกรมต้องห้ามระหว่างสอบ (Admin) · บันทึกเข้า Server ในตัวกล่อง (ข้อความผิดพลาดจาก Server แสดงในกล่อง)
/// NetSupport/โปรแกรมระบบ/ของระบบนี้ ใส่ไม่ได้ (Server ปฏิเสธ)
/// </summary>
internal sealed class ForbiddenProcessesDialog : ExamDialog<List<string>>
{
    public ForbiddenProcessesDialog(ApiClient api, List<string> current, List<string> defaults)
        : base("โปรแกรมต้องห้ามระหว่างสอบ", 520, "เครื่องที่อยู่ในรอบสอบจะปิดโปรแกรมเหล่านี้อัตโนมัติ (รอบทดลองแค่บันทึกเหตุการณ์ ไม่ปิดจริง)")
    {
        var box = Ui.Input(Ui.Join(current), multiline: true, height: 260);
        Body.Children.Add(Ui.Label("ชื่อโปรแกรม (บรรทัดละรายการ · ชื่อไฟล์ไม่ต้องมี .exe เช่น chrome)", 0));
        Body.Children.Add(box);
        Body.Children.Add(Ui.Caption("ห้ามใส่ NetSupport (client32), โปรแกรมระบบ Windows และโปรแกรมของระบบนี้ · ระบบจะปฏิเสธชื่อเหล่านี้เสมอ", 6));
        Body.Children.Add(Ui.Btn("คืนค่าเริ่มต้น", () => box.Text = Ui.Join(defaults)).Margin(0, 8, 0, 0));
        Finish("บันทึก", async () =>
        {
            Status.Text = "";
            var names = Ui.Lines(box.Text);
            var (ok, message) = await api.SaveExamForbiddenListAsync(names);
            if (!ok) { Status.Text = message; return; }
            Close(names);
        });
    }

    /// <summary>ใช้ถ่ายภาพตรวจ UI (ไม่ต่อ Server)</summary>
    internal static ForbiddenProcessesDialog CreatePreview(ApiClient api) => new(api,
        new() { "chrome", "msedge", "firefox", "opera", "brave", "line", "discord", "messenger", "telegram", "anydesk", "teamviewer", "rustdesk" },
        new() { "chrome", "msedge" });
}
