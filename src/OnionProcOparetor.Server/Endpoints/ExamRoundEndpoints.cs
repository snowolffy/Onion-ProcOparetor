using System.Text;
using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Exam;
using OnionProcOparetor.Server.Models;
using OnionProcOparetor.Server.Services;
using static OnionProcOparetor.Server.Endpoints.ExamEndpointHelpers;

namespace OnionProcOparetor.Server.Endpoints;

record ExamRoundCreateRequest(int SetId, string? Title, bool? TargetAll, List<string>? ClientGuids,
    List<string>? ProctorUsernames, int? DurationMinutes, int? AutoEndGraceMinutes, bool? LockdownDryRun = null);
record ExamRoundUpdateRequest(string? Title, bool? TargetAll, List<string>? ClientGuids,
    List<string>? ProctorUsernames, int? DurationMinutes, int? AutoEndGraceMinutes);
record ExamExtendRequest(int Minutes, string? ClientGuid);
record ExamMoveRequest(string FromClientGuid, string ToClientGuid);
record ExamClientRequest(string ClientGuid);
record ExamGradeRequest(double? Points, string? Comment);

/// <summary>
/// ฝั่งครู/ผู้คุมสอบ: รอบสอบ (เปิด/เริ่ม/ต่อเวลา/ย้ายเครื่อง/จบ), หน้าคุมสอบสด, ตรวจอัตนัย, ประกาศคะแนน, ส่งออก CSV
/// (M1-1, 2026-11-10)
///
/// - /api/exam/rounds/... อยู่ใต้ประตูโมดูล (โมดูลปิด = module_disabled)
/// - /api/exam-control/... (จบรอบ, เอาเครื่องออก) อยู่นอก prefix ของโมดูลโดยตั้งใจ: คำสั่งหยุด/จบต้องผ่านเสมอแม้โมดูลปิด
/// - Proctor เห็น/ทำได้เฉพาะรอบตาม ProctorScope (ExamLogic.CanViewRound) และเฉพาะ path ใน RolePolicy
/// - เวลาทั้งหมดเป็น UTC
/// </summary>
public static class ExamRoundEndpoints
{
    public static WebApplication MapExamRoundEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/exam");

