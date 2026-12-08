namespace OnionProcOparetor.Server.Models;

/// <summary>
/// ค่าตั้งการแสดงผลของเมนูต่อบัญชี (M0-3, 2026-11-10) อยู่ใน core.db - เก็บที่ Server ไม่ใช่ไฟล์ในเครื่องครู
/// เพราะเครื่องครูอาจถูก freeze และ OnlineConsole ใช้บัญชีเดียวกันจากมือถือ
/// ตอนนี้เก็บอย่างเดียว: กลุ่มเมนูที่พับไว้ (รหัสกลุ่ม เช่น "web", "logs") · ไม่มีแถว = ไม่พับอะไรเลย
/// ไม่ใช่ FK ข้ามไฟล์ - AdminUserId เป็นแค่เลข id ในตาราง AdminUsers ของ core.db เดียวกัน
/// </summary>
public class AdminUiPref
{
    /// <summary>รหัสบัญชี (primary key) - หนึ่งแถวต่อบัญชี</summary>
    public int AdminUserId { get; set; }

    /// <summary>JSON array ของรหัสกลุ่มที่พับอยู่ เช่น ["logs","web"]</summary>
    public string CollapsedGroupsJson { get; set; } = "[]";

    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
