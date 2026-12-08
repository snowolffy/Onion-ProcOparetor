namespace OnionProcOparetor.RosterManager.Models;

/// <summary>
/// Settings ฝั่ง Roster Manager เท่านั้น - persist ผ่าน Services/SettingsService ที่
/// %ProgramData%\OnionProcOparetor\RosterManager\roster-settings.json (pattern เดียวกับ
/// Console/Models/ConsoleSettings.cs แต่เล็กกว่ามาก เพราะโปรแกรมนี้ทำแค่เรื่อง roster เรื่องเดียว)
/// </summary>
public class RosterSettings
{
    public RosterConnectionSettings Connection { get; set; } = new();
    public string? Theme { get; set; }
}

public class RosterConnectionSettings
{
    // P2-F2: ไม่ใส่ค่าเริ่มต้นเป็น localhost:8787 (พอร์ต dev) - เครื่องแรกเริ่มว่าง แล้วจำค่าที่ใช้ล่าสุดไว้เอง
    public string ServerHost { get; set; } = string.Empty;
    public string ServerPort { get; set; } = string.Empty;
    public bool UseHttps { get; set; } = false;
    public string Username { get; set; } = string.Empty;
}
