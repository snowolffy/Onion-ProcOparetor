using System.ComponentModel;
using System.Windows;

namespace OnionProcOparetor.UI.Services;

/// <summary>
/// P2-U1: fade เข้า/ออกของหน้าต่างเต็มจอ (ใช้ motion tokens ของ <see cref="Motion"/> · ยกเว้นจอล็อก - อย่า Attach)
///
/// ทำที่ Opacity ของ "เนื้อหา" (Window.Content) ไม่ใช่ตัว Window: Window.Opacity ใช้ได้เฉพาะ
/// AllowsTransparency=True ซึ่งทำให้หน้าต่างซ่อนจากการจับภาพหน้าจอไม่ได้ - จึงห้ามใช้
/// ผลคือพื้นหลังของ Window คงที่ เนื้อหา fade ขึ้นมาจากพื้นนั้น (พอสำหรับจอเต็ม)
/// </summary>
public static class WindowFade
{
    private static readonly DependencyProperty ClosingFlagProperty =
        DependencyProperty.RegisterAttached("ClosingFlag", typeof(bool), typeof(WindowFade));

    /// <summary>
    /// ผูก fade-in ตอน Loaded · ถ้า <paramref name="fadeOutOnClose"/> = true ตอน Close() จะ fade ออกก่อนปิดจริง
    /// (ยกเลิก Closing รอบแรก เล่น fade แล้วปิดซ้ำ)
    /// </summary>
    public static void Attach(Window window, bool fadeOutOnClose = true, int ms = Motion.PanelMs)
    {
        window.Loaded += (_, _) =>
        {
            if (window.Content is UIElement root)
            {
                Motion.FadeIn(root, ms);
            }
        };

        if (!fadeOutOnClose)
        {
            return;
        }

        window.Closing += (_, e) => OnClosing(window, e, ms);
    }

    /// <summary>fade ออกแล้วปิดหน้าต่าง (เรียกแทน Close() ตรงๆ ได้เลยถ้าไม่ได้ Attach)</summary>
    public static void FadeOutAndClose(Window window, int ms = Motion.PanelMs)
    {
        if (window.GetValue(ClosingFlagProperty) is true)
        {
            return;
        }

        window.SetValue(ClosingFlagProperty, true);
        if (window.Content is UIElement root)
        {
            Motion.FadeOut(root, () => window.Close(), ms);
        }
        else
        {
            window.Close();
        }
    }

    private static void OnClosing(Window window, CancelEventArgs e, int ms)
    {
        if (e.Cancel || window.GetValue(ClosingFlagProperty) is true || !Motion.Enabled || window.Content is not UIElement)
        {
            return;
        }

        e.Cancel = true;
        FadeOutAndClose(window, ms);
    }
}
