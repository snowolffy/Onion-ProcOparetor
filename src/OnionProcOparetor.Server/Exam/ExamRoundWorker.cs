using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Endpoints;
using OnionProcOparetor.Server.Models;
using OnionProcOparetor.Server.Services;

namespace OnionProcOparetor.Server.Exam;

/// <summary>
/// ส่วนที่ /api/poll แนบไปให้ Agent เป็น field ใหม่ "exam" (additive) - null เมื่อเครื่องนี้ไม่อยู่ในรอบสอบ
/// หรือโมดูล exam ปิด · เวลาเป็น UTC ISO เสมอ · Agent ตัดสินหมดเวลาด้วยนาฬิกาตัวเอง (เหมือน ExamModeState เดิม)
/// ไม่มีเฉลย/โจทย์อยู่ในนี้
/// </summary>
public static class ExamPoll
{
    public static async Task<object?> BuildAsync(ExamDbContext db, WebsiteDbContext webDb, string clientGuid,
        bool websiteEnabled, bool signInEnabled)
    {
        var active = await ExamLogic.FindActiveRoundForClientAsync(db, clientGuid);
        if (active is null) return null;
        var (round, extra) = active.Value;

        var set = await db.ExamSets.AsNoTracking().FirstOrDefaultAsync(s => s.Id == round.SetId);
        if (set is null) return null;

        // P2-E1: ไม่ส่ง allowedProcesses/allowedDomains อีก (webDb/websiteEnabled เก็บใน signature ไว้ไม่ให้ผู้เรียกต้องแก้)

        // P2-E6: รายการโปรแกรมต้องห้ามที่ตั้งจาก Console (ตัดชื่อปกป้องทิ้งอีกชั้น) · ไม่มีแถว = ไม่ส่ง Agent ใช้ฮาร์ดโค้ดสำรอง
        var settings = await db.ExamSettings.AsNoTracking().FirstOrDefaultAsync(s => s.Id == 1);
        var forbidden = settings is null ? null : ExamForbiddenList.ForAgent(settings.ForbiddenProcessesJson);

        return new
        {
            forbiddenProcesses = forbidden,
            roundId = round.Id,
            title = round.Title,
            setTitle = set.Title,                                            // P2-E7: text1 ของหัวจอสอบ
            setDescription = set.Description,                                // P2-E7: text2
            headerColor = set.HeaderColor,                                   // P2-E7: null = สีเริ่มต้น
            state = round.State.ToString(),                                  // "Lobby" | "Running"
            startedAtUtc = round.StartedAt,
            endsAtUtc = ExamLogic.EffectiveEnd(round, extra),               // null ตอน Lobby · รวมต่อเวลารายเครื่องแล้ว
            serverNowUtc = DateTime.UtcNow,
            durationMinutes = round.DurationMinutes,
            identityMode = set.IdentityMode.ToString(),                      // RequireLogin | GuestWithInfo | GuestAnonymous
            signInAvailable = signInEnabled,
            noBacktrack = set.NoBacktrack,
            collectFilesOnEnd = set.CollectFilesOnEnd,
            collectFolder = set.CollectFolder,
            collectPattern = set.CollectPattern,
            lockdownDryRun = round.LockdownDryRun,
            showLogo = set.ShowLogo && set.LogoData is { Length: > 0 },       // P2-E3: Shell ดึงภาพที่ GET /api/exam/agent/logo
            logoStamp = set.UpdatedAt
        };
    }
}

