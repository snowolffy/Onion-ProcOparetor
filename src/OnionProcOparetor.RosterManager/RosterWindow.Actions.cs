using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.RosterManager.Models;
using OnionProcOparetor.RosterManager.Services;

namespace OnionProcOparetor.RosterManager;

/// <summary>การกระทำของหน้าหลัก (P2-R2a): รีเซ็ต/ปลดล็อก/ย้ายห้อง/ปิดใช้งาน/แก้ไข/เพิ่ม/ส่งออก ทั้งแบบรายคนและหลายคน</summary>
public partial class RosterWindow
{
    private static PasswordSlipDto SlipFor(StudentDto s, string password) => new()
    {
        StudentCode = s.StudentCode, FullName = s.FullName, ClassName = s.ClassName, SchoolEmail = s.SchoolEmail, Password = password
    };

    private IEnumerable<string> RoomNames() => _allStudents.Select(s => s.ClassName).Distinct().OrderBy(c => c, Natural.Comparer);

    // ==================== รีเซ็ตรหัส (r4) ====================

    /// <summary>ถามยืนยัน -> รีเซ็ตทีละคน -> หน้าต่างแสดงรหัสใหม่ครั้งเดียว (+ พิมพ์ใบ) -> โหลดรายชื่อใหม่</summary>
    private async Task ResetStudentsAsync(IReadOnlyList<StudentDto> students)
    {
        if (students.Count == 0) return;

        var title = students.Count == 1 ? $"รีเซ็ตรหัส {students[0].FullName}?" : $"รีเซ็ตรหัส {students.Count} คน?";
        var body = students.Count == 1
            ? "รหัสเดิมใช้ไม่ได้ทันที · ได้รหัสสุ่มใหม่ แล้วพิมพ์ใบได้"
            : "รหัสเดิมของทุกคนใช้ไม่ได้ทันที · ได้รหัสสุ่มใหม่ แล้วพิมพ์ใบได้";
        if (!ConfirmWindow.Ask(this, title, body, "รีเซ็ต")) return;

        var slips = new List<PasswordSlipDto>();
        string? firstError = null;
        foreach (var student in students)
        {
            var (success, message, generated) = await _api.ResetPasswordAsync(student.Id);
            if (success && generated is not null) slips.Add(SlipFor(student, generated));
            else firstError ??= message;
        }

        if (slips.Count == 0)
        {
            ToastService.Error(firstError ?? "รีเซ็ตรหัสผ่านไม่สำเร็จเลย");
            return;
        }

        if (slips.Count < students.Count)
        {
            ToastService.Error($"รีเซ็ตสำเร็จ {slips.Count}/{students.Count} คน · {firstError}");
        }

        await ShowSlipsAsync($"รีเซ็ตรหัสแล้ว {slips.Count} คน", slips);
    }

    /// <summary>แสดงรหัสผ่านใหม่ (ดูได้ครั้งเดียว) - ปุ่มหลักคือพิมพ์ใบรหัส</summary>
    private async Task ShowSlipsAsync(string title, List<PasswordSlipDto> slips)
    {
        _lastPrintableSlips = slips;
        var dialog = new ResetResultWindow(title, slips) { Owner = this };
        var print = dialog.ShowDialog() == true && dialog.PrintRequested;
        await ReloadAsync();
        if (print) OpenPrintWindow(slips);
    }

    private void OpenPrintWindow(List<PasswordSlipDto> slips)
    {
        var printWindow = new PrintSlipsWindow(slips) { Owner = this };
        printWindow.ShowDialog();
    }

    // ==================== ปลดล็อก / ปิดใช้งาน / ย้ายห้อง ====================

    private async Task UnlockAsync(IReadOnlyList<StudentDto> students)
    {
        var targets = students.Where(s => s.IsLocked).ToList();
        var failed = 0;
        string? error = null;
        foreach (var s in targets)
        {
            var (ok, message) = await _api.UnlockAsync(s.Id);
            if (!ok) { failed++; error ??= message; }
        }

        if (failed == 0) ToastService.Success(targets.Count == 1 ? $"ปลดล็อก {targets[0].StudentCode} แล้ว" : $"ปลดล็อก {targets.Count} คนแล้ว");
        else ToastService.Error($"ปลดล็อกไม่สำเร็จ {failed}/{targets.Count} คน · {error}");

        await ReloadAsync();
    }

