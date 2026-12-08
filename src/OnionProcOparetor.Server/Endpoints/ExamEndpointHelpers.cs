using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Models;
using static OnionProcOparetor.Server.Endpoints.AuthHelpers;

namespace OnionProcOparetor.Server.Endpoints;

/// <summary>ตัวช่วยตรวจสิทธิ์ร่วมของ endpoint ฝั่งครู/ผู้คุมสอบของโมดูล Exam</summary>
public static class ExamEndpointHelpers
{
    /// <summary>
    /// ตรวจ token + บังคับเปลี่ยนรหัสผ่านครั้งแรก · allowProctor=false = Admin/Teacher เท่านั้น
    /// (Proctor ถูก RolePolicy ปิดทาง path ที่ไม่อยู่ใน allow-list อยู่แล้ว แต่เช็คซ้ำที่นี่เป็นชั้นที่สอง)
    /// </summary>
    public static async Task<(AdminUser? Admin, IResult? Fail)> AuthorizeAsync(
        HttpRequest request, CoreDbContext db, bool allowProctor = false)
    {
        var admin = await GetAuthorizedAdmin(request, db);
        if (admin is null) return (null, Results.Unauthorized());
        if (admin.HasDefaultPassword)
            return (null, Results.Json(new { error = "Password change required before continuing." }, statusCode: 403));
        if (admin.Role == AdminRole.Proctor && !allowProctor)
            return (null, RolePolicy.Forbidden());
        return (admin, null);
    }

    public static IResult NotFound(string what) => Results.NotFound(new { error = "not_found", message = what });

    public static IResult Bad(string error, string message) => Results.BadRequest(new { error, message });

    public static IResult Conflict(string error, string message) =>
        Results.Json(new { error, message }, statusCode: StatusCodes.Status409Conflict);

    public static IResult Forbid(string message = "ไม่มีสิทธิ์กับข้อมูลนี้") =>
        Results.Json(new { error = "forbidden", message }, statusCode: StatusCodes.Status403Forbidden);
}
