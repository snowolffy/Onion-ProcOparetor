using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.ExamShell.Services;

namespace OnionProcOparetor.ExamShell.Views;

/// <summary>จอปลายทาง: ส่งข้อสอบแล้ว / หมดเวลา · ค้างไว้จนครูจบรอบ (Shell ปิดตัวเองเมื่อ exam = null)</summary>
public partial class EndView : UserControl
{
    public EndView() => InitializeComponent();

    /// <summary>ขยายการ์ดตามตัวคูณจอ (ShellWindow คำนวณ)</summary>
    public void ApplyScale(double s) => Card.LayoutTransform = new System.Windows.Media.ScaleTransform(s, s);

    public ExamHeader HeaderBar => Header;

    public void ShowSubmitted(DateTime localTime, int answered, int total, ResultDto? result)
    {
        Heading.Text = "ส่งคำตอบแล้ว";
        Sub.Text = total > 0 ? $"{localTime:HH:mm} · ตอบ {answered}/{total} ข้อ" : $"{localTime:HH:mm}";
        Extra.Text = "";
        Extra.Visibility = Visibility.Collapsed;
        Foot.Text = "รอครูจบรอบ · จอนี้ค้างไว้จนครูจบรอบสอบ";
        UpdateResult(result);
    }

    public void ShowTimeUp(int answered, int total, bool collectFiles, bool finalizing)
    {
        Heading.Text = "หมดเวลาสอบ";
        var cnt = total > 0 ? $" ({answered}/{total} ข้อ)" : "";
        Sub.Text = finalizing
            ? $"กำลังส่งคำตอบที่บันทึกไว้{cnt}…"
            : $"ระบบส่งคำตอบที่บันทึกไว้ให้แล้ว{cnt}";
        Extra.Visibility = collectFiles ? Visibility.Visible : Visibility.Collapsed;
        Extra.Text = "ชุดสอบนี้ให้เก็บไฟล์งานจากเครื่อง ระบบจะเก็บให้เมื่อครูจบรอบสอบ";
        Foot.Text = "เครื่องล็อกอยู่ รอครูจบรอบสอบ";
        ScoreBox.Visibility = Visibility.Collapsed;
    }

    /// <summary>แสดงคะแนนเฉพาะที่ Server บอกว่ามองเห็นได้ (scoreVisible) · ไม่งั้นแค่ "ส่งแล้ว"</summary>
    public void UpdateResult(ResultDto? r)
    {
        if (r is null || !r.ScoreVisible || r.Score is null || r.Max is null)
        {
            ScoreBox.Visibility = Visibility.Collapsed;
            return;
        }
        ScoreBox.Visibility = Visibility.Visible;
        ScoreLabel.Text = r.PendingManualGrading ? "คะแนนส่วนที่ตรวจอัตโนมัติ" : "คะแนนของคุณ";
        ScoreText.Text = $"{r.Score.Value:0.##} / {r.Max.Value:0.##}";
        ScorePending.Text = r.PendingManualGrading ? "ข้ออัตนัยรอครูตรวจ (ยังไม่รวมในคะแนนนี้)" : "";
        ScorePending.Visibility = r.PendingManualGrading ? Visibility.Visible : Visibility.Collapsed;
    }
}
