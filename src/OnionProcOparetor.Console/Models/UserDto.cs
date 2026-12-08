namespace OnionProcOparetor.Console.Models;

/// <summary>ข้อมูล admin user ที่ได้จาก GET /api/admin/users (ไม่มี password hash/salt)</summary>
public class UserDto
{
    public int Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }

    /// <summary>P2-C1: ข้อความไทยสำหรับคอลัมน์ตาราง (เดิมโชว์ True/False)</summary>
    public string IsBuiltInDisplay => IsBuiltIn ? "ใช่" : "-";
    public string HasDefaultPasswordDisplay => HasDefaultPassword ? "ใช่" : "-";
    public bool HasDefaultPassword { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }

    /// <summary>"Admin" หรือ "Teacher" (WP4b, 2026-10-30) - Server ส่งเป็น string เสมอ (ดู UserEndpoints.cs)</summary>
    public string Role { get; set; } = "Admin";

    /// <summary>ชื่อที่แสดง - ต่างจาก Username ที่ใช้ login และแก้ไม่ได้ (WP4b, 2026-10-30)</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>M0-2: วันหมดอายุของบัญชี (UTC) - null = ไม่หมดอายุ</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>M0-2: "AssignedOnly" หรือ "AllActive" - ใช้เฉพาะ Role = Proctor</summary>
    public string ProctorScope { get; set; } = "AssignedOnly";

    /// <summary>M0-2: Server คำนวณให้ว่าเลยวันหมดอายุแล้วหรือยัง</summary>
    public bool IsExpired { get; set; }

    /// <summary>ชื่อบทบาทภาษาไทยสำหรับตาราง (Proctor = ผู้คุมสอบ) - ค่าจริงยังเป็น Role</summary>
    public string RoleDisplay => Role == "Proctor" ? "ผู้คุมสอบ" : Role;

    /// <summary>คอลัมน์หมดอายุ: "—" ถ้าไม่ตั้ง, ต่อท้าย "(หมดแล้ว)" ถ้าเลยเวลา (แสดงเวลาท้องถิ่น)</summary>
    public string ExpiryDisplay => ExpiresAt is null
        ? "—"
        : OnionProcOparetor.UI.Services.ThaiTime.Format(DateTime.SpecifyKind(ExpiresAt.Value, DateTimeKind.Utc))
          + (IsExpired ? " (หมดแล้ว)" : string.Empty);
}
