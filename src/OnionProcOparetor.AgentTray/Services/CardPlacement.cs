using System.Windows;
using OnionProcOparetor.AgentTray.Controls;

namespace OnionProcOparetor.AgentTray.Services;

/// <summary>
/// จัดตำแหน่งหน้าต่างการ์ดมุมขวาล่าง (P2-T2): กาง = ห่างขอบ 10px เหนือแถบงาน · หุบ = ติดขอบขวาของจอ
/// ปรับตำแหน่งใหม่ทุกครั้งที่ขนาดหน้าต่างเปลี่ยน (SizeToContent ตามการ์ด) จึงไม่ต้องรู้ขนาดล่วงหน้า
/// </summary>
public static class CardPlacement
{
    public const double Margin = 10;

    /// <summary>โหมดตรวจ UI (--ui-preview) - ไม่ย้ายหน้าต่างเข้าจอ (พรีวิวต้องอยู่นอกจอ ไม่ทับจอจริงของคนใช้เครื่อง)</summary>
    public static bool Disabled { get; set; }

    public static void Attach(Window window, SessionCard card, Func<double>? bottomOffset = null)
    {
        void Place()
        {
            if (Disabled || (!window.IsLoaded && window.ActualWidth <= 0))
            {
                return;
            }

            var workArea = SystemParameters.WorkArea;
            window.Left = workArea.Right - window.ActualWidth - (card.IsCollapsed ? 0 : Margin);
            window.Top = workArea.Bottom - window.ActualHeight - Margin - (bottomOffset?.Invoke() ?? 0);
        }

        window.Loaded += (_, _) => Place();
        window.SizeChanged += (_, _) => Place();
        card.CollapsedChanged += () => window.Dispatcher.BeginInvoke(Place, System.Windows.Threading.DispatcherPriority.Loaded);
    }
}