/// <summary>
/// งานเบื้องหลังของระบบสอบ (ทุก 5 วินาที):
/// 1) ถึงเวลาแล้ว: ส่งข้อสอบที่ค้างของแต่ละเครื่องอัตโนมัติ (TimedOut) ตามเวลาหมดรายเครื่อง (รวมต่อเวลา) แล้วจดเหตุการณ์ TimeUp ของรอบ
///    รอบยังเป็น Running ล็อกหน้าจอ "หมดเวลา" ต่อไปจนครูจบรอบ (เว้นแต่ตั้ง AutoEndGraceMinutes จะจบให้เอง)
/// 2) เครื่องในรอบหลุด/กลับมา (ดูจาก ClientMachine.IsOnline ที่ poll/SignalR ปรับให้) -> เหตุการณ์ ClientLost / ClientBack
///    ข้อ 2 จำสถานะไว้ในหน่วยความจำ: Server รีสตาร์ตแล้วไม่ย้อนแจ้งเหตุการณ์ที่ผ่านไปแล้ว
/// </summary>
public class ExamRoundWorker : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<ExamRoundWorker> _logger;
    private readonly Dictionary<(int Round, string Client), bool> _lastOnline = new();

    public ExamRoundWorker(IServiceScopeFactory scopeFactory, ILogger<ExamRoundWorker> logger)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(5));
        while (await SafeWait(timer, stoppingToken))
        {
            try
            {
                await TickAsync(stoppingToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                _logger.LogError(ex, "ExamRoundWorker tick ล้มเหลว (ข้ามรอบนี้)");
            }
        }
    }

    private static async Task<bool> SafeWait(PeriodicTimer t, CancellationToken ct)
    {
        try { return await t.WaitForNextTickAsync(ct); }
        catch (OperationCanceledException) { return false; }
    }

    public async Task TickAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var modules = scope.ServiceProvider.GetRequiredService<ModuleService>();
        if (!await modules.IsEnabledAsync("exam")) return;

        var db = scope.ServiceProvider.GetRequiredService<ExamDbContext>();
        var coreDb = scope.ServiceProvider.GetRequiredService<CoreDbContext>();
        var notifier = scope.ServiceProvider.GetRequiredService<ExamNotifier>();
        var now = DateTime.UtcNow;

        var rounds = await db.ExamRounds.Where(r => r.State != ExamRoundState.Ended).ToListAsync(ct);
        var liveKeys = new HashSet<(int, string)>();

        foreach (var round in rounds)
        {
            var rows = await db.ExamRoundClients.Where(c => c.RoundId == round.Id).ToListAsync(ct);

            // ---- 1) หมดเวลา ----
            if (round.State == ExamRoundState.Running && round.EndsAt is not null)
            {
                var attempts = await db.ExamAttempts
                    .Where(a => a.RoundId == round.Id && a.State == AttemptState.InProgress).ToListAsync(ct);
                var changed = false;
                foreach (var a in attempts)
                {
                    var extra = rows.FirstOrDefault(c => c.ClientGuid == a.ClientGuid)?.ExtraMinutes ?? 0;
                    var end = ExamLogic.EffectiveEnd(round, extra)!.Value;
                    if (now < end + ExamLogic.SubmitGrace) continue;
                    await ExamLogic.FinalizeAttemptAsync(db, a, AttemptState.TimedOut);
                    ExamLogic.AddEvent(db, round.Id, ExamEventTypes.TimedOut, "หมดเวลา ระบบส่งให้", a.Id, a.ClientGuid, a.MachineName);
                    changed = true;
                }

                var maxEnd = round.EndsAt.Value.AddMinutes(rows.Count == 0 ? 0 : rows.Max(c => c.ExtraMinutes));
                if (round.TimeUpProcessedAt is null && now >= maxEnd + ExamLogic.SubmitGrace)
                {
                    round.TimeUpProcessedAt = now;
                    ExamLogic.AddEvent(db, round.Id, ExamEventTypes.TimeUp, "หมดเวลาทั้งรอบ");
                    changed = true;
                }

                if (changed) await db.SaveChangesAsync(ct);
                if (changed) await notifier.LiveChangedAsync(round.Id, "timeup");

                // ---- 1b) เก็บไฟล์อัตโนมัติตอนหมดเวลา (M1-7) ----
                if (round.TimeUpProcessedAt is not null && round.CollectionJobId is null)
                {
                    try
                    {
                        if (await ExamAutoCollect.TryRunAsync(scope.ServiceProvider, db, coreDb, round, rows, _logger, ct))
                            await notifier.LiveChangedAsync(round.Id, "collection");
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        _logger.LogError(ex, "เก็บไฟล์อัตโนมัติของรอบ {RoundId} ล้มเหลว (จะลองใหม่รอบถัดไป)", round.Id);
                    }
                }

                if (round.AutoEndGraceMinutes is { } grace && now >= maxEnd.AddMinutes(grace))
                {
                    await ExamLogic.EndRoundAsync(db, round, "ระบบจบรอบอัตโนมัติหลังหมดเวลา");
                    await notifier.RoundChangedAsync(round.Id, ExamRoundState.Ended);
                    continue;
                }
            }

            // ---- 2) เครื่องหลุด/กลับมา ----
            var rowGuids = rows.Select(r => r.ClientGuid).ToList();
            var targets = round.TargetAll
                ? await coreDb.ClientMachines.AsNoTracking().ToListAsync(ct)
                : await coreDb.ClientMachines.AsNoTracking()
                    .Where(m => rowGuids.Contains(m.ClientGuid)).ToListAsync(ct);
            var removed = rows.Where(c => c.Removed).Select(c => c.ClientGuid).ToHashSet();
            var anyEvent = false;
            foreach (var m in targets.Where(m => !removed.Contains(m.ClientGuid)))
            {
                var key = (round.Id, m.ClientGuid);
                liveKeys.Add(key);
                var online = m.IsOnline;
                if (_lastOnline.TryGetValue(key, out var was) && was != online)
                {
                    var attemptId = await db.ExamAttempts
                        .Where(a => a.RoundId == round.Id && a.ClientGuid == m.ClientGuid)
                        .Select(a => (int?)a.Id).FirstOrDefaultAsync(ct);
                    ExamLogic.AddEvent(db, round.Id, online ? ExamEventTypes.ClientBack : ExamEventTypes.ClientLost,
                        null, attemptId, m.ClientGuid, m.MachineName);
                    anyEvent = true;
                }
                _lastOnline[key] = online;
            }
            if (anyEvent)
            {
                await db.SaveChangesAsync(ct);
                await notifier.LiveChangedAsync(round.Id, "connection");
            }
        }

        foreach (var stale in _lastOnline.Keys.Where(k => !liveKeys.Contains(k)).ToList())
            _lastOnline.Remove(stale);

        // ---- 3) ปิด StudentSession ที่เกิดจากการล็อกอินเข้าสอบ เมื่อ attempt จบแล้ว (P3-S1) ----
        try
        {
            await CloseExamSessionsAsync(scope.ServiceProvider, db, modules, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "ปิด session ที่เกิดจากการเข้าสอบไม่สำเร็จ (จะลองใหม่รอบถัดไป)");
        }
    }

    /// <summary>
    /// Exam Shell ล็อกอินผ่าน /api/students/login ปกติ จึงสร้าง StudentSession ธรรมดา และ Shell ไม่เคย logout
    /// พอสอบจบ (ส่ง/หมดเวลา/ครูจบรอบ - ทุกทางจบที่ attempt.State != InProgress) session ค้างเปิดอยู่
    /// ทำให้ล็อกอินเครื่องอื่นไม่ได้ ("ล็อกอินค้างที่ COM-xx")
    ///
    /// ปิดเฉพาะ session ที่ (1) เครื่อง+นักเรียนตรงกับ attempt ที่จบแล้ว (2) เริ่มหลังรอบสอบถูกสร้าง
    /// (3) เริ่มก่อน attempt จบ - session ที่นักเรียนล็อกอินที่จอ sign-in ปกติ *หลัง* สอบเสร็จจะไม่ถูกแตะ
    /// ไม่ต้องมี migration/ไม่ต้องแก้ฝั่งเครื่องนักเรียน
    /// </summary>
    private async Task CloseExamSessionsAsync(IServiceProvider sp, ExamDbContext db, ModuleService modules, CancellationToken ct)
    {
        if (!await modules.IsEnabledAsync("signin")) return;
        var signInDb = sp.GetRequiredService<SignInDbContext>();

        var open = await signInDb.StudentSessions.Where(s => s.EndedAt == null).ToListAsync(ct);
        if (open.Count == 0) return;

        var guids = open.Select(s => s.ClientGuid).Distinct().ToList();
        var studentIds = open.Select(s => (int?)s.StudentId).Distinct().ToList();
        var finished = await db.ExamAttempts.AsNoTracking()
            .Where(a => a.StudentId != null && studentIds.Contains(a.StudentId) && guids.Contains(a.ClientGuid)
                        && a.State != AttemptState.InProgress && a.SubmittedAt != null)
            .ToListAsync(ct);
        if (finished.Count == 0) return;

        var roundIds = finished.Select(a => a.RoundId).Distinct().ToList();
        var roundCreated = await db.ExamRounds.AsNoTracking().Where(r => roundIds.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, r => r.CreatedAt, ct);

        var activityLog = sp.GetRequiredService<IActivityLogService>();
        var now = DateTime.UtcNow;
        var closed = new List<StudentSession>();
        foreach (var session in open)
        {
            var match = finished.Any(a => a.ClientGuid == session.ClientGuid && a.StudentId == session.StudentId
                && session.StartedAt <= a.SubmittedAt
                && roundCreated.TryGetValue(a.RoundId, out var created) && session.StartedAt >= created);
            if (!match) continue;
            session.EndedAt = now;
            session.EndReason = StudentSessionEndReason.ManualLogout;
            closed.Add(session);
        }
        if (closed.Count == 0) return;
        await signInDb.SaveChangesAsync(ct);

        foreach (var session in closed)
        {
            var student = await signInDb.Students.FindAsync(new object[] { session.StudentId }, ct);
            await activityLog.LogStudentActionAsync(student, "StudentLoggedOut",
                $"'{student?.StudentCode}' ออกจากระบบอัตโนมัติที่เครื่อง '{session.MachineName}' (สอบเสร็จแล้ว)",
                session.ClientGuid, session.MachineName);
        }
    }
}
