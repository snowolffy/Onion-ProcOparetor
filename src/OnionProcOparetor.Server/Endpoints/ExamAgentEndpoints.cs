using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Exam;
using OnionProcOparetor.Server.Models;
using OnionProcOparetor.Server.Services;
using static OnionProcOparetor.Server.Endpoints.ExamEndpointHelpers;

namespace OnionProcOparetor.Server.Endpoints;

record ExamIdentifyRequest(int RoundId, string? Mode, string? FullName, string? School, string? SeatNo, string? Identifier = null, string? Password = null);
record ExamAnswerRequest(List<int>? Selected, string? Text, bool? BoolValue, long? ClientSeq);
record ExamPositionRequest(int Index);
record ExamAgentEventRequest(int RoundId, string? Type, string? Detail);

/// <summary>
/// ฝั่งเครื่องนักเรียน (Agent / Exam Shell) ของโมดูล Exam (M1-1, 2026-11-10) - /api/exam/agent/...
///
/// ยืนยันตัวด้วย header X-Agent-Guid / X-Agent-Secret เหมือน endpoint ฝั่ง Agent อื่น (AgentAuthenticator)
/// และต้องระบุเครื่องได้เสมอ (ไม่ผ่านแบบ "agent เก่าไม่ส่ง header") · attempt ใช้ได้เฉพาะเครื่องเจ้าของ attempt
/// ไม่ส่งเฉลยไปทุกกรณี · เวลาเป็น UTC · เวลาตัดสินที่ Server (Shell/Agent นับถอยหลังเองด้วยนาฬิกาตัวเองจาก endsAtUtc)
///
/// สัญญา (ลำดับที่ Shell ใช้):
///   poll.exam (ใน /api/poll)            รอบที่เครื่องนี้ต้องอยู่ - ดู ExamPoll
///   GET  /api/exam/agent/current        ข้อมูลเดียวกับ poll.exam (หรือ { exam: null })
///   POST /api/exam/agent/identify       ระบุตัว -> สร้าง/ต่อ attempt (resume ได้หลังรีบูต)
///   GET  /api/exam/agent/attempts/{id}/questions
///   PUT  /api/exam/agent/attempts/{id}/answers/{questionId}   บันทึกทีละข้อ (idempotent)
///   POST /api/exam/agent/attempts/{id}/position               บันทึกตำแหน่ง (ใช้กับโหมดห้ามย้อน)
///   POST /api/exam/agent/attempts/{id}/submit
///   GET  /api/exam/agent/attempts/{id}/result
///   POST /api/exam/agent/events         รายงานเหตุการณ์
///   GET  /api/exam/agent/assets/{name}  รูปประกอบโจทย์
/// </summary>
public static class ExamAgentEndpoints
{
    public static WebApplication MapExamAgentEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/exam/agent");

        // P2-E7: probe เวลา Server สำหรับนาฬิกานับถอยหลังที่ต้องตรงกันทุกเครื่อง (NTP-style: Shell วัด RTT เอง)
        // ไม่แตะ DB/ไม่ยืนยันตัว เพื่อให้ RTT สั้นและสมมาตรที่สุด · stamp เวลาทันทีก่อนเขียน body (ไม่ผ่าน serializer)
        g.MapGet("/time", (HttpContext ctx) =>
        {
            ctx.Response.ContentType = "application/json";
            return ctx.Response.WriteAsync("{\"serverNowUtc\":\"" + DateTime.UtcNow.ToString("O") + "\"}");
        });

        g.MapGet("/current", async (HttpRequest request, CoreDbContext core, ExamDbContext db, WebsiteDbContext webDb,
            ModuleService modules, AgentAuthenticator auth, IActivityLogService log) =>
        {
            var (client, fail) = await AuthAsync(request, core, auth, log, "GET /api/exam/agent/current");
            if (fail is not null) return fail;
            var enabled = await modules.GetEnabledKeysAsync();
            var exam = await ExamPoll.BuildAsync(db, webDb, client!.ClientGuid, enabled.Contains("website"), enabled.Contains("signin"));
            return Results.Ok(new { exam });
        });

