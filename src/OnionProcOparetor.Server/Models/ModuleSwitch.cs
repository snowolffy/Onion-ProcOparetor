namespace OnionProcOparetor.Server.Models;

/// <summary>
/// สวิตช์เปิด/ปิดโมดูล (M0-1, 2026-11-10) อยู่ใน core.db - ไม่มีแถว = เปิด (ค่าเริ่มต้นเปิดทุกโมดูล)
/// Key ตรงกับ <see cref="Data.AppModules"/> เช่น "website", "signin", "teaching"
/// </summary>
public class ModuleSwitch
{
    /// <summary>รหัสโมดูล (primary key) - ไม่ใช่ FK ข้ามไฟล์ เป็นแค่ string เทียบกับรายการใน AppModules</summary>
    public string Key { get; set; } = string.Empty;

    public bool IsEnabled { get; set; } = true;

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
