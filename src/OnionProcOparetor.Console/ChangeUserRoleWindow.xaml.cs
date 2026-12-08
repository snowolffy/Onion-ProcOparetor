using System;
using System.Globalization;
using System.Linq;
using System.Windows;
using System.Windows.Controls;

namespace OnionProcOparetor.Console;

/// <summary>เปลี่ยน role ของบัญชีหนึ่ง (WP4b, 2026-10-30) - เรียกจากแท็บ "ผู้ใช้" ของ DashboardWindow
/// เฉพาะ Admin (ปุ่มที่เปิดหน้าต่างนี้ถูกซ่อนไว้ก่อนแล้วถ้า login เป็น Teacher - ดู ApplyRolePermissions)</summary>
public partial class ChangeUserRoleWindow : UserControl
{
    /// <summary>UI-3b (2026-11-03): true = บันทึกแล้ว (อ่าน NewRole ต่อ) false = ยกเลิก</summary>
    public event Action<bool>? ResultChosen;

    /// <summary>0 = Admin, 1 = Teacher, 2 = ผู้คุมสอบ (ตรง enum AdminRole ฝั่ง Server)</summary>
    public int NewRole { get; private set; }

    /// <summary>M0-2: 0 = เฉพาะรอบที่มอบหมาย, 1 = ทุกรอบที่กำลังสอบ (ใช้เฉพาะผู้คุมสอบ)</summary>
    public int NewProctorScope { get; private set; }

    /// <summary>M0-2: null = ไม่หมดอายุ</summary>
    public DateTimeOffset? NewExpiresAt { get; private set; }

    public ChangeUserRoleWindow(Models.UserDto user)
    {
        InitializeComponent();
        Shell.Title = "แก้ Role / วันหมดอายุ";
        Shell.Subtitle = user.Username;

        var currentItem = RoleCombo.Items.Cast<ComboBoxItem>()
            .FirstOrDefault(i => string.Equals((string)i.Tag, user.Role switch { "Admin" => "0", "Teacher" => "1", "Proctor" => "2", _ => "0" }));
        RoleCombo.SelectedItem = currentItem ?? RoleCombo.Items[0];
        ScopeCombo.SelectedIndex = user.ProctorScope == "AllActive" ? 1 : 0;
        ScopeCombo.IsEnabled = user.Role == "Proctor";

        // built-in ตั้งวันหมดอายุไม่ได้ (Server กัน lockout)
        ExpiryCheck.IsEnabled = !user.IsBuiltIn;
        if (user.ExpiresAt is { } expires)
        {
            ExpiryCheck.IsChecked = true;
            ExpiryBox.Text = DateTime.SpecifyKind(expires, DateTimeKind.Utc).ToLocalTime()
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
        else
        {
            ExpiryBox.Text = DateTime.Now.AddDays(1).Date.AddHours(17)
                .ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
        }
    }

    private void RoleCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ScopeCombo is null) return;
        ScopeCombo.IsEnabled = (RoleCombo.SelectedItem as ComboBoxItem)?.Tag as string == "2";
    }

    private void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        if (RoleCombo.SelectedItem is not ComboBoxItem selected)
        {
            StatusText.Text = "กรุณาเลือก role";
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger.Default");
            return;
        }

        NewExpiresAt = null;
        if (ExpiryCheck.IsChecked == true)
        {
            if (!DateTime.TryParseExact(ExpiryBox.Text.Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var local))
            {
                StatusText.Text = "วันหมดอายุต้องอยู่ในรูปแบบ yyyy-MM-dd HH:mm (เช่น 2026-11-12 17:00)";
                StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger.Default");
                return;
            }
            NewExpiresAt = new DateTimeOffset(DateTime.SpecifyKind(local, DateTimeKind.Local));
        }

        NewRole = int.Parse((string)selected.Tag);
        NewProctorScope = ScopeCombo.SelectedIndex == 1 ? 1 : 0;
        ResultChosen?.Invoke(true);
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        ResultChosen?.Invoke(false);
    }
}
