using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Models;
using OnionProcOparetor.Server.Services;
using System.Security.Cryptography;

namespace OnionProcOparetor.Server.Endpoints;

/// <summary>setup ครั้งแรก + login ของ Console</summary>
public static class AuthEndpoints
{
    // P2-C4: กันกด setup พร้อมกัน (เช็คไม่มีบัญชี + สร้าง ต้องไม่แทรกกัน)
    private static readonly SemaphoreSlim SetupLock = new(1, 1);

    private sealed record FirstSetupRequest(string? Username, string? DisplayName, string? Password);

    public static WebApplication MapAuthEndpoints(this WebApplication app)
    {
        // ---- Auth Endpoints ----

        // P2-C4: Console ถามก่อนแสดงหน้าล็อกอินว่า Server ยังไม่มีบัญชีเลยหรือไม่ (ไม่ต้อง auth - บอกแค่ true/false)
        app.MapGet("/api/auth/setup-status", async (CoreDbContext db) =>
            Results.Ok(new { setupNeeded = !await db.AdminUsers.AnyAsync() }));

        // สร้าง admin คนแรก (ครั้งเดียวตลอดอายุ DB)
        // - ไม่มี body (installer run-setup.ps1) + loopback = built-in "Administrator" password ว่าง (เดิม)
        // - มี body {username, displayName, password} = สร้างตามที่กรอกในหน้า "ตั้งค่าครั้งแรก" ของ Console
        // P2-C4 (13 พ.ย. 2569, ผู้ใช้ตัดสิน): รับจากเครื่องอื่นใน LAN ได้ "เฉพาะตอนยังไม่มีบัญชีเลย" (ยอมรับ
        // ความเสี่ยงที่คนใน LAN ชิงตั้งก่อนได้) - เช็ค "ไม่มีบัญชี" + สร้าง อยู่ใต้ lock เดียวกัน กันกดพร้อมกัน
        // แล้วทั้งคู่ผ่าน (Server เป็น process เดียว + SQLite ไฟล์เดียว จึงใช้ lock ใน process ได้) และ
        // บันทึก audit พร้อม IP ผู้เรียก ส่วนรหัสผ่านว่างจากเครื่องอื่นยังห้ามเด็ดขาด (เหตุผลเดิมจาก security audit 2026-08-31)
        app.MapPost("/api/auth/setup", async (HttpRequest httpRequest, CoreDbContext db, IActivityLogService activityLog, ILoggerFactory loggerFactory) =>
        {
            var logger = loggerFactory.CreateLogger("Auth");
            var remoteIp = httpRequest.HttpContext.Connection.RemoteIpAddress;
            var isLoopback = remoteIp is not null && System.Net.IPAddress.IsLoopback(remoteIp);
            var ipText = remoteIp is null ? "unknown" : (remoteIp.IsIPv4MappedToIPv6 ? remoteIp.MapToIPv4() : remoteIp).ToString();

            FirstSetupRequest? body = null;
            if (httpRequest.ContentLength is > 0 || httpRequest.Headers.ContainsKey("Transfer-Encoding"))
            {
                try { body = await httpRequest.ReadFromJsonAsync<FirstSetupRequest>(); }
                catch { return Results.BadRequest(new { error = "invalid_body" }); }
            }

            var hasCredentials = body is not null && !string.IsNullOrWhiteSpace(body.Username);
            if (!hasCredentials && !isLoopback)
            {
                logger.LogWarning("ปฏิเสธ /api/auth/setup จาก {RemoteIp} - ไม่มีข้อมูลบัญชี (รหัสผ่านว่างอนุญาตเฉพาะ loopback)", ipText);
                return Results.Json(new { error = "First-time setup from another machine must supply a username and password." },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            string username = "Administrator", displayName = "Administrator", password = string.Empty;
            if (hasCredentials)
            {
                username = body!.Username!.Trim();
                displayName = string.IsNullOrWhiteSpace(body.DisplayName) ? username : body.DisplayName.Trim();
                password = body.Password ?? string.Empty;
                if (password.Length < 8)
                {
                    return Results.BadRequest(new { error = "password_too_short", message = "รหัสผ่านต้องมีอย่างน้อย 8 ตัวอักษร" });
                }
            }

            AdminUser admin;
            await SetupLock.WaitAsync();
            try
            {
                if (await db.AdminUsers.AnyAsync())
                {
                    return Results.Json(new { error = "already_setup", message = "มีผู้ตั้งค่าไปแล้ว" },
                        statusCode: StatusCodes.Status409Conflict);
                }

                var salt = PasswordHasher.GenerateSalt();
                admin = new AdminUser
                {
                    Username = username,
                    PasswordSalt = salt,
                    PasswordHash = PasswordHasher.HashPassword(password, salt),
                    IsBuiltIn = true,
                    // เลือกรหัสผ่านเองแล้ว = ไม่ต้องบังคับเปลี่ยน
                    HasDefaultPassword = !hasCredentials,
                    CreatedAt = DateTime.UtcNow,
                    // WP4 (2026-10-30): บัญชีแรก/built-in ต้องเป็น Admin เสมอ (กัน lockout)
                    Role = AdminRole.Admin,
                    DisplayName = displayName
                };
                db.AdminUsers.Add(admin);
                await db.SaveChangesAsync();
            }
            finally
            {
                SetupLock.Release();
            }

            logger.LogWarning("ตั้งค่าครั้งแรก: สร้าง admin {Username} จาก {RemoteIp}", admin.Username, ipText);
            await activityLog.LogAdminActionAsync(admin, "FirstSetup",
                $"ตั้งค่าครั้งแรก: สร้างบัญชี Admin {admin.Username} จาก IP {ipText}",
                detailJson: System.Text.Json.JsonSerializer.Serialize(new { ip = ipText, loopback = isLoopback }));

            return Results.Ok(new
            {
                message = hasCredentials
                    ? "First admin account created."
                    : "Built-in Administrator account created with empty password. Please log in and change the password immediately.",
                username = admin.Username
            });
        });

        // login - ตรวจ username/password
        app.MapPost("/api/auth/login", async (
            LoginRequest req,
            HttpRequest httpRequest,
            CoreDbContext db,
            IActivityLogService activityLog,
            LoginThrottle loginThrottle) =>
        {
            // ---- ตรวจ lockout ก่อนแตะ DB/PBKDF2 (2026-08-31, จาก security audit) ----
            // ต้องอยู่บนสุดจริงๆ ไม่ใช่หลังตรวจรหัสผ่าน: ถ้าปล่อยให้คำนวณ PBKDF2 100k iterations ทุก request
            // ที่ยิงเข้ามา endpoint นี้จะกลายเป็นช่อง CPU-exhaustion DoS ในตัวมันเอง
            var remoteIp = httpRequest.HttpContext.Connection.RemoteIpAddress?.ToString();
            if (loginThrottle.GetRemainingLockout(req.Username, remoteIp) is { } remainingLockout)
            {
                return Results.Json(
                    new { error = $"ลองผิดหลายครั้งเกินไป กรุณารออีก {Math.Ceiling(remainingLockout.TotalSeconds)} วินาที" },
                    statusCode: StatusCodes.Status429TooManyRequests);
            }

            var admin = await db.AdminUsers.FirstOrDefaultAsync(u => u.Username == req.Username);
            if (admin is null)
            {
                // นับ username ที่ไม่มีอยู่จริงด้วย - ไม่งั้นการไล่เดา username ไม่ถูกจำกัดเลย
                loginThrottle.RecordFailure(req.Username, remoteIp);
                return Results.Unauthorized();
            }

            var isValid = PasswordHasher.VerifyPassword(req.Password, admin.PasswordSalt, admin.PasswordHash);
            if (!isValid)
            {
                loginThrottle.RecordFailure(req.Username, remoteIp);
                return Results.Unauthorized();
            }

            // บัญชีหมดอายุ (M0-2): ตรวจหลังรหัสผ่านถูกเท่านั้น (ไม่เปิดช่องให้เดา username ว่ามีหรือหมดอายุ)
            if (AuthHelpers.IsAccountExpired(admin))
            {
                return Results.Json(
                    new { error = "account_expired", message = "บัญชีนี้หมดอายุแล้ว กรุณาติดต่อผู้ดูแลระบบ" },
                    statusCode: StatusCodes.Status403Forbidden);
            }

            loginThrottle.RecordSuccess(req.Username, remoteIp);
            admin.LastLoginAt = DateTime.UtcNow;

            // ออก token ใหม่ อายุ 12 ชั่วโมง (พอสำหรับใช้งานหนึ่งวันเรียน)
            var tokenString = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            var authToken = new AuthToken
            {
                Token = tokenString,
                AdminUserId = admin.Id,
                CreatedAt = DateTime.UtcNow,
                ExpiresAt = DateTime.UtcNow.AddHours(12)
            };
            db.AuthTokens.Add(authToken);

            await db.SaveChangesAsync();

            await activityLog.LogAdminActionAsync(admin, "AdminLoggedIn", $"{admin.Username} เข้าสู่ระบบ");

            return Results.Ok(new
            {
                message = "Login successful.",
                username = admin.Username,
                token = tokenString,
                hasDefaultPassword = admin.HasDefaultPassword,
                adminId = admin.Id,
                // WP4 (2026-10-30): Console/OnlineConsole ใช้ role ซ่อนปุ่มที่ Teacher ใช้ไม่ได้ และใช้
                // displayName แสดงแทน username ตามจุดที่ roadmap ระบุ (แถบล่าง Console ฯลฯ)
                role = admin.Role.ToString(),
                displayName = string.IsNullOrWhiteSpace(admin.DisplayName) ? admin.Username : admin.DisplayName,
                expiresAt = admin.ExpiresAt,
                proctorScope = admin.ProctorScope.ToString()
            });
        });

        return app;
    }
}
