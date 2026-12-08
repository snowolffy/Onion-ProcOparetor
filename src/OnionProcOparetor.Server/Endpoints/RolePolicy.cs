using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Models;

namespace OnionProcOparetor.Server.Endpoints;

/// <summary>
/// ตารางสิทธิ์ระดับ endpoint ของบทบาท Proctor (M0-2, 2026-11-10) - รวมไว้ที่เดียว ไม่ไล่ใส่ในทุก endpoint
///
/// - Admin: ผ่านหมด · Teacher: ใช้ RequireAdmin รายจุดเหมือนเดิม (ห้ามแก้กฎถาวร/ผู้ใช้/ห้อง/ตั้งค่า แต่ GET กฎเว็บได้)
/// - Proctor: ผ่านเฉพาะรายการใน <see cref="ProctorRoutes"/> (allow-list) นอกนั้นตอบ 403 forbidden_role
///   ตรวจที่ <see cref="RolePolicyMiddleware"/> ก่อนถึง endpoint · คำสั่งที่สั่งได้ตรวจเพิ่มที่ <see cref="CheckCommandType"/>
/// - endpoint ที่ไม่ใช้ X-Auth-Token (Agent/นักเรียน/SignalR) ไม่โดนตรวจ เพราะไม่มี token ของครู
/// </summary>
public static class RolePolicy
{
    // (method, regex ของ path) - เพิ่ม endpoint ใหม่ที่ผู้คุมสอบต้องใช้ที่นี่ที่เดียว
    private static readonly (string Method, Regex Path)[] ProctorRoutes =
    {
        Route("GET", "/api/clients"),                        // รายการเครื่อง + สถานะ
        Route("GET", "/api/commands/batch/[^/]+"),           // ผลคำสั่งที่เพิ่งสั่ง
        Route("POST", "/api/commands/[^/]+"),                // สั่งคำสั่งคุมห้อง (จำกัดชนิดด้วย ProctorCommandTypes)
        Route("POST", "/api/commands/\\d+/cancel"),
        Route("GET", "/api/global"),                         // สถานะ enforcement ทั้งระบบ (อ่านอย่างเดียว)
        Route("GET", "/api/modules"),                        // รายการโมดูลที่เปิด
        Route("GET", "/api/raisehand"),                      // คิวยกมือ
        Route("POST", "/api/raisehand/\\d+/resolve"),        // ตอบยกมือ
        // ระบบสอบใหม่ (M1-1) - ผู้คุมสอบดู/คุมได้เฉพาะรอบตาม ProctorScope (กรองใน ExamRoundEndpoints.LoadRoundAsync)
        Route("GET", "/api/exam/rounds"),
        Route("GET", "/api/exam/rounds/\\d+"),
        Route("GET", "/api/exam/rounds/\\d+/live"),
        Route("GET", "/api/exam/rounds/\\d+/events"),
        Route("GET", "/api/exam/rounds/\\d+/attempts"),        // ผลสอบรายคน (เฉพาะชุดที่ ProctorCanSeeResults - ตรวจใน handler)
        Route("GET", "/api/exam/busy-clients"),                // เครื่องที่ติดรอบอื่น (หน้าย้ายเครื่อง)
        Route("POST", "/api/exam/rounds/\\d+/start"),
        Route("POST", "/api/exam/rounds/\\d+/extend"),
        Route("POST", "/api/exam/rounds/\\d+/move"),
        Route("POST", "/api/exam/rounds/\\d+/add-client"),
        Route("GET", "/api/exam/assets/[^/]+"),                // รูปประกอบโจทย์ (หน้าคุมสอบ)
        Route("POST", "/api/exam-control/rounds/\\d+/end"),     // จบรอบ (อยู่นอกประตูโมดูล ผ่านเสมอ)
        Route("POST", "/api/exam-control/rounds/\\d+/remove-client"),
        Route("POST", "/api/admin/users/\\d+/change-password"), // เปลี่ยนรหัสผ่านตัวเอง (handler บังคับ id ตัวเอง)
        Route("PUT", "/api/admin/users/\\d+/display-name"),     // แก้ชื่อที่แสดงของตัวเอง (handler บังคับ id ตัวเอง)
    };

    /// <summary>คำสั่งคุมห้องที่ผู้คุมสอบสั่งได้: ล็อก/ปลดล็อก/ข้อความ/ดูจอ/ปิด-รีสตาร์ต/บล็อกอินพุต</summary>
    private static readonly HashSet<string> ProctorCommandTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "LockWorkstation", "UnlockWorkstation", "BroadcastMessage", "StartVncSession",
        "Shutdown", "Restart", "BlockTargetInput", "UnblockTargetInput"
    };

    private static (string, Regex) Route(string method, string pattern) =>
        (method, new Regex("^" + pattern + "/?$", RegexOptions.IgnoreCase | RegexOptions.Compiled));

    public static bool IsProctorAllowed(string method, string path) =>
        ProctorRoutes.Any(r => r.Method.Equals(method, StringComparison.OrdinalIgnoreCase) && r.Path.IsMatch(path));

    public static IResult Forbidden(string? detail = null) =>
        Results.Json(
            new { error = "forbidden_role", message = detail ?? "This account's role does not have permission to perform this action." },
            statusCode: StatusCodes.Status403Forbidden);

    /// <summary>คืน 403 ถ้าบัญชีนี้สั่งคำสั่งชนิดนี้ไม่ได้ (เฉพาะ Proctor) · null = ผ่าน</summary>
    public static IResult? CheckCommandType(AdminUser admin, string commandType) =>
        admin.Role == AdminRole.Proctor && !ProctorCommandTypes.Contains(commandType)
            ? Forbidden($"Proctor accounts cannot send '{commandType}'.")
            : null;
}

/// <summary>
/// ตรวจสิทธิ์ของ Proctor ก่อนถึง endpoint (ดู <see cref="RolePolicy"/>) - เฉพาะ request ที่มี X-Auth-Token
/// ถ้า token ไม่ถูกต้อง/บัญชีหมดอายุ ปล่อยผ่านให้ endpoint ตอบ 401 เอง
/// </summary>
public class RolePolicyMiddleware
{
    private readonly RequestDelegate _next;

    public RolePolicyMiddleware(RequestDelegate next) => _next = next;

    public async Task InvokeAsync(HttpContext context, CoreDbContext db)
    {
        if (context.Request.Path.StartsWithSegments("/api")
            && context.Request.Headers.TryGetValue("X-Auth-Token", out var tokenValue))
        {
            var tokenString = tokenValue.ToString();
            var role = await db.AuthTokens
                .Where(t => t.Token == tokenString && t.ExpiresAt > DateTime.UtcNow)
                .Join(db.AdminUsers, t => t.AdminUserId, u => u.Id, (t, u) => (AdminRole?)u.Role)
                .FirstOrDefaultAsync();

            if (role == AdminRole.Proctor
                && !RolePolicy.IsProctorAllowed(context.Request.Method, context.Request.Path.Value ?? string.Empty))
            {
                await RolePolicy.Forbidden().ExecuteAsync(context);
                return;
            }
        }

        await _next(context);
    }
}