        // ---------------------------------------------------------------- ระบุตัว
        g.MapPost("/identify", async (ExamIdentifyRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db,
            SignInDbContext signInDb, ModuleService modules, AgentAuthenticator auth, IActivityLogService log, ExamNotifier notifier) =>
        {
            var (client, fail) = await AuthAsync(request, core, auth, log, "POST /api/exam/agent/identify");
            if (fail is not null) return fail;

            var active = await ExamLogic.FindActiveRoundForClientAsync(db, client!.ClientGuid);
            if (active is null || active.Value.Round.Id != req.RoundId)
                return Conflict("not_in_round", "เครื่องนี้ไม่ได้อยู่ในรอบสอบนี้");
            var (round, extra) = active.Value;
            var set = await db.ExamSets.AsNoTracking().FirstAsync(s => s.Id == round.SetId);

            // ---- P2-E3 "ถามรหัสทุกครั้ง": ตรวจรหัส/ข้อมูลที่กรอกก่อนเสมอ แม้มี attempt ของรอบนี้หรือ StudentSession เปิดอยู่
            // (เผื่อล็อกอินค้างไว้แต่สอบคนละห้อง) · ผ่านแล้วถึงจะต่อ attempt เดิมได้ ----
            Student? verified = null;
            if (set.IdentityMode == ExamIdentityMode.RequireLogin)
            {
                if (!await modules.IsEnabledAsync("signin")) return Conflict("signin_disabled", "โมดูล Sign-in ปิดอยู่ ใช้ชุดสอบแบบบังคับล็อกอินไม่ได้");
                if (string.IsNullOrWhiteSpace(req.Identifier) || string.IsNullOrEmpty(req.Password))
                    return Results.Json(new { error = "login_required", message = "ต้องกรอกรหัสนักเรียน/เมลและรหัสผ่านก่อนเข้าสอบ" }, statusCode: 401);
                var identifier = req.Identifier.Trim();
                verified = identifier.Contains('@')
                    ? await signInDb.Students.FirstOrDefaultAsync(s => s.SchoolEmail != null && s.SchoolEmail.ToLower() == identifier.ToLower())
                    : await signInDb.Students.FirstOrDefaultAsync(s => s.StudentCode == identifier);
                if (verified is not null && !verified.IsDisabled && !verified.IsLocked
                    && !PasswordHasher.VerifyPassword(req.Password, verified.PasswordSalt, verified.PasswordHash))
                {
                    // รหัสผิดนับเข้ากติกาล็อกบัญชีเหมือน /api/students/login (กันเดารหัสผ่านผ่านทางนี้)
                    var siSettings = await SignInSettingsEndpoints.GetOrCreateSignInSettingsAsync(signInDb);
                    verified.FailedLoginCount++;
                    if (verified.FailedLoginCount >= siSettings.LockoutFailedAttempts) verified.IsLocked = true;
                    await signInDb.SaveChangesAsync();
                    verified = null;
                }
                if (verified is null || verified.IsDisabled || verified.IsLocked)
                    return Results.Json(new { error = "invalid_credentials", message = "รหัสนักเรียนหรือรหัสผ่านไม่ถูกต้อง" }, statusCode: 401);
            }

            // ---- ต่อ attempt เดิมของเครื่องนี้ (รีบูต/Shell เปิดใหม่) ----
            var existing = await db.ExamAttempts.FirstOrDefaultAsync(a => a.RoundId == round.Id && a.ClientGuid == client.ClientGuid);
            if (existing is not null)
            {
                if (set.IdentityMode == ExamIdentityMode.RequireLogin && existing.StudentId is not null && existing.StudentId != verified!.Id)
                    return Conflict("machine_taken", "เครื่องนี้มีผู้สอบคนอื่นในรอบนี้แล้ว (ให้ครูเอาเครื่องออกหรือย้ายผู้สอบ)");
                if (set.IdentityMode == ExamIdentityMode.GuestWithInfo)
                {
                    var n = req.FullName?.Trim(); var sc = req.School?.Trim(); var st = req.SeatNo?.Trim();
                    if (string.IsNullOrEmpty(n) || string.IsNullOrEmpty(sc) || string.IsNullOrEmpty(st))
                        return Bad("info_required", "ต้องกรอกชื่อ โรงเรียน และเลขที่นั่งสอบ");
                    if (existing.IdentityKind == AttemptIdentityKind.GuestInfo
                        && !(string.Equals(existing.DisplayName, n, StringComparison.OrdinalIgnoreCase)
                             && string.Equals(existing.SchoolName, sc, StringComparison.OrdinalIgnoreCase)
                             && string.Equals(existing.SeatNo, st, StringComparison.OrdinalIgnoreCase)))
                        return Conflict("machine_taken", "เครื่องนี้มีผู้สอบคนอื่นในรอบนี้แล้ว (ให้ครูเอาเครื่องออกหรือย้ายผู้สอบ)");
                }
                if (existing.State == AttemptState.InProgress)
                {
                    ExamLogic.AddEvent(db, round.Id, ExamEventTypes.Resumed, $"{existing.DisplayName} กลับมาทำต่อ", existing.Id, client.ClientGuid, client.MachineName);
                    await db.SaveChangesAsync();
                    await notifier.LiveChangedAsync(round.Id, "resumed");
                }
                return Results.Ok(await IdentifyResponseAsync(db, round, set, existing, extra, resumed: true));
            }

            // ---- ผู้สอบใหม่ ----
            var mode = set.IdentityMode;
            var attempt = new ExamAttempt
            {
                RoundId = round.Id,
                ClientGuid = client.ClientGuid,
                MachineName = client.MachineName
            };

            switch (mode)
            {
                case ExamIdentityMode.RequireLogin:
                {
                    var student = verified!;   // ตรวจรหัสผ่านผ่านแล้วด้านบน (ไม่ใช้ StudentSession ที่อาจค้างอยู่)

                    var dup = await db.ExamAttempts.AsNoTracking().FirstOrDefaultAsync(a => a.RoundId == round.Id && a.StudentId == student.Id);
                    if (dup is not null)
                        return Conflict("student_already_attempted", $"{student.FullName} มีการสอบในรอบนี้แล้วที่เครื่อง {dup.MachineName}");

                    attempt.IdentityKind = AttemptIdentityKind.Student;
                    attempt.StudentId = student.Id;
                    attempt.StudentCode = student.StudentCode;
                    attempt.DisplayName = student.FullName;
                    break;
                }
                case ExamIdentityMode.GuestWithInfo:
                {
                    var name = req.FullName?.Trim();
                    var school = req.School?.Trim();
                    var seat = req.SeatNo?.Trim();
                    if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(school) || string.IsNullOrEmpty(seat))
                        return Bad("info_required", "ต้องกรอกชื่อ โรงเรียน และเลขที่นั่งสอบ");
                    if (name.Length > 100 || school.Length > 100 || seat.Length > 30) return Bad("invalid", "ข้อความยาวเกินไป");
                    attempt.IdentityKind = AttemptIdentityKind.GuestInfo;
                    attempt.DisplayName = name;
                    attempt.SchoolName = school;
                    attempt.SeatNo = seat;
                    break;
                }
                default:
                    attempt.IdentityKind = AttemptIdentityKind.Anonymous;
                    attempt.DisplayName = $"ผู้สอบ {client.MachineName}";
                    break;
            }

            // ประกอบข้อสอบของคนนี้ (สุ่ม/สลับ) แล้วเก็บไว้ - ดึงซ้ำ/รีบูตได้ลำดับเดิม
            var sources = await db.ExamSetSources.AsNoTracking().Where(s => s.SetId == set.Id).ToListAsync();
            var bankIds = sources.Select(s => s.BankId).Distinct().ToList();
            var pool = await db.Questions.AsNoTracking().Where(q => bankIds.Contains(q.BankId)).ToListAsync();
            var plan = ExamLogic.BuildPlan(set, sources, pool, Random.Shared);
            if (plan.QuestionOrder.Count == 0) return Conflict("empty_exam", "ชุดสอบนี้ไม่มีโจทย์");
            attempt.QuestionOrder = plan.QuestionOrder;
            attempt.OptionOrder = plan.OptionOrder;
            attempt.MaxScore = plan.QuestionOrder.Sum(id => pool.First(q => q.Id == id).Points);

            db.ExamAttempts.Add(attempt);
            ExamLogic.AddEvent(db, round.Id, ExamEventTypes.Identified, $"{attempt.DisplayName} ระบุตัวที่ {client.MachineName}", null, client.ClientGuid, client.MachineName);
            try
            {
                await db.SaveChangesAsync();
            }
            catch (DbUpdateException)
            {
                // identify ซ้อนกัน (Shell กดซ้ำ) - อีกคำขอสร้างไปแล้ว ใช้ของนั้น
                db.ChangeTracker.Clear();
                var race = await db.ExamAttempts.FirstOrDefaultAsync(a => a.RoundId == round.Id && a.ClientGuid == client.ClientGuid);
                if (race is null) throw;
                return Results.Ok(await IdentifyResponseAsync(db, round, set, race, extra, resumed: true));
            }
            // อ้างอิง attempt ในเหตุการณ์ที่เพิ่งสร้าง
            var ev = await db.ExamEvents.OrderByDescending(e => e.Id).FirstAsync(e => e.RoundId == round.Id && e.Type == ExamEventTypes.Identified && e.ClientGuid == client.ClientGuid);
            ev.AttemptId = attempt.Id;
            await db.SaveChangesAsync();
            await notifier.LiveChangedAsync(round.Id, "identified");
            return Results.Ok(await IdentifyResponseAsync(db, round, set, attempt, extra, resumed: false));
        });

        // ---------------------------------------------------------------- ดึงโจทย์ (ไม่มีเฉลย)
        g.MapGet("/attempts/{attemptId:int}/questions", async (int attemptId, HttpRequest request, CoreDbContext core, ExamDbContext db,
            AgentAuthenticator auth, IActivityLogService log, ExamNotifier notifier) =>
        {
            var ctx = await LoadAttemptAsync(attemptId, request, core, db, auth, log, "GET questions");
            if (ctx.Fail is not null) return ctx.Fail;
            var (attempt, round, set, extra) = (ctx.Attempt!, ctx.Round!, ctx.Set!, ctx.Extra);

            var gate = await CheckOpenAsync(db, attempt, round, extra, notifier);
            if (gate is not null) return gate;

            if (attempt.StartedAt is null)
            {
                attempt.StartedAt = DateTime.UtcNow;
                await db.SaveChangesAsync();
            }

            var qids = attempt.QuestionOrder;
            var questions = await db.Questions.AsNoTracking().Where(q => qids.Contains(q.Id)).ToDictionaryAsync(q => q.Id);
            var answers = await db.ExamAnswers.AsNoTracking().Where(a => a.AttemptId == attemptId).ToDictionaryAsync(a => a.QuestionId);

            return Results.Ok(new
            {
                attemptId,
                roundId = round.Id,
                state = attempt.State.ToString(),
                endsAtUtc = ExamLogic.EffectiveEnd(round, extra),
                serverNowUtc = DateTime.UtcNow,
                noBacktrack = set.NoBacktrack,
                currentIndex = attempt.CurrentIndex,
                questions = qids.Where(questions.ContainsKey).Select((qid, i) =>
                {
                    var q = questions[qid];
                    var order = attempt.OptionOrder.GetValueOrDefault(qid) ?? q.Options.Select(o => o.Id).ToList();
                    var byId = q.Options.ToDictionary(o => o.Id);
                    answers.TryGetValue(qid, out var a);
                    return new
                    {
                        index = i,
                        id = q.Id,
                        type = q.Type.ToString(),
                        text = q.Text,
                        imageUrl = ImageUrl(q.Image),
                        points = q.Points,
                        multiSelect = q.MultiSelect,
                        options = q.Type == QuestionType.Choice
                            ? order.Where(byId.ContainsKey).Select(oid => new { id = oid, text = byId[oid].Text, imageUrl = ImageUrl(byId[oid].Image) }).ToList<object>()
                            : new List<object>(),
                        answer = a is null ? null : new { selected = a.Selected, text = a.Text, boolValue = a.BoolValue, updatedAt = a.UpdatedAt }
                    };
                })
            });
        });

        // ---------------------------------------------------------------- บันทึกคำตอบทีละข้อ
        g.MapPut("/attempts/{attemptId:int}/answers/{questionId:int}", async (int attemptId, int questionId, ExamAnswerRequest req,
            HttpRequest request, CoreDbContext core, ExamDbContext db, AgentAuthenticator auth, IActivityLogService log, ExamNotifier notifier) =>
        {
            var ctx = await LoadAttemptAsync(attemptId, request, core, db, auth, log, "PUT answer");
            if (ctx.Fail is not null) return ctx.Fail;
            var (attempt, round, set, extra) = (ctx.Attempt!, ctx.Round!, ctx.Set!, ctx.Extra);

            var gate = await CheckOpenAsync(db, attempt, round, extra, notifier);
            if (gate is not null) return gate;

            var index = attempt.QuestionOrder.IndexOf(questionId);
            if (index < 0) return NotFound("ข้อนี้ไม่ได้อยู่ในชุดของผู้สอบ");
            if (set.NoBacktrack && index < attempt.CurrentIndex)
                return Conflict("backtrack_forbidden", "ชุดสอบนี้ห้ามย้อนกลับไปแก้ข้อก่อนหน้า");

            var q = await db.Questions.AsNoTracking().FirstAsync(x => x.Id == questionId);
            var selected = (req.Selected ?? new()).Distinct().ToList();
            var text = req.Text;
            switch (q.Type)
            {
                case QuestionType.Choice:
                    if (selected.Any(s => q.Options.All(o => o.Id != s))) return Bad("invalid_answer", "ตัวเลือกไม่ถูกต้อง");
                    if (!q.MultiSelect && selected.Count > 1) return Bad("invalid_answer", "ข้อนี้เลือกได้ตัวเดียว");
                    text = null;
                    break;
                case QuestionType.TrueFalse:
                    selected = new(); text = null;
                    break;
                case QuestionType.ShortAnswer:
                case QuestionType.Essay:
                    selected = new();
                    if (text is { Length: > 8000 }) return Bad("invalid_answer", "คำตอบยาวเกินไป");
                    break;
            }

            var answer = await db.ExamAnswers.FirstOrDefaultAsync(a => a.AttemptId == attemptId && a.QuestionId == questionId);
            if (answer is not null && req.ClientSeq is { } seq && seq > 0 && seq < answer.ClientSeq)
                return Results.Ok(new { saved = false, ignored = true, reason = "stale", updatedAt = answer.UpdatedAt });

            if (answer is null)
            {
                answer = new ExamAnswer { AttemptId = attemptId, QuestionId = questionId };
                db.ExamAnswers.Add(answer);
            }
            answer.Selected = selected;
            answer.Text = text;
            answer.BoolValue = q.Type == QuestionType.TrueFalse ? req.BoolValue : null;
            answer.ClientSeq = Math.Max(answer.ClientSeq, req.ClientSeq ?? 0);
            answer.UpdatedAt = DateTime.UtcNow;
            if (attempt.StartedAt is null) attempt.StartedAt = answer.UpdatedAt;
            if (index > attempt.CurrentIndex) attempt.CurrentIndex = index;
            await db.SaveChangesAsync();
            await notifier.LiveChangedAsync(round.Id, "progress");
            return Results.Ok(new { saved = true, updatedAt = answer.UpdatedAt, currentIndex = attempt.CurrentIndex });
        });

        g.MapPost("/attempts/{attemptId:int}/position", async (int attemptId, ExamPositionRequest req, HttpRequest request, CoreDbContext core,
            ExamDbContext db, AgentAuthenticator auth, IActivityLogService log, ExamNotifier notifier) =>
        {
            var ctx = await LoadAttemptAsync(attemptId, request, core, db, auth, log, "POST position");
            if (ctx.Fail is not null) return ctx.Fail;
            var (attempt, round, set, extra) = (ctx.Attempt!, ctx.Round!, ctx.Set!, ctx.Extra);
            var gate = await CheckOpenAsync(db, attempt, round, extra, notifier);
            if (gate is not null) return gate;

            if (req.Index < 0 || req.Index >= attempt.QuestionOrder.Count) return Bad("invalid", "ตำแหน่งข้อไม่ถูกต้อง");
            if (set.NoBacktrack && req.Index < attempt.CurrentIndex)
                return Conflict("backtrack_forbidden", "ชุดสอบนี้ห้ามย้อนกลับไปข้อก่อนหน้า");
            if (req.Index > attempt.CurrentIndex)
            {
                attempt.CurrentIndex = req.Index;
                await db.SaveChangesAsync();
            }
            return Results.Ok(new { currentIndex = attempt.CurrentIndex });
        });

        // ---------------------------------------------------------------- ส่งข้อสอบ
        g.MapPost("/attempts/{attemptId:int}/submit", async (int attemptId, HttpRequest request, CoreDbContext core, ExamDbContext db,
            AgentAuthenticator auth, IActivityLogService log, ExamNotifier notifier) =>
        {
            var ctx = await LoadAttemptAsync(attemptId, request, core, db, auth, log, "POST submit");
            if (ctx.Fail is not null) return ctx.Fail;
            var (attempt, round, set) = (ctx.Attempt!, ctx.Round!, ctx.Set!);

            if (attempt.State == AttemptState.InProgress)
            {
                await ExamLogic.FinalizeAttemptAsync(db, attempt, AttemptState.Submitted);
                ExamLogic.AddEvent(db, round.Id, ExamEventTypes.Submitted, $"{attempt.DisplayName} ส่งข้อสอบ", attempt.Id, attempt.ClientGuid, attempt.MachineName);
                await db.SaveChangesAsync();
                await notifier.LiveChangedAsync(round.Id, "submitted");
            }
            return Results.Ok(ResultView(attempt, round, set));
        });

        g.MapGet("/attempts/{attemptId:int}/result", async (int attemptId, HttpRequest request, CoreDbContext core, ExamDbContext db,
            AgentAuthenticator auth, IActivityLogService log) =>
        {
            var ctx = await LoadAttemptAsync(attemptId, request, core, db, auth, log, "GET result");
            if (ctx.Fail is not null) return ctx.Fail;
            return Results.Ok(ResultView(ctx.Attempt!, ctx.Round!, ctx.Set!));
        });

        // ---------------------------------------------------------------- เหตุการณ์ + รูป
        g.MapPost("/events", async (ExamAgentEventRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db,
            AgentAuthenticator auth, IActivityLogService log, ExamNotifier notifier) =>
        {
            var (client, fail) = await AuthAsync(request, core, auth, log, "POST /api/exam/agent/events");
            if (fail is not null) return fail;
            if (string.IsNullOrWhiteSpace(req.Type) || !ExamEventTypes.AgentReportable.Contains(req.Type))
                return Bad("invalid_event", "ชนิดเหตุการณ์ไม่รองรับ");

            var active = await ExamLogic.FindActiveRoundForClientAsync(db, client!.ClientGuid);
            if (active is null || active.Value.Round.Id != req.RoundId)
                return Results.Ok(new { recorded = false, reason = "not_in_round" });

            var attemptId = await db.ExamAttempts.Where(a => a.RoundId == req.RoundId && a.ClientGuid == client.ClientGuid)
                .Select(a => (int?)a.Id).FirstOrDefaultAsync();
            var type = ExamEventTypes.AgentReportable.First(t => t.Equals(req.Type, StringComparison.OrdinalIgnoreCase));
            var detail = req.Detail is { Length: > 500 } ? req.Detail[..500] : req.Detail;
            ExamLogic.AddEvent(db, req.RoundId, type, detail, attemptId, client.ClientGuid, client.MachineName);
            await db.SaveChangesAsync();
            await notifier.LiveChangedAsync(req.RoundId, "event");
            return Results.Ok(new { recorded = true });
        });

        // P2-E3: โลโก้ของชุดสอบในรอบที่เครื่องนี้อยู่ (poll.exam.showLogo = true ถึงจะมี) - Shell ดึงตอนเข้าจอ/เมื่อ logoStamp เปลี่ยน
        g.MapGet("/logo", async (HttpRequest request, CoreDbContext core, ExamDbContext db, AgentAuthenticator auth, IActivityLogService log) =>
        {
            var (client, fail) = await AuthAsync(request, core, auth, log, "GET /api/exam/agent/logo");
            if (fail is not null) return fail;
            var active = await ExamLogic.FindActiveRoundForClientAsync(db, client!.ClientGuid);
            if (active is null) return NotFound("เครื่องนี้ไม่ได้อยู่ในรอบสอบ");
            var set = await db.ExamSets.AsNoTracking().FirstOrDefaultAsync(s => s.Id == active.Value.Round.SetId);
            if (set is null || !set.ShowLogo || set.LogoData is not { Length: > 0 } d) return NotFound("ชุดสอบนี้ไม่แสดงโลโก้");
            return Results.File(d, set.LogoContentType ?? "image/png");
        });

        g.MapGet("/assets/{name}", async (string name, HttpRequest request, CoreDbContext core, AgentAuthenticator auth,
            IActivityLogService log, ExamAssetStore assets) =>
        {
            var (client, fail) = await AuthAsync(request, core, auth, log, "GET /api/exam/agent/assets");
            if (fail is not null) return fail;
            var path = assets.Resolve(name);
            return path is null ? NotFound("ไม่พบรูป") : Results.File(path, ExamAssetStore.ContentTypeOf(name));
        });

        return app;
    }

    // ================================================================= helpers

    private static string? ImageUrl(string? name) => name is null ? null : $"/api/exam/agent/assets/{name}";

    private static async Task<(ClientMachine? Client, IResult? Fail)> AuthAsync(HttpRequest request, CoreDbContext core,
        AgentAuthenticator auth, IActivityLogService log, string endpoint)
    {
        var (allowed, client) = await auth.AuthorizeByHeadersAsync(request, core, log, endpoint);
        // endpoint สอบต้องรู้ว่าเครื่องไหนเสมอ - agent เก่าที่ไม่ส่ง header (client = null) ใช้ไม่ได้
        if (!allowed || client is null) return (null, Results.Unauthorized());
        return (client, null);
    }

    private sealed record AttemptContext(ExamAttempt? Attempt, ExamRound? Round, ExamSet? Set, int Extra, IResult? Fail);

    private static async Task<AttemptContext> LoadAttemptAsync(int attemptId, HttpRequest request, CoreDbContext core, ExamDbContext db,
        AgentAuthenticator auth, IActivityLogService log, string endpoint)
    {
        var (client, fail) = await AuthAsync(request, core, auth, log, endpoint);
        if (fail is not null) return new(null, null, null, 0, fail);
        var attempt = await db.ExamAttempts.FirstOrDefaultAsync(a => a.Id == attemptId);
        if (attempt is null || attempt.ClientGuid != client!.ClientGuid)
            return new(null, null, null, 0, NotFound("ไม่พบการสอบนี้บนเครื่องนี้"));
        var round = await db.ExamRounds.FirstAsync(r => r.Id == attempt.RoundId);
        var set = await db.ExamSets.AsNoTracking().FirstAsync(s => s.Id == round.SetId);
        var extra = (await db.ExamRoundClients.AsNoTracking().FirstOrDefaultAsync(c => c.RoundId == round.Id && c.ClientGuid == attempt.ClientGuid))?.ExtraMinutes ?? 0;
        return new(attempt, round, set, extra, null);
    }

    /// <summary>
    /// ด่านก่อนอ่าน/เขียนข้อสอบ: attempt ต้องกำลังทำอยู่ + รอบต้อง Running + ยังไม่หมดเวลา (ผ่อนผัน 10 วินาที)
    /// หมดเวลาแล้ว = ส่งให้อัตโนมัติ (TimedOut) แล้วตอบ time_up
    /// </summary>
    private static async Task<IResult?> CheckOpenAsync(ExamDbContext db, ExamAttempt attempt, ExamRound round, int extra, ExamNotifier notifier)
    {
        if (attempt.State != AttemptState.InProgress)
            return Results.Json(new { error = "attempt_finished", message = "ส่งข้อสอบไปแล้ว", state = attempt.State.ToString() }, statusCode: 409);
        if (round.State == ExamRoundState.Ended)
            return Results.Json(new { error = "round_ended", message = "รอบสอบจบแล้ว", state = attempt.State.ToString() }, statusCode: 409);
        if (round.State == ExamRoundState.Lobby)
            return Results.Json(new { error = "round_not_started", message = "ยังไม่เริ่มสอบ", state = "Lobby" }, statusCode: 409);

        var end = ExamLogic.EffectiveEnd(round, extra)!.Value;
        if (DateTime.UtcNow > end + ExamLogic.SubmitGrace)
        {
            await ExamLogic.FinalizeAttemptAsync(db, attempt, AttemptState.TimedOut);
            ExamLogic.AddEvent(db, round.Id, ExamEventTypes.TimedOut, "หมดเวลา ระบบส่งให้", attempt.Id, attempt.ClientGuid, attempt.MachineName);
            await db.SaveChangesAsync();
            await notifier.LiveChangedAsync(round.Id, "timeup");
            return Results.Json(new { error = "time_up", message = "หมดเวลาสอบ", state = AttemptState.TimedOut.ToString() }, statusCode: 409);
        }
        return null;
    }

    private static object ResultView(ExamAttempt a, ExamRound round, ExamSet set)
    {
        var visible = ExamLogic.CanStudentSeeScore(set, round, a);
        return new
        {
            attemptId = a.Id,
            state = a.State.ToString(),
            submittedAt = a.SubmittedAt,
            scoreVisible = visible,
            score = visible ? (double?)a.TotalScore : null,
            max = visible ? (double?)a.MaxScore : null,
            // คะแนนอัตนัยยังไม่ครบ -> ตัวเลขที่เห็นเป็นคะแนนเฉพาะส่วนที่ตรวจแล้ว
            pendingManualGrading = visible && a.NeedsManualGrading
        };
    }

    private static async Task<int?> CurrentStudentIdAsync(SignInDbContext signInDb, ModuleService modules, string clientGuid)
    {
        if (!await modules.IsEnabledAsync("signin")) return null;
        var s = await signInDb.StudentSessions.AsNoTracking().FirstOrDefaultAsync(x => x.EndedAt == null && x.ClientGuid == clientGuid);
        return s?.StudentId;
    }

    private static Task<object> IdentifyResponseAsync(ExamDbContext db, ExamRound round, ExamSet set, ExamAttempt a, int extra, bool resumed)
    {
        object body = new
        {
            attemptId = a.Id,
            resumed,
            state = a.State.ToString(),
            identity = new { kind = a.IdentityKind.ToString(), a.DisplayName, a.StudentCode, school = a.SchoolName, seatNo = a.SeatNo },
            round = new
            {
                id = round.Id,
                title = round.Title,
                state = round.State.ToString(),
                endsAtUtc = ExamLogic.EffectiveEnd(round, extra),
                serverNowUtc = DateTime.UtcNow
            },
            noBacktrack = set.NoBacktrack,
            questionCount = a.QuestionOrder.Count,
            currentIndex = a.CurrentIndex
        };
        return Task.FromResult(body);
    }
}
