using System.Windows;
using OnionProcOparetor.RosterManager.Models;

namespace OnionProcOparetor.RosterManager;

/// <summary>P2-R2b + P2-R2a: ปุ่ม "ออกใบรหัสใหม่…" (r1/r12) และปุ่มหลักของมุมมอง "ยังไม่เปลี่ยนรหัส" (r6) -
/// เปิดหน้าออกใบรหัส (โหมดออกใหม่) ด้วยชุดนักเรียนที่ติ๊กเลือก (มากกว่า 1 คน) หรือที่เห็นในตาราง</summary>
public partial class RosterWindow
{
    private async void ReissueButton_Click(object sender, RoutedEventArgs e)
    {
        var selected = SelectedStudents;

        // ติ๊กเลือกมากกว่า 1 คน = เฉพาะที่เลือก · ไม่งั้นทั้งตาราง (ห้อง/มุมมองที่เปิดอยู่) · บัญชีที่ปิดใช้งานไม่ต้องออกรหัส
        var all = (selected.Count > 1 ? selected : VisibleStudents.ToList()).Where(s => !s.IsDisabled).ToList();
        if (all.Count == 0)
        {
            Services.ToastService.Info("ไม่มีนักเรียนให้ออกรหัส (ห้องว่างหรือปิดใช้งานทั้งหมด)");
            return;
        }

        var neverLoggedIn = all.Where(s => s.LastLoginAt is null).ToList();
        var title = selected.Count > 1 ? "ที่เลือก"
            : CurrentViewKey == "mustchange" ? "ยังไม่เปลี่ยนรหัสทุกห้อง"
            : CurrentClassName is { } room ? $"{room} ทั้งห้อง"
            : "ทุกคนที่เห็นในตาราง";

        if (PrintSlipsWindow.OpenReissue(this, _api, all, neverLoggedIn, title))
        {
            await ReloadAsync();
        }
    }
}