        // ---------------------------------------------------------- รายการ / รายละเอียด
        g.MapGet("/rounds", async (string? state, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core, allowProctor: true);
            if (fail is not null) return fail;

            var q = db.ExamRounds.AsNoTracking().AsQueryable();
            if (Enum.TryParse<ExamRoundState>(state, true, out var st)) q = q.Where(r => r.State == st);
            var rounds = await q.OrderByDescending(r => r.Id).Take(500).ToListAsync();
            var sets = await db.ExamSets.AsNoTracking().ToDictionaryAsync(s => s.Id);
            var visible = rounds.Where(r => ExamLogic.CanViewRound(admin!, r, sets.GetValueOrDefault(r.SetId))).ToList();
            var ids = visible.Select(r => r.Id).ToList();
            var attemptCounts = await db.ExamAttempts.Where(a => ids.Contains(a.RoundId))
                .GroupBy(a => a.RoundId).Select(x => new { x.Key, N = x.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
            return Results.Ok(visible.Select(r => ToRoundView(r, sets.GetValueOrDefault(r.SetId), attemptCounts.GetValueOrDefault(r.Id))));
        });

        g.MapGet("/rounds/{id:int}", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: true);
            if (fail is not null) return fail;
            var rows = await db.ExamRoundClients.AsNoTracking().Where(c => c.RoundId == id).ToListAsync();
            var attempts = await db.ExamAttempts.CountAsync(a => a.RoundId == id);
            return Results.Ok(new
            {
                round = ToRoundView(round!, set, attempts),
                clients = rows.Select(c => new { c.ClientGuid, c.ExtraMinutes, c.Removed })
            });
        });

        // ---------------------------------------------------------- สร้าง / แก้ / ลบ (Lobby)
        g.MapPost("/rounds", async (ExamRoundCreateRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db, ModuleService modules) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var set = await db.ExamSets.FindAsync(req.SetId);
            if (set is null) return NotFound("ไม่พบชุดสอบ");
            if (!ExamLogic.CanAccessSet(admin!, set)) return Forbid();
            if (set.IdentityMode == ExamIdentityMode.RequireLogin && !await modules.IsEnabledAsync("signin"))
                return Conflict("signin_required", "ชุดสอบนี้บังคับล็อกอิน แต่โมดูล Sign-in ปิดอยู่");
            if (!await HasAnySourceAsync(db, set.Id)) return Bad("empty_set", "ชุดสอบนี้ยังไม่มีโจทย์");

            var duration = req.DurationMinutes ?? set.DurationMinutes;
            if (duration < 1 || duration > 600) return Bad("invalid", "เวลาสอบต้องอยู่ระหว่าง 1-600 นาที");
            if (req.AutoEndGraceMinutes is < 0 or > 600) return Bad("invalid", "autoEndGraceMinutes ต้องอยู่ระหว่าง 0-600");

            var targetAll = req.TargetAll ?? true;
            var guids = (req.ClientGuids ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
            if (!targetAll && guids.Count == 0) return Bad("invalid", "ต้องเลือกอย่างน้อย 1 เครื่อง (หรือเลือกทุกเครื่อง)");
            var busy = await CheckClientsFreeAsync(db, core, targetAll, guids, exceptRoundId: null);
            if (busy is not null) return busy;

            var proctors = await ValidateProctorsAsync(core, req.ProctorUsernames);
            if (proctors.Error is not null) return Bad("unknown_user", proctors.Error);

            var round = new ExamRound
            {
                SetId = set.Id,
                Title = string.IsNullOrWhiteSpace(req.Title) ? set.Title : req.Title.Trim(),
                TargetAll = targetAll,
                ProctorUsernames = proctors.Names,
                DurationMinutes = duration,
                AutoEndGraceMinutes = req.AutoEndGraceMinutes,
                LockdownDryRun = req.LockdownDryRun ?? false,
                CreatedBy = admin!.Username
            };
            db.ExamRounds.Add(round);
            await db.SaveChangesAsync();
            if (!targetAll)
            {
                db.ExamRoundClients.AddRange(guids.Select(gd => new ExamRoundClient { RoundId = round.Id, ClientGuid = gd }));
                await db.SaveChangesAsync();
            }
            return Results.Ok(new { round = ToRoundView(round, set, 0) });
        });

        g.MapPut("/rounds/{id:int}", async (int id, ExamRoundUpdateRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db, ExamNotifier notifier) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: false);
            if (fail is not null) return fail;
            if (round!.State == ExamRoundState.Ended) return Conflict("round_ended", "รอบนี้จบแล้ว");

            if (req.ProctorUsernames is not null)
            {
                var p = await ValidateProctorsAsync(core, req.ProctorUsernames);
                if (p.Error is not null) return Bad("unknown_user", p.Error);
                round.ProctorUsernames = p.Names;
            }
            if (req.AutoEndGraceMinutes is not null)
            {
                if (req.AutoEndGraceMinutes is < 0 or > 600) return Bad("invalid", "autoEndGraceMinutes ต้องอยู่ระหว่าง 0-600");
                round.AutoEndGraceMinutes = req.AutoEndGraceMinutes;
            }
            if (!string.IsNullOrWhiteSpace(req.Title)) round.Title = req.Title.Trim();

            // เป้าหมาย/เวลา แก้ได้เฉพาะตอนยังรอเริ่ม (Lobby) - ระหว่างสอบใช้ย้ายเครื่อง/เอาออก/ต่อเวลาแทน
            var wantsTargetChange = req.TargetAll is not null || req.ClientGuids is not null || req.DurationMinutes is not null;
            if (wantsTargetChange)
            {
                if (round.State != ExamRoundState.Lobby) return Conflict("round_running", "เปลี่ยนเป้าหมาย/เวลาได้เฉพาะรอบที่ยังไม่เริ่ม");
                if (req.DurationMinutes is { } d)
                {
                    if (d < 1 || d > 600) return Bad("invalid", "เวลาสอบต้องอยู่ระหว่าง 1-600 นาที");
                    round.DurationMinutes = d;
                }
                if (req.TargetAll is not null || req.ClientGuids is not null)
                {
                    var targetAll = req.TargetAll ?? round.TargetAll;
                    var guids = (req.ClientGuids ?? new()).Where(x => !string.IsNullOrWhiteSpace(x)).Select(x => x.Trim()).Distinct().ToList();
                    if (!targetAll && guids.Count == 0) return Bad("invalid", "ต้องเลือกอย่างน้อย 1 เครื่อง (หรือเลือกทุกเครื่อง)");
                    var busy = await CheckClientsFreeAsync(db, core, targetAll, guids, exceptRoundId: id);
                    if (busy is not null) return busy;
                    round.TargetAll = targetAll;
                    db.ExamRoundClients.RemoveRange(db.ExamRoundClients.Where(c => c.RoundId == id));
                    if (!targetAll)
                        db.ExamRoundClients.AddRange(guids.Select(gd => new ExamRoundClient { RoundId = id, ClientGuid = gd }));
                }
            }
            await db.SaveChangesAsync();
            await notifier.RoundChangedAsync(id, round.State);
            return Results.Ok(new { round = ToRoundView(round, set, await db.ExamAttempts.CountAsync(a => a.RoundId == id)) });
        });

        g.MapDelete("/rounds/{id:int}", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db, ExamNotifier notifier) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: false);
            if (fail is not null) return fail;
            if (round!.State != ExamRoundState.Lobby) return Conflict("round_started", "ลบได้เฉพาะรอบที่ยังไม่เริ่ม (รอบที่เริ่ม/จบแล้วเก็บไว้เป็นผลสอบ)");

            var attemptIds = await db.ExamAttempts.Where(a => a.RoundId == id).Select(a => a.Id).ToListAsync();
            db.ExamAnswers.RemoveRange(db.ExamAnswers.Where(a => attemptIds.Contains(a.AttemptId)));
            db.ExamAttempts.RemoveRange(db.ExamAttempts.Where(a => a.RoundId == id));
            db.ExamRoundClients.RemoveRange(db.ExamRoundClients.Where(c => c.RoundId == id));
            db.ExamEvents.RemoveRange(db.ExamEvents.Where(e => e.RoundId == id));
            db.ExamRounds.Remove(round);
            await db.SaveChangesAsync();
            await notifier.RoundChangedAsync(id, ExamRoundState.Ended);
            return Results.Ok(new { deleted = true });
        });

        // ---------------------------------------------------------- เริ่ม / ต่อเวลา / ย้าย / เครื่อง
        g.MapPost("/rounds/{id:int}/start", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db, ExamNotifier notifier) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: true);
            if (fail is not null) return fail;
            if (round!.State != ExamRoundState.Lobby) return Conflict("round_not_lobby", "รอบนี้เริ่มไปแล้วหรือจบแล้ว");

            var now = DateTime.UtcNow;
            round.State = ExamRoundState.Running;
            round.StartedAt = now;
            round.EndsAt = now.AddMinutes(round.DurationMinutes);
            ExamLogic.AddEvent(db, id, ExamEventTypes.RoundStarted, $"{admin!.Username} เริ่มสอบ ({round.DurationMinutes} นาที)");
            await db.SaveChangesAsync();
            await notifier.RoundChangedAsync(id, round.State);
            return Results.Ok(new { round = ToRoundView(round, set, await db.ExamAttempts.CountAsync(a => a.RoundId == id)) });
        });

        g.MapPost("/rounds/{id:int}/extend", async (int id, ExamExtendRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db, ExamNotifier notifier) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: true);
            if (fail is not null) return fail;
            if (round!.State != ExamRoundState.Running) return Conflict("round_not_running", "ต่อเวลาได้เฉพาะรอบที่กำลังสอบ");
            if (req.Minutes < 1 || req.Minutes > 240) return Bad("invalid", "ต่อเวลาได้ครั้งละ 1-240 นาที");

            var now = DateTime.UtcNow;
            if (string.IsNullOrWhiteSpace(req.ClientGuid))
            {
                round.EndsAt = round.EndsAt!.Value.AddMinutes(req.Minutes);
                ExamLogic.AddEvent(db, id, ExamEventTypes.Extended, $"{admin!.Username} ต่อเวลาทั้งรอบ +{req.Minutes} นาที");
            }
            else
            {
                var guid = req.ClientGuid.Trim();
                var existingRow = await db.ExamRoundClients.FirstOrDefaultAsync(c => c.RoundId == id && c.ClientGuid == guid);
                if (existingRow is null && !round.TargetAll) return Bad("not_in_round", "เครื่องนี้ไม่ได้อยู่ในรอบสอบนี้");
                var row = existingRow ?? await GetOrCreateRowAsync(db, id, guid);
                if (row.Removed) return Conflict("client_removed", "เครื่องนี้ถูกเอาออกจากรอบแล้ว");
                row.ExtraMinutes += req.Minutes;
                var att = await db.ExamAttempts.AsNoTracking().FirstOrDefaultAsync(a => a.RoundId == id && a.ClientGuid == guid);
                ExamLogic.AddEvent(db, id, ExamEventTypes.Extended, $"{admin!.Username} ต่อเวลาเครื่องนี้ +{req.Minutes} นาที", att?.Id, guid, att?.MachineName);
            }
            await db.SaveChangesAsync();

            // ต่อเวลาหลังระบบส่งให้แล้ว (TimedOut) -> เปิดให้ทำต่อ ถ้าเวลาใหม่ยังไม่หมด
            var rows = await db.ExamRoundClients.Where(c => c.RoundId == id).ToListAsync();
            foreach (var a in await db.ExamAttempts.Where(a => a.RoundId == id && a.State == AttemptState.TimedOut).ToListAsync())
            {
                var extra = rows.FirstOrDefault(c => c.ClientGuid == a.ClientGuid)?.ExtraMinutes ?? 0;
                if (now < round.EndsAt!.Value.AddMinutes(extra))
                {
                    a.State = AttemptState.InProgress;
                    a.SubmittedAt = null;
                }
            }
            var maxEnd = round.EndsAt!.Value.AddMinutes(rows.Count == 0 ? 0 : rows.Max(c => c.ExtraMinutes));
            if (now < maxEnd) round.TimeUpProcessedAt = null;

            await db.SaveChangesAsync();
            await notifier.RoundChangedAsync(id, round.State);
            await notifier.LiveChangedAsync(id, "extended");
            return Results.Ok(new { round = ToRoundView(round, set, await db.ExamAttempts.CountAsync(a => a.RoundId == id)) });
        });

        g.MapPost("/rounds/{id:int}/move", async (int id, ExamMoveRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db, ExamNotifier notifier) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: true);
            if (fail is not null) return fail;
            if (round!.State == ExamRoundState.Ended) return Conflict("round_ended", "รอบนี้จบแล้ว");

            var from = req.FromClientGuid?.Trim() ?? "";
            var to = req.ToClientGuid?.Trim() ?? "";
            if (from.Length == 0 || to.Length == 0 || from == to) return Bad("invalid", "ต้องระบุเครื่องต้นทางและปลายทางที่ต่างกัน");

            var attempt = await db.ExamAttempts.FirstOrDefaultAsync(a => a.RoundId == id && a.ClientGuid == from);
            if (attempt is null) return NotFound("เครื่องต้นทางไม่มีผู้สอบในรอบนี้");
            if (attempt.State != AttemptState.InProgress) return Conflict("attempt_finished", "ผู้สอบส่งข้อสอบแล้ว ย้ายไม่ได้");
            if (await db.ExamAttempts.AnyAsync(a => a.RoundId == id && a.ClientGuid == to))
                return Conflict("target_has_attempt", "เครื่องปลายทางมีผู้สอบอยู่แล้ว");

            var target = await core.ClientMachines.AsNoTracking().FirstOrDefaultAsync(m => m.ClientGuid == to);
            if (target is null) return NotFound("ไม่พบเครื่องปลายทาง");
            var busy = await CheckClientsFreeAsync(db, core, false, new List<string> { to }, exceptRoundId: id);
            if (busy is not null) return busy;

            var fromRow = await GetOrCreateRowAsync(db, id, from);
            var toRow = await GetOrCreateRowAsync(db, id, to);
            toRow.Removed = false;
            toRow.ExtraMinutes = fromRow.ExtraMinutes; // เวลาที่ต่อให้ผู้สอบคนนี้ ติดตามไปกับเขา
            fromRow.Removed = true;                    // ปล่อยเครื่องเดิมออกจากรอบ (ครูเพิ่มกลับได้ด้วย add-client)

            var fromName = attempt.MachineName;
            attempt.ClientGuid = to;
            attempt.MachineName = target.MachineName;
            attempt.MoveCount++;
            ExamLogic.AddEvent(db, id, ExamEventTypes.Moved, $"{admin!.Username} ย้ายผู้สอบจาก {fromName} ไป {target.MachineName}", attempt.Id, to, target.MachineName);
            await db.SaveChangesAsync();
            await notifier.LiveChangedAsync(id, "moved");
            return Results.Ok(new { moved = true, attemptId = attempt.Id, toClientGuid = to });
        });

        g.MapPost("/rounds/{id:int}/add-client", async (int id, ExamClientRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db, ExamNotifier notifier) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: true);
            if (fail is not null) return fail;
            if (round!.State == ExamRoundState.Ended) return Conflict("round_ended", "รอบนี้จบแล้ว");
            var guid = req.ClientGuid?.Trim() ?? "";
            if (!await core.ClientMachines.AnyAsync(m => m.ClientGuid == guid)) return NotFound("ไม่พบเครื่องนี้");
            var busy = await CheckClientsFreeAsync(db, core, false, new List<string> { guid }, exceptRoundId: id);
            if (busy is not null) return busy;

            var row = await GetOrCreateRowAsync(db, id, guid);
            row.Removed = false;
            await db.SaveChangesAsync();
            await notifier.LiveChangedAsync(id, "client-added");
            return Results.Ok(new { added = true });
        });

        // เครื่องที่ติดรอบอื่นที่ยังไม่จบ (หน้าย้ายเครื่อง/เพิ่มเครื่องกรองเครื่องเหล่านี้ออก ไม่พึ่ง 409) - M1-8
        // exceptRoundId = รอบที่กำลังจะย้ายเข้า (ไม่นับเป็นรอบอื่น)
        g.MapGet("/busy-clients", async (int? exceptRoundId, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core, allowProctor: true);
            if (fail is not null) return fail;
            var others = await db.ExamRounds.AsNoTracking().Where(r => r.State != ExamRoundState.Ended && r.Id != exceptRoundId).ToListAsync();
            var ids = others.Select(o => o.Id).ToList();
            var rows = await db.ExamRoundClients.AsNoTracking().Where(c => ids.Contains(c.RoundId)).ToListAsync();
            var allGuids = await core.ClientMachines.AsNoTracking().Select(m => m.ClientGuid).ToListAsync();
            var result = new List<object>();
            foreach (var o in others)
            {
                var mine = rows.Where(r => r.RoundId == o.Id).ToList();
                var guids = o.TargetAll
                    ? allGuids.Where(gd => !mine.Any(r => r.Removed && r.ClientGuid == gd))
                    : mine.Where(r => !r.Removed).Select(r => r.ClientGuid);
                result.AddRange(guids.Select(gd => (object)new { clientGuid = gd, roundId = o.Id, roundTitle = o.Title }));
            }
            return Results.Ok(result);
        });

        // ---------------------------------------------------------- หน้าคุมสอบสด
        g.MapGet("/rounds/{id:int}/live", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: true);
            if (fail is not null) return fail;
            return Results.Ok(await BuildLiveAsync(db, core, round!, set, showScores: admin!.Role != AdminRole.Proctor));
        });

        g.MapGet("/rounds/{id:int}/events", async (int id, int? afterId, int? take, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: true);
            if (fail is not null) return fail;
            var q = db.ExamEvents.AsNoTracking().Where(e => e.RoundId == id);
            if (afterId is { } a) q = q.Where(e => e.Id > a);
            var list = await q.OrderByDescending(e => e.Id).Take(Math.Clamp(take ?? 200, 1, 1000)).ToListAsync();
            return Results.Ok(list.Select(e => new { e.Id, e.Type, e.Detail, e.ClientGuid, e.MachineName, e.AttemptId, e.At }));
        });

        // ---------------------------------------------------------- ผลสอบ / ตรวจ (Admin/Teacher)
        g.MapGet("/rounds/{id:int}/attempts", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            // Proctor อ่านได้เฉพาะเมื่อเจ้าของชุดสอบเปิด ProctorCanSeeResults (M1-8) · สรุป + คะแนนรายคนเท่านั้น
            // (รายละเอียดคำตอบ/ตรวจ/ส่งออก/ประกาศคะแนน ยังปิดสำหรับ Proctor)
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: true);
            if (fail is not null) return fail;
            if (admin!.Role == AdminRole.Proctor && set?.ProctorCanSeeResults != true)
                return Forbid("เจ้าของชุดสอบยังไม่ได้เปิดให้ผู้คุมสอบดูผลสอบ");
            var attempts = await db.ExamAttempts.AsNoTracking().Where(a => a.RoundId == id).OrderBy(a => a.DisplayName).ToListAsync();
            return Results.Ok(attempts.Select(AttemptSummary));
        });

        g.MapGet("/attempts/{attemptId:int}", async (int attemptId, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var attempt = await db.ExamAttempts.AsNoTracking().FirstOrDefaultAsync(a => a.Id == attemptId);
            if (attempt is null) return NotFound("ไม่พบการสอบ");
            var round = await db.ExamRounds.AsNoTracking().FirstAsync(r => r.Id == attempt.RoundId);
            var set = await db.ExamSets.AsNoTracking().FirstOrDefaultAsync(s => s.Id == round.SetId);
            if (!ExamLogic.CanViewRound(admin!, round, set)) return Forbid();

            var qids = attempt.QuestionOrder;
            var questions = await db.Questions.AsNoTracking().Where(q => qids.Contains(q.Id)).ToDictionaryAsync(q => q.Id);
            var answers = await db.ExamAnswers.AsNoTracking().Where(a => a.AttemptId == attemptId).ToDictionaryAsync(a => a.QuestionId);
            return Results.Ok(new
            {
                attempt = AttemptSummary(attempt),
                items = qids.Where(questions.ContainsKey).Select((qid, i) =>
                {
                    var q = questions[qid];
                    answers.TryGetValue(qid, out var a);
                    return new
                    {
                        index = i,
                        question = ExamAuthoringEndpoints.ToTeacherView(q),
                        answer = a is null ? null : new
                        {
                            a.Selected, a.Text, a.BoolValue, a.UpdatedAt, a.IsCorrect, a.AutoPoints, a.ManualPoints, a.TeacherComment
                        },
                        optionOrder = attempt.OptionOrder.GetValueOrDefault(qid)
                    };
                })
            });
        });

        // ครูให้คะแนนข้อ (อัตนัย หรือแก้ทับข้ออื่น) points = null -> ล้างคะแนนที่ครูให้ (กลับไปใช้ตรวจอัตโนมัติ)
        g.MapPut("/attempts/{attemptId:int}/answers/{questionId:int}/grade", async (int attemptId, int questionId, ExamGradeRequest req,
            HttpRequest request, CoreDbContext core, ExamDbContext db, ExamNotifier notifier) =>
        {
            var (admin, fail) = await AuthorizeAsync(request, core);
            if (fail is not null) return fail;
            var attempt = await db.ExamAttempts.FirstOrDefaultAsync(a => a.Id == attemptId);
            if (attempt is null) return NotFound("ไม่พบการสอบ");
            var round = await db.ExamRounds.FirstAsync(r => r.Id == attempt.RoundId);
            var set = await db.ExamSets.FirstOrDefaultAsync(s => s.Id == round.SetId);
            if (!ExamLogic.CanViewRound(admin!, round, set)) return Forbid();
            if (attempt.State == AttemptState.InProgress) return Conflict("attempt_in_progress", "ผู้สอบยังทำไม่เสร็จ");
            if (!attempt.QuestionOrder.Contains(questionId)) return NotFound("ข้อนี้ไม่ได้อยู่ในชุดของผู้สอบ");

            var question = await db.Questions.FindAsync(questionId);
            if (question is null) return NotFound("ไม่พบโจทย์");
            if (req.Points is { } p && (p < 0 || p > question.Points || double.IsNaN(p)))
                return Bad("invalid", $"คะแนนต้องอยู่ระหว่าง 0-{question.Points}");

            var answer = await db.ExamAnswers.FirstOrDefaultAsync(a => a.AttemptId == attemptId && a.QuestionId == questionId);
            if (answer is null)
            {
                answer = new ExamAnswer { AttemptId = attemptId, QuestionId = questionId, UpdatedAt = DateTime.UtcNow };
                db.ExamAnswers.Add(answer);
            }
            answer.ManualPoints = req.Points;
            answer.TeacherComment = string.IsNullOrWhiteSpace(req.Comment) ? null : req.Comment.Trim();
            await db.SaveChangesAsync();

            await RecomputeAsync(db, attempt);
            await db.SaveChangesAsync();
            await notifier.LiveChangedAsync(round.Id, "graded");
            return Results.Ok(AttemptSummary(attempt));
        });

        // คิดคะแนนใหม่ทั้งรอบ (เช่นหลังครูแก้เฉลยโจทย์ — ทำได้เมื่อรอบจบแล้วเท่านั้น เพราะระหว่างสอบห้ามแก้โจทย์)
        g.MapPost("/rounds/{id:int}/regrade", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: false);
            if (fail is not null) return fail;
            var attempts = await db.ExamAttempts.Where(a => a.RoundId == id && a.State != AttemptState.InProgress).ToListAsync();
            foreach (var a in attempts) await RecomputeAsync(db, a);
            await db.SaveChangesAsync();
            return Results.Ok(new { regraded = attempts.Count });
        });

        g.MapPost("/rounds/{id:int}/release-scores", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db, ExamNotifier notifier) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: false);
            if (fail is not null) return fail;
            if (round!.State == ExamRoundState.Lobby) return Conflict("round_not_started", "รอบนี้ยังไม่เริ่ม");
            if (!round.ScoresReleased)
            {
                round.ScoresReleased = true;
                round.ScoresReleasedAt = DateTime.UtcNow;
                ExamLogic.AddEvent(db, id, ExamEventTypes.ScoresReleased, $"{admin!.Username} ประกาศคะแนน");
                await db.SaveChangesAsync();
                await notifier.RoundChangedAsync(id, round.State);
            }
            return Results.Ok(new { round.ScoresReleased, round.ScoresReleasedAt });
        });

        // ส่งออกผล CSV (UTF-8 BOM เปิดใน Excel ได้) และ .xlsx (P2-E5) - ใช้ header X-Auth-Token เหมือน endpoint อื่น
        // วันเวลาเป็น ISO สากล (UTC) ทั้งสองแบบ ไม่ใช้รูปแบบไทย เพื่อให้เรียงใน Excel ถูก
        async Task<(IResult? Fail, List<string> Header, List<List<object?>> Rows)> BuildResultsTableAsync(int id, HttpRequest request, CoreDbContext core, ExamDbContext db)
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: false);
            if (fail is not null) return (fail, new(), new());
            var attempts = await db.ExamAttempts.AsNoTracking().Where(a => a.RoundId == id)
                .OrderBy(a => a.StudentCode).ThenBy(a => a.DisplayName).ToListAsync();
            var allQids = attempts.SelectMany(a => a.QuestionOrder).Distinct().OrderBy(x => x).ToList();
            var aids = attempts.Select(a => a.Id).ToList();
            var answers = (await db.ExamAnswers.AsNoTracking().Where(a => aids.Contains(a.AttemptId)).ToListAsync())
                .ToLookup(a => a.AttemptId);

            var header = new List<string> { "Round", "Set", "StudentCode", "Name", "School", "SeatNo", "Machine", "Identity", "State",
                "AutoScore", "ManualScore", "Total", "Max", "Percent", "NeedsGrading", "StartedUtc", "SubmittedUtc" };
            header.AddRange(allQids.Select(q => $"Q{q}"));
            var rows = new List<List<object?>>();
            foreach (var a in attempts)
            {
                var byQ = answers[a.Id].ToDictionary(x => x.QuestionId);
                var row = new List<object?> { round!.Title, set?.Title, a.StudentCode, a.DisplayName, a.SchoolName, a.SeatNo, a.MachineName,
                    a.IdentityKind.ToString(), a.State.ToString(), a.AutoScore, a.ManualScore, a.TotalScore, a.MaxScore,
                    a.MaxScore > 0 ? Math.Round(a.TotalScore * 100 / a.MaxScore, 1) : 0, a.NeedsManualGrading ? "yes" : "", a.StartedAt, a.SubmittedAt };
                foreach (var qid in allQids)
                {
                    if (!a.QuestionOrder.Contains(qid)) { row.Add(""); continue; }
                    byQ.TryGetValue(qid, out var ans);
                    row.Add(ans is null ? 0 : (ans.ManualPoints ?? ans.AutoPoints ?? 0));
                }
                rows.Add(row);
            }
            return (null, header, rows);
        }

        g.MapGet("/rounds/{id:int}/results.csv", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (fail, header, rows) = await BuildResultsTableAsync(id, request, core, db);
            if (fail is not null) return fail;
            var sb = new StringBuilder();
            sb.AppendLine(string.Join(",", header.Select(h => ExamCsv.Cell(h))));
            foreach (var row in rows) sb.AppendLine(string.Join(",", row.Select(ExamCsv.Cell)));
            var bytes = new UTF8Encoding(true).GetPreamble().Concat(Encoding.UTF8.GetBytes(sb.ToString())).ToArray();
            return Results.File(bytes, "text/csv; charset=utf-8", $"exam-round-{id}-results.csv");
        });

        g.MapGet("/rounds/{id:int}/results.xlsx", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db) =>
        {
            var (fail, header, rows) = await BuildResultsTableAsync(id, request, core, db);
            if (fail is not null) return fail;
            return Results.File(ExamExcel.BuildResults(header, rows), SpreadsheetFile.XlsxContentType, $"exam-round-{id}-results.xlsx");
        });

        // ================= คำสั่งหยุด/จบ - อยู่นอก prefix /api/exam จึงผ่านเสมอแม้โมดูลปิด =================
        var control = app.MapGroup("/api/exam-control");

        control.MapPost("/rounds/{id:int}/end", async (int id, HttpRequest request, CoreDbContext core, ExamDbContext db, ExamNotifier notifier) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: true);
            if (fail is not null) return fail;
            if (round!.State == ExamRoundState.Ended) return Results.Ok(new { ended = true, alreadyEnded = true });
            await ExamLogic.EndRoundAsync(db, round, $"{admin!.Username} จบรอบสอบ");
            await notifier.RoundChangedAsync(id, ExamRoundState.Ended);
            return Results.Ok(new { ended = true });
        });

        // เอาเครื่องออกจากรอบ: ผู้สอบบนเครื่องนั้นถูกส่งข้อสอบให้ (เก็บงานที่ทำไว้) และ Agent ปล่อยเครื่องหลัง poll รอบถัดไป
        control.MapPost("/rounds/{id:int}/remove-client", async (int id, ExamClientRequest req, HttpRequest request, CoreDbContext core, ExamDbContext db, ExamNotifier notifier) =>
        {
            var (admin, round, set, fail) = await LoadRoundAsync(id, request, core, db, allowProctor: true);
            if (fail is not null) return fail;
            if (round!.State == ExamRoundState.Ended) return Results.Ok(new { removed = true, alreadyEnded = true });
            var guid = req.ClientGuid?.Trim() ?? "";
            if (guid.Length == 0) return Bad("invalid", "ต้องระบุเครื่อง");

            var row = await GetOrCreateRowAsync(db, id, guid);
            row.Removed = true;
            var attempt = await db.ExamAttempts.FirstOrDefaultAsync(a => a.RoundId == id && a.ClientGuid == guid);
            if (attempt is not null && attempt.State == AttemptState.InProgress)
                await ExamLogic.FinalizeAttemptAsync(db, attempt, AttemptState.ForceSubmitted);
            ExamLogic.AddEvent(db, id, ExamEventTypes.ClientRemoved, $"{admin!.Username} เอาเครื่องออกจากรอบสอบ", attempt?.Id, guid, attempt?.MachineName);
            await db.SaveChangesAsync();
            await notifier.LiveChangedAsync(id, "client-removed");
            return Results.Ok(new { removed = true });
        });

        return app;
    }

    // ================================================================= helpers

    private static async Task<(AdminUser? Admin, ExamRound? Round, ExamSet? Set, IResult? Fail)> LoadRoundAsync(
        int id, HttpRequest request, CoreDbContext core, ExamDbContext db, bool allowProctor)
    {
        var (admin, fail) = await AuthorizeAsync(request, core, allowProctor);
        if (fail is not null) return (null, null, null, fail);
        var round = await db.ExamRounds.FirstOrDefaultAsync(r => r.Id == id);
        if (round is null) return (admin, null, null, NotFound("ไม่พบรอบสอบ"));
        var set = await db.ExamSets.FirstOrDefaultAsync(s => s.Id == round.SetId);
        // ผู้คุมสอบที่ไม่มีสิทธิ์เห็นรอบนี้ได้ 404 (ไม่เปิดเผยว่ามีรอบนี้อยู่)
        if (!ExamLogic.CanViewRound(admin!, round, set))
            return (admin, null, null, admin!.Role == AdminRole.Proctor ? NotFound("ไม่พบรอบสอบ") : Forbid());
        return (admin, round, set, null);
    }

    private static async Task<bool> HasAnySourceAsync(ExamDbContext db, int setId) =>
        await db.ExamSetSources.AnyAsync(s => s.SetId == setId);

    private static async Task<(List<string> Names, string? Error)> ValidateProctorsAsync(CoreDbContext core, List<string>? requested)
    {
        var wanted = (requested ?? new()).Select(u => u?.Trim() ?? "").Where(u => u.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (wanted.Count == 0) return (new List<string>(), null);
        var users = await core.AdminUsers.Select(u => u.Username).ToListAsync();
        var unknown = wanted.Where(w => !users.Contains(w, StringComparer.OrdinalIgnoreCase)).ToList();
        if (unknown.Count > 0) return (new(), $"ไม่พบผู้ใช้: {string.Join(", ", unknown)}");
        return (wanted.Select(w => users.First(u => u.Equals(w, StringComparison.OrdinalIgnoreCase))).ToList(), null);
    }

    /// <summary>เครื่องหนึ่งอยู่ได้แค่รอบเดียวที่ยังไม่จบ - เช็คว่าเป้าหมายชนกับรอบอื่นไหม</summary>
    private static async Task<IResult?> CheckClientsFreeAsync(ExamDbContext db, CoreDbContext core, bool targetAll,
        List<string> guids, int? exceptRoundId)
    {
        var others = await db.ExamRounds.Where(r => r.State != ExamRoundState.Ended && r.Id != exceptRoundId).ToListAsync();
        if (others.Count == 0) return null;
        if (targetAll) return Conflict("client_busy", $"มีรอบสอบ '{others[0].Title}' ที่ยังไม่จบ (รอบแบบทุกเครื่องต้องไม่มีรอบอื่นซ้อน)");

        var ids = others.Select(o => o.Id).ToList();
        var rows = await db.ExamRoundClients.Where(c => ids.Contains(c.RoundId) && !c.Removed).ToListAsync();
        foreach (var o in others)
        {
            if (o.TargetAll)
            {
                var removed = await db.ExamRoundClients.Where(c => c.RoundId == o.Id && c.Removed).Select(c => c.ClientGuid).ToListAsync();
                var clash = guids.FirstOrDefault(gd => !removed.Contains(gd));
                if (clash is not null) return Conflict("client_busy", $"เครื่องนี้อยู่ในรอบ '{o.Title}' ที่ยังไม่จบ");
            }
            else if (rows.Any(r => r.RoundId == o.Id && guids.Contains(r.ClientGuid)))
                return Conflict("client_busy", $"มีเครื่องที่อยู่ในรอบ '{o.Title}' ที่ยังไม่จบ");
        }
        foreach (var gd in guids)
            if (!await core.ClientMachines.AnyAsync(m => m.ClientGuid == gd)) return NotFound($"ไม่พบเครื่อง {gd}");
        return null;
    }

    private static async Task<ExamRoundClient> GetOrCreateRowAsync(ExamDbContext db, int roundId, string guid)
    {
        var row = await db.ExamRoundClients.FirstOrDefaultAsync(c => c.RoundId == roundId && c.ClientGuid == guid);
        if (row is null)
        {
            row = new ExamRoundClient { RoundId = roundId, ClientGuid = guid };
            db.ExamRoundClients.Add(row);
        }
        return row;
    }

    internal static async Task RecomputeAsync(ExamDbContext db, ExamAttempt attempt)
    {
        var qids = attempt.QuestionOrder.ToList();
        var questions = await db.Questions.Where(q => qids.Contains(q.Id)).ToDictionaryAsync(q => q.Id);
        var answers = await db.ExamAnswers.Where(a => a.AttemptId == attempt.Id).ToListAsync();
        ExamLogic.Recompute(attempt, questions, answers);
    }

    private static object ToRoundView(ExamRound r, ExamSet? set, int attemptCount) => new
    {
        r.Id, r.SetId, setTitle = set?.Title, r.Title, r.TargetAll, r.ProctorUsernames, state = r.State.ToString(),
        r.DurationMinutes, r.CreatedBy, r.CreatedAt, r.StartedAt, r.EndsAt, r.EndedAt, r.EndReason, r.TimeUpProcessedAt,
        r.AutoEndGraceMinutes, r.ScoresReleased, r.ScoresReleasedAt, attemptCount, r.LockdownDryRun,
        collectionJobId = r.CollectionJobId,
        proctorCanSeeResults = set?.ProctorCanSeeResults ?? false,
        identityMode = set?.IdentityMode.ToString(), scoreVisibility = set?.ScoreVisibility.ToString(), noBacktrack = set?.NoBacktrack
    };

    private static object AttemptSummary(ExamAttempt a) => new
    {
        a.Id, a.RoundId, a.ClientGuid, a.MachineName, identityKind = a.IdentityKind.ToString(), a.StudentId, a.StudentCode,
        a.DisplayName, a.SchoolName, a.SeatNo, state = a.State.ToString(), a.CreatedAt, a.StartedAt, a.SubmittedAt,
        a.AutoScore, a.ManualScore, a.TotalScore, a.MaxScore, a.NeedsManualGrading, a.MoveCount
    };

    private static async Task<object> BuildLiveAsync(ExamDbContext db, CoreDbContext core, ExamRound round, ExamSet? set, bool showScores)
    {
        var rows = await db.ExamRoundClients.AsNoTracking().Where(c => c.RoundId == round.Id).ToListAsync();
        var attempts = await db.ExamAttempts.AsNoTracking().Where(a => a.RoundId == round.Id).ToListAsync();
        var aids = attempts.Select(a => a.Id).ToList();
        var answerStats = (await db.ExamAnswers.AsNoTracking().Where(a => aids.Contains(a.AttemptId))
                .Select(a => new { a.AttemptId, a.Selected, a.Text, a.BoolValue, a.UpdatedAt }).ToListAsync())
            .GroupBy(a => a.AttemptId)
            .ToDictionary(x => x.Key, x => new
            {
                Answered = x.Count(a => a.Selected.Count > 0 || !string.IsNullOrWhiteSpace(a.Text) || a.BoolValue != null),
                Last = x.Max(a => a.UpdatedAt)
            });
        var lastEvents = (await db.ExamEvents.AsNoTracking().Where(e => e.RoundId == round.Id && e.ClientGuid != null)
                .OrderByDescending(e => e.Id).Take(2000).ToListAsync())
            .GroupBy(e => e.ClientGuid!).ToDictionary(x => x.Key, x => x.First());

        var machinesQ = core.ClientMachines.AsNoTracking().AsQueryable();
        var machines = await machinesQ.ToListAsync();
        var rowGuids = rows.Where(r => !r.Removed).Select(r => r.ClientGuid).ToHashSet();
        var attemptGuids = attempts.Select(a => a.ClientGuid).ToHashSet();
        var inRound = machines.Where(m => round.TargetAll
            ? !rows.Any(r => r.Removed && r.ClientGuid == m.ClientGuid) || attemptGuids.Contains(m.ClientGuid)
            : rowGuids.Contains(m.ClientGuid) || attemptGuids.Contains(m.ClientGuid)).ToList();

        var clients = inRound.OrderBy(m => m.MachineName).Select(m =>
        {
            var row = rows.FirstOrDefault(r => r.ClientGuid == m.ClientGuid);
            var a = attempts.FirstOrDefault(x => x.ClientGuid == m.ClientGuid);
            answerStats.TryGetValue(a?.Id ?? -1, out var st);
            lastEvents.TryGetValue(m.ClientGuid, out var ev);
            return new
            {
                m.ClientGuid, m.MachineName, m.SeatRow, m.SeatCol,
                online = m.IsOnline,
                removed = row?.Removed ?? false,
                extraMinutes = row?.ExtraMinutes ?? 0,
                endsAtUtc = ExamLogic.EffectiveEnd(round, row?.ExtraMinutes ?? 0),
                attempt = a is null ? null : new
                {
                    a.Id, identityKind = a.IdentityKind.ToString(), a.DisplayName, a.StudentCode, a.SchoolName, a.SeatNo,
                    state = a.State.ToString(), total = a.QuestionOrder.Count, answered = st?.Answered ?? 0,
                    a.CurrentIndex, a.StartedAt, a.SubmittedAt, lastAnswerAt = st?.Last, a.MoveCount,
                    score = showScores && a.State != AttemptState.InProgress ? (double?)a.TotalScore : null,
                    max = showScores && a.State != AttemptState.InProgress ? (double?)a.MaxScore : null,
                    needsGrading = showScores && a.NeedsManualGrading
                },
                lastEvent = ev is null ? null : new { ev.Type, ev.Detail, ev.At }
            };
        }).ToList();

        // ผู้สอบที่เคยอยู่เครื่องที่ถูกเอาออกจากรอบแล้ว (ส่งข้อสอบไปแล้ว) ก็ยังเห็นในรายการผ่าน attempts ด้านบน
        return new
        {
            round = ToRoundView(round, set, attempts.Count),
            serverNowUtc = DateTime.UtcNow,
            summary = new
            {
                machines = clients.Count,
                online = clients.Count(c => c.online),
                identified = attempts.Count,
                inProgress = attempts.Count(a => a.State == AttemptState.InProgress),
                submitted = attempts.Count(a => a.State != AttemptState.InProgress)
            },
            clients
        };
    }
}