    private async Task SetDisabledAsync(IReadOnlyList<StudentDto> students, bool disable)
    {
        var verb = disable ? "ปิดใช้งาน" : "เปิดใช้งาน";
        var title = students.Count == 1 ? $"{verb} {students[0].FullName}?" : $"{verb} {students.Count} คน?";
        var body = disable ? "ล็อกอินไม่ได้จนกว่าจะเปิดใหม่ · ประวัติอยู่ครบ" : "นักเรียนกลับมาล็อกอินได้ตามปกติ";
        if (!ConfirmWindow.Ask(this, title, body, verb, danger: disable)) return;

        var failed = 0;
        string? error = null;
        foreach (var s in students)
        {
            var (ok, message) = await _api.SetDisabledAsync(s.Id, disable);
            if (!ok) { failed++; error ??= message; }
        }

        if (failed == 0) ToastService.Success($"{verb} {students.Count} คนแล้ว");
        else ToastService.Error($"{verb}ไม่สำเร็จ {failed}/{students.Count} คน · {error}");

        await ReloadAsync();
    }

    private async Task MoveAsync(IReadOnlyList<StudentDto> students)
    {
        var message = students.Count == 1
            ? $"ย้าย {students[0].FullName} ไปห้อง"
            : $"ย้าย {students.Count} คนที่เลือกไปห้อง";
        var room = TextInputWindow.AskChoice(this, "ย้ายห้อง", message, RoomNames());
        if (string.IsNullOrWhiteSpace(room)) return;

        var failed = 0;
        foreach (var s in students)
        {
            var (ok, _) = await _api.MoveClassAsync(s.Id, room);
            if (!ok) failed++;
        }

        ToastService.Success(failed == 0
            ? $"ย้าย {students.Count} คนไปห้อง {room} แล้ว"
            : $"ย้ายสำเร็จ {students.Count - failed}/{students.Count} คน");
        await ReloadAsync();
    }

    // ==================== แผงขวา ====================

    private StudentDto? PanelStudent => SelectedStudents is { Count: 1 } one ? one[0] : null;

    private async void PanelUnlockButton_Click(object sender, RoutedEventArgs e)
    {
        if (PanelStudent is { } s) await UnlockAsync(new[] { s });
    }

