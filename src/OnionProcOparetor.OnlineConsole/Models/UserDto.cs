namespace OnionProcOparetor.OnlineConsole.Models;

/// <summary>Ported from OnionProcOparetor.Console/Models/UserDto.cs (identical - GET /api/admin/users)</summary>
public class UserDto
{
    public int Id { get; set; }
    public string Username { get; set; } = string.Empty;
    public bool IsBuiltIn { get; set; }
    public bool HasDefaultPassword { get; set; }
    public DateTime CreatedAt { get; set; }
    public DateTime? LastLoginAt { get; set; }

    /// <summary>"Admin" หรือ "Teacher" (WP4, 2026-10-30) - Server ส่งเป็น string เสมอ (ดู UserEndpoints.cs)</summary>
    public string Role { get; set; } = "Admin";

    /// <summary>ชื่อที่แสดง - ต่างจาก Username ที่ใช้ login (WP4, 2026-10-30)</summary>
    public string DisplayName { get; set; } = string.Empty;

    /// <summary>M0-2: วันหมดอายุของบัญชี (UTC) - null = ไม่หมดอายุ</summary>
    public DateTime? ExpiresAt { get; set; }

    /// <summary>M0-2: "AssignedOnly" หรือ "AllActive" - ใช้เฉพาะ Role = Proctor</summary>
    public string ProctorScope { get; set; } = "AssignedOnly";

    /// <summary>M0-2: Server คำนวณให้ว่าเลยวันหมดอายุแล้วหรือยัง</summary>
    public bool IsExpired { get; set; }

    /// <summary>ชื่อบทบาทภาษาไทยสำหรับแสดงผล (Proctor = ผู้คุมสอบ)</summary>
    public string RoleDisplay => Role == "Proctor" ? "ผู้คุมสอบ" : Role;
}
