using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Data;
using OnionProcOparetor.Server.Models;

namespace OnionProcOparetor.Server.Exam;

/// <summary>ตรรกะล้วนๆ ของระบบสอบ (สุ่มข้อ, ตรวจคะแนน, สิทธิ์, เวลา) - แยกจาก endpoint เพื่อใช้ซ้ำ</summary>
public static class ExamLogic
{
    /// <summary>ขนาดโลโก้ชุดสอบสูงสุด (P2-E3)</summary>
    public const int MaxLogoBytes = 512 * 1024;

    // ---------- สิทธิ์ ----------

    public static bool CanAccessSet(AdminUser admin, ExamSet set) =>
        admin.Role == AdminRole.Admin
        || string.Equals(set.OwnerUsername, admin.Username, StringComparison.OrdinalIgnoreCase)
        || set.SharedWith.Contains(admin.Username, StringComparer.OrdinalIgnoreCase);

    public static bool CanAccessBank(AdminUser admin, QuestionBank bank) =>
        admin.Role == AdminRole.Admin
        || string.Equals(bank.OwnerUsername, admin.Username, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// เห็นรอบสอบนี้ได้ไหม
    /// - Admin: ทุกรอบ · Teacher: รอบที่ตัวเองสร้าง / ชุดสอบที่เข้าถึงได้ / ถูกมอบหมายเป็นผู้คุม
    /// - Proctor: AssignedOnly = เฉพาะรอบที่มอบหมาย · AllActive = ทุกรอบที่ยังไม่จบ + รอบที่มอบหมาย
    /// </summary>
    public static bool CanViewRound(AdminUser admin, ExamRound round, ExamSet? set)
    {
        var assigned = round.ProctorUsernames.Contains(admin.Username, StringComparer.OrdinalIgnoreCase);
        switch (admin.Role)
        {
            case AdminRole.Admin:
                return true;
            case AdminRole.Teacher:
                return assigned
                    || string.Equals(round.CreatedBy, admin.Username, StringComparison.OrdinalIgnoreCase)
                    || (set is not null && CanAccessSet(admin, set));
            case AdminRole.Proctor:
                return assigned
                    || (admin.ProctorScope == ProctorScope.AllActive && round.State != ExamRoundState.Ended);
            default:
                return false;
        }
    }

    // ---------- เวลา ----------

    /// <summary>เวลาหมดของเครื่องนี้ = EndsAt ของรอบ + นาทีที่ต่อรายเครื่อง</summary>
    public static DateTime? EffectiveEnd(ExamRound round, int extraMinutes) =>
        round.EndsAt?.AddMinutes(extraMinutes);

    /// <summary>ช่วงผ่อนผันหลังหมดเวลาที่ยังรับคำตอบ (เครือข่ายช้า/นาฬิกาเครื่องเหลื่อม)</summary>
    public static readonly TimeSpan SubmitGrace = TimeSpan.FromSeconds(10);

    // ---------- สุ่มชุดข้อสอบของผู้สอบหนึ่งคน ----------

    public sealed record AttemptPlan(List<int> QuestionOrder, Dictionary<int, List<int>> OptionOrder);

    /// <summary>
    /// ประกอบรายการโจทย์ของผู้สอบ: ข้อ Fixed + สุ่ม N ข้อต่อแหล่ง Random (ไม่ซ้ำข้อกับที่เลือกแล้ว)
    /// แล้วสลับลำดับข้อ/ตัวเลือกตามการตั้งค่า - เก็บผลไว้ใน attempt เพื่อให้ resume ได้เหมือนเดิม
    /// </summary>
    public static AttemptPlan BuildPlan(ExamSet set, IReadOnlyList<ExamSetSource> sources,
        IReadOnlyList<Question> allQuestions, Random rng)
    {
        var byId = allQuestions.ToDictionary(q => q.Id);
        var chosen = new List<Question>();
        var used = new HashSet<int>();

        foreach (var src in sources.OrderBy(s => s.SortOrder).ThenBy(s => s.Id))
        {
            if (src.Kind == ExamSourceKind.Fixed)
            {
                if (src.QuestionId is { } qid && byId.TryGetValue(qid, out var q) && used.Add(q.Id))
                    chosen.Add(q);
            }
            else
            {
                var pool = allQuestions
                    .Where(q => q.BankId == src.BankId && !used.Contains(q.Id)
                                && (string.IsNullOrWhiteSpace(src.Category)
                                    || string.Equals(q.Category, src.Category, StringComparison.OrdinalIgnoreCase)))
                    .OrderBy(q => q.SortOrder).ThenBy(q => q.Id)
                    .ToList();
                Shuffle(pool, rng);
                foreach (var q in pool.Take(Math.Max(0, src.PickCount ?? 0)))
                {
                    used.Add(q.Id);
                    chosen.Add(q);
                }
            }
        }

        if (set.ShuffleQuestions) Shuffle(chosen, rng);

        var optionOrder = new Dictionary<int, List<int>>();
        foreach (var q in chosen.Where(q => q.Type == QuestionType.Choice))
        {
            var ids = q.Options.Select(o => o.Id).ToList();
            if (set.ShuffleOptions) Shuffle(ids, rng);
            optionOrder[q.Id] = ids;
        }

        return new AttemptPlan(chosen.Select(q => q.Id).ToList(), optionOrder);
    }

    public static void Shuffle<T>(IList<T> list, Random rng)
    {
        for (var i = list.Count - 1; i > 0; i--)
        {
            var j = rng.Next(i + 1);
            (list[i], list[j]) = (list[j], list[i]);
        }
    }

    // ---------- ตรวจคะแนน ----------

    /// <summary>เทียบคำตอบเติมคำ: ตัดช่องว่างหัวท้าย ไม่สนตัวพิมพ์</summary>
    public static string NormalizeShort(string? s) => (s ?? string.Empty).Trim().ToUpperInvariant();

    /// <summary>
    /// ตรวจอัตโนมัติข้อเดียว - คืน (ถูกไหม, คะแนน) · อัตนัยคืน (null, null) = รอครู
    /// ปรนัยหลายตัวเลือก: ให้เต็มเมื่อเลือกตรงชุดเฉลยเป๊ะ ไม่ให้คะแนนบางส่วน · ไม่ตอบ = 0
    /// </summary>
    public static (bool? IsCorrect, double? Points) GradeAuto(Question q, ExamAnswer? a)
    {
        switch (q.Type)
        {
            case QuestionType.Essay:
                return (null, null);

            case QuestionType.Choice:
            {
                if (a is null || a.Selected.Count == 0) return (false, 0);
                var correct = q.CorrectOptionIds.ToHashSet();
                var picked = a.Selected.ToHashSet();
                var ok = correct.Count > 0 && picked.SetEquals(correct);
                return (ok, ok ? q.Points : 0);
            }

            case QuestionType.TrueFalse:
            {
                var ok = a?.BoolValue is not null && q.TrueFalseAnswer is not null && a.BoolValue == q.TrueFalseAnswer;
                return (ok, ok ? q.Points : 0);
            }

            case QuestionType.ShortAnswer:
            {
                if (a is null || string.IsNullOrWhiteSpace(a.Text)) return (false, 0);
                var given = NormalizeShort(a.Text);
                var ok = q.AcceptedAnswers.Any(x => NormalizeShort(x) == given);
                return (ok, ok ? q.Points : 0);
            }

            default:
                return (null, null);
        }
    }

    /// <summary>
    /// คำนวณคะแนนของ attempt ใหม่ทั้งหมดจากคำตอบ (idempotent) - ตรวจอัตโนมัติทุกข้อที่ตรวจได้,
    /// ข้อที่ครูให้คะแนนทับ (ManualPoints) ใช้ค่าของครู · ไม่ SaveChanges ให้ผู้เรียก
    /// </summary>
    public static void Recompute(ExamAttempt attempt, IReadOnlyDictionary<int, Question> questions, List<ExamAnswer> answers)
    {
        double auto = 0, manual = 0, max = 0;
        var needsManual = false;
        var byQ = answers.ToDictionary(a => a.QuestionId);

        foreach (var qid in attempt.QuestionOrder)
        {
            if (!questions.TryGetValue(qid, out var q)) continue;
            max += q.Points;
            byQ.TryGetValue(qid, out var ans);

            if (ans is not null)
            {
                var (isCorrect, pts) = GradeAuto(q, ans);
                ans.IsCorrect = isCorrect;
                ans.AutoPoints = pts;
            }

            if (ans?.ManualPoints is { } mp)
            {
                manual += Math.Clamp(mp, 0, q.Points);
            }
            else if (q.Type == QuestionType.Essay)
            {
                // อัตนัยที่ตอบแล้วแต่ครูยังไม่ตรวจ
                if (ans is not null && !string.IsNullOrWhiteSpace(ans.Text)) needsManual = true;
            }
            else if (ans?.AutoPoints is { } ap)
            {
                auto += ap;
            }
        }

        attempt.AutoScore = auto;
        attempt.ManualScore = manual;
        attempt.TotalScore = auto + manual;
        attempt.MaxScore = max;
        attempt.NeedsManualGrading = needsManual;
    }

    /// <summary>ส่ง attempt (ตรวจคะแนน + ปิด) - ใช้ทั้งส่งเอง/หมดเวลา/ถูกเอาออก</summary>
    public static async Task FinalizeAttemptAsync(ExamDbContext db, ExamAttempt attempt, AttemptState finalState)
    {
        if (attempt.State != AttemptState.InProgress) return;
        var answers = await db.ExamAnswers.Where(a => a.AttemptId == attempt.Id).ToListAsync();
        var qids = attempt.QuestionOrder.ToList();
        var questions = await db.Questions.Where(q => qids.Contains(q.Id)).ToDictionaryAsync(q => q.Id);
        Recompute(attempt, questions, answers);
        attempt.State = finalState;
        attempt.SubmittedAt = DateTime.UtcNow;
    }

    public static void AddEvent(ExamDbContext db, int roundId, string type, string? detail = null,
        int? attemptId = null, string? clientGuid = null, string? machineName = null) =>
        db.ExamEvents.Add(new ExamEvent
        {
            RoundId = roundId,
            AttemptId = attemptId,
            ClientGuid = clientGuid,
            MachineName = machineName,
            Type = type,
            Detail = detail,
            At = DateTime.UtcNow
        });

    /// <summary>ผู้สอบเห็นคะแนนตัวเองได้ไหม ณ ตอนนี้</summary>
    public static bool CanStudentSeeScore(ExamSet set, ExamRound round, ExamAttempt attempt) =>
        attempt.State != AttemptState.InProgress
        && set.ScoreVisibility switch
        {
            ScoreVisibility.Immediate => true,
            ScoreVisibility.AfterRelease => round.ScoresReleased,
            _ => false
        };

    /// <summary>รอบที่เครื่องนี้ต้องอยู่ (Lobby/Running) - Running มาก่อน แล้วเอาล่าสุด · null = ไม่มี</summary>
    public static async Task<(ExamRound Round, int ExtraMinutes)?> FindActiveRoundForClientAsync(ExamDbContext db, string clientGuid)
    {
        var rounds = await db.ExamRounds
            .Where(r => r.State != ExamRoundState.Ended)
            .OrderByDescending(r => r.State).ThenByDescending(r => r.Id)
            .ToListAsync();
        if (rounds.Count == 0) return null;

        var ids = rounds.Select(r => r.Id).ToList();
        var rows = await db.ExamRoundClients
            .Where(c => c.ClientGuid == clientGuid && ids.Contains(c.RoundId))
            .ToListAsync();

        foreach (var r in rounds)
        {
            var row = rows.FirstOrDefault(x => x.RoundId == r.Id);
            if (row?.Removed == true) continue;
            if (r.TargetAll) return (r, row?.ExtraMinutes ?? 0);
            if (row is not null) return (r, row.ExtraMinutes);
        }
        return null;
    }

    /// <summary>ปิดรอบ: ส่งข้อสอบที่ค้างทั้งหมด + บันทึกเหตุการณ์ (ใช้ร่วมกันระหว่างครูสั่งจบและ worker จบเอง)</summary>
    public static async Task EndRoundAsync(ExamDbContext db, ExamRound round, string reason)
    {
        if (round.State == ExamRoundState.Ended) return;
        var open = await db.ExamAttempts
            .Where(a => a.RoundId == round.Id && a.State == AttemptState.InProgress).ToListAsync();
        foreach (var a in open)
        {
            await FinalizeAttemptAsync(db, a, AttemptState.ForceSubmitted);
            AddEvent(db, round.Id, ExamEventTypes.Submitted, "ส่งอัตโนมัติเมื่อจบรอบ", a.Id, a.ClientGuid, a.MachineName);
        }
        round.State = ExamRoundState.Ended;
        round.EndedAt = DateTime.UtcNow;
        round.EndReason = reason;
        AddEvent(db, round.Id, ExamEventTypes.RoundEnded, reason);
        await db.SaveChangesAsync();
    }
}