    private async void PanelResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (PanelStudent is { } s) await ResetStudentsAsync(new[] { s });
    }

    private async void PanelEditButton_Click(object sender, RoutedEventArgs e)
    {
        if (PanelStudent is { } s) await EditAsync(s);
    }

    private async void PanelMoveButton_Click(object sender, RoutedEventArgs e)
    {
        if (PanelStudent is { } s) await MoveAsync(new[] { s });
    }

    private async void PanelDisableButton_Click(object sender, RoutedEventArgs e)
    {
        if (PanelStudent is { } s) await SetDisabledAsync(new[] { s }, !s.IsDisabled);
    }

    private async Task EditAsync(StudentDto student)
    {
        var editWindow = new AddEditStudentWindow(_api, student, _allStudents) { Owner = this };
        if (editWindow.ShowDialog() == true) await ReloadAsync();
    }

    // ==================== ปุ่มลัดท้ายแถว ====================

    private static StudentDto? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as StudentDto;

    private async void RowUnlockButton_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } s) await UnlockAsync(new[] { s });
    }

    private async void RowResetButton_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } s) await ResetStudentsAsync(new[] { s });
    }

    private void RowMoreButton_Click(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is not { } s || sender is not Button button) return;

        var menu = new ContextMenu { PlacementTarget = button, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (_api.IsAdmin)
        {
            var edit = new MenuItem { Header = "แก้ข้อมูล…" };
            edit.Click += async (_, _) => await EditAsync(s);
            var move = new MenuItem { Header = "ย้ายห้อง…" };
            move.Click += async (_, _) => await MoveAsync(new[] { s });
            var toggle = new MenuItem { Header = s.IsDisabled ? "เปิดใช้งานบัญชี" : "ปิดใช้งานบัญชี" };
            toggle.Click += async (_, _) => await SetDisabledAsync(new[] { s }, !s.IsDisabled);
            menu.Items.Add(edit);
            menu.Items.Add(move);
            menu.Items.Add(new Separator());
            menu.Items.Add(toggle);
        }
        else
        {
            menu.Items.Add(new MenuItem { Header = "ต้องเป็น Admin ถึงจะแก้ข้อมูลได้", IsEnabled = false });
        }
        menu.IsOpen = true;
    }

    // ==================== แถบ bulk ====================

    private async void BulkResetButton_Click(object sender, RoutedEventArgs e) => await ResetStudentsAsync(SelectedStudents);
    private async void BulkMoveButton_Click(object sender, RoutedEventArgs e) => await MoveAsync(SelectedStudents);
    private async void BulkUnlockButton_Click(object sender, RoutedEventArgs e) => await UnlockAsync(SelectedStudents);
    private async void BulkDisableButton_Click(object sender, RoutedEventArgs e) => await SetDisabledAsync(SelectedStudents, true);

    // ==================== ปุ่มหลักของมุมมอง "ต้องดูแล" ====================

    private async void AttentionPrimaryButton_Click(object sender, RoutedEventArgs e)
    {
        if (_viewKey == "locked")
        {
            var targets = _visibleStudents.Where(s => s.IsLocked).ToList();
            if (targets.Count == 0) return;
            if (!ConfirmWindow.Ask(this, $"ปลดล็อก {targets.Count} คน?", "ทุกคนที่ถูกล็อกในรายการนี้จะล็อกอินได้อีกครั้ง", "ปลดล็อกทั้งหมด")) return;
            await UnlockAsync(targets);
        }
        else if (_viewKey == "mustchange")
        {
            ReissueButton_Click(sender, e);
        }
    }

    // ==================== เพิ่ม / นำเข้า / เครื่องมือ ====================

    private async void AddButton_Click(object sender, RoutedEventArgs e)
    {
        var addWindow = new AddEditStudentWindow(_api, null, _allStudents, CurrentClassName) { Owner = this };
        if (addWindow.ShowDialog() != true) return;

        if (addWindow.CreatedSlip is { } slip)
        {
            await ShowSlipsAsync("เพิ่มนักเรียนแล้ว", new List<PasswordSlipDto> { slip });
        }
        else
        {
            await ReloadAsync();
        }
    }

    private async void ImportButton_Click(object sender, RoutedEventArgs e)
    {
        var importWindow = new ImportWizardWindow(_api) { Owner = this };
        importWindow.ShowDialog();

        if (importWindow.ImportedSlips.Count > 0)
        {
            _lastPrintableSlips = importWindow.ImportedSlips;
        }

        await ReloadAsync();
    }

    private void ToolsButton_Click(object sender, RoutedEventArgs e)
    {
        ToolsMenu.PlacementTarget = ToolsButton;
        ToolsMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        ToolsMenu.IsOpen = true;
    }

    private async void PromoteMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var promoteWindow = new PromoteWindow(_api) { Owner = this };
        if (promoteWindow.ShowDialog() == true) await ReloadAsync();
    }

    private async void ExportAllMenuItem_Click(object sender, RoutedEventArgs e) => await ExportAsync(null, null);

    private async void ExportFooterButton_Click(object sender, RoutedEventArgs e) =>
        await ExportAsync(_viewKey == "room" ? _className : null, IsAttentionView ? _viewKey : null);

    private async Task ExportAsync(string? className, string? status)
    {
        var (bytes, error) = await _api.ExportStudentsAsync(className, status);
        if (bytes is null)
        {
            ToastService.Error(error ?? "ส่งออกไม่สำเร็จ");
            return;
        }

        var name = $"รายชื่อนักเรียน{(className is null ? "" : "-" + className.Replace('/', '-'))}.xlsx";
        SaveBytes(bytes, name, "ส่งออกรายชื่อแล้ว");
    }

    private async void SampleMenuItem_Click(object sender, RoutedEventArgs e)
    {
        var (bytes, error) = await _api.DownloadImportSampleAsync();
        if (bytes is null)
        {
            ToastService.Error(error ?? "ดาวน์โหลดไม่สำเร็จ");
            return;
        }

        SaveBytes(bytes, "students-sample.xlsx", "บันทึกไฟล์ตัวอย่างแล้ว");
    }

    private void SaveBytes(byte[] bytes, string fileName, string successMessage)
    {
        var dialog = new Microsoft.Win32.SaveFileDialog { FileName = fileName, Filter = "Excel (*.xlsx)|*.xlsx", DefaultExt = ".xlsx" };
        if (dialog.ShowDialog(this) != true) return;

        try
        {
            System.IO.File.WriteAllBytes(dialog.FileName, bytes);
            ToastService.Success($"{successMessage}: {System.IO.Path.GetFileName(dialog.FileName)}");
        }
        catch (Exception ex)
        {
            ToastService.Error($"บันทึกไฟล์ไม่สำเร็จ: {ex.Message}");
        }
    }

    private void ChangeMyPasswordMenuItem_Click(object sender, RoutedEventArgs e)
    {
        new ChangeMyPasswordWindow(_api, forced: false) { Owner = this }.ShowDialog();
    }
}
