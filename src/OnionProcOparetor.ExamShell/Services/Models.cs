using System.Text.Json.Serialization;

namespace OnionProcOparetor.ExamShell.Services;

// รูปร่าง JSON ตามสัญญา /api/exam/agent/... ใน docs/architecture.md "โมดูล Exam ฝั่ง Server (M1-1)"
// (ดีซีเรียไลซ์แบบ web defaults: camelCase + ไม่สนตัวพิมพ์) · เวลาจาก Server เป็น UTC แต่ SQLite อาจคืน Kind
// ไม่ระบุ ใช้ ExamClock.Utc() ทุกครั้งก่อนเทียบเวลา

public sealed class ExamInfo
{
    public int RoundId { get; set; }
    public string Title { get; set; } = "";
    public string State { get; set; } = "";               // Lobby | Running
    public DateTime? StartedAtUtc { get; set; }
    public DateTime? EndsAtUtc { get; set; }
    public DateTime ServerNowUtc { get; set; }
    public int DurationMinutes { get; set; }
    public string IdentityMode { get; set; } = "";        // RequireLogin | GuestWithInfo | GuestAnonymous
    public bool SignInAvailable { get; set; }
    public bool NoBacktrack { get; set; }
    public bool CollectFilesOnEnd { get; set; }
    /// <summary>P2-E3: ชุดสอบเปิดแสดงโลโก้ (และมีภาพ) - ดึงที่ GET /api/exam/agent/logo · logoStamp เปลี่ยน = โหลดใหม่</summary>
    public bool ShowLogo { get; set; }
    public DateTime? LogoStamp { get; set; }
    /// <summary>P2-E7: text1/text2 ของหัวจอสอบ + สีแถบ (#RRGGBB · null = ค่าเริ่มต้น)</summary>
    public string? SetTitle { get; set; }
    public string? SetDescription { get; set; }
    public string? HeaderColor { get; set; }
}

public sealed class CurrentResponse
{
    public ExamInfo? Exam { get; set; }
}

public sealed class IdentityDto
{
    public string Kind { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public string? StudentCode { get; set; }
    public string? School { get; set; }
    public string? SeatNo { get; set; }
}

public sealed class IdentifyRound
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string State { get; set; } = "";
    public DateTime? EndsAtUtc { get; set; }
    public DateTime ServerNowUtc { get; set; }
}

public sealed class IdentifyResponse
{
    public int AttemptId { get; set; }
    public bool Resumed { get; set; }
    public string State { get; set; } = "";               // InProgress | Submitted | TimedOut ...
    public IdentityDto Identity { get; set; } = new();
    public IdentifyRound Round { get; set; } = new();
    public bool NoBacktrack { get; set; }
    public int QuestionCount { get; set; }
    public int CurrentIndex { get; set; }
}

public sealed class OptionDto
{
    public int Id { get; set; }
    public string Text { get; set; } = "";
    public string? ImageUrl { get; set; }
}

public sealed class AnswerDto
{
    public List<int> Selected { get; set; } = new();
    public string? Text { get; set; }
    public bool? BoolValue { get; set; }
}

public sealed class QuestionDto
{
    public int Index { get; set; }
    public int Id { get; set; }
    public string Type { get; set; } = "";                // Choice | TrueFalse | ShortAnswer | Essay
    public string Text { get; set; } = "";
    public string? ImageUrl { get; set; }
    public double Points { get; set; }
    public bool MultiSelect { get; set; }
    public List<OptionDto> Options { get; set; } = new();
    public AnswerDto? Answer { get; set; }
}

public sealed class QuestionsResponse
{
    public string State { get; set; } = "";
    public DateTime? EndsAtUtc { get; set; }
    public DateTime ServerNowUtc { get; set; }
    public bool NoBacktrack { get; set; }
    public int CurrentIndex { get; set; }
    public List<QuestionDto> Questions { get; set; } = new();
}

public sealed class ResultDto
{
    public string State { get; set; } = "";
    public DateTime? SubmittedAt { get; set; }
    public bool ScoreVisible { get; set; }
    public double? Score { get; set; }
    public double? Max { get; set; }
    public bool PendingManualGrading { get; set; }
}

/// <summary>ผลจาก POST /api/students/login และ /change-password (เหมือน StudentLoginResultDto ของ AgentTray)</summary>
public sealed class StudentLoginResult
{
    public string? Status { get; set; }
    public string? OtherMachineName { get; set; }
    public bool CanForce { get; set; }
    public string? PendingToken { get; set; }
    public string? FullName { get; set; }
    public int PasswordMinLength { get; set; }
    public string? Error { get; set; }
    /// <summary>P3-S1: "not_found" / "wrong_password" (Server เก่าไม่ส่ง = null)</summary>
    public string? Reason { get; set; }
}

/// <summary>สถานะคำตอบของข้อหนึ่งฝั่ง Shell (เปลี่ยนได้ตอนทำข้อสอบ)</summary>
public sealed class QuestionState
{
    public QuestionState(QuestionDto dto)
    {
        Dto = dto;
        Selected = new List<int>(dto.Answer?.Selected ?? new List<int>());
        Text = dto.Answer?.Text;
        BoolValue = dto.Answer?.BoolValue;
    }

    public QuestionDto Dto { get; }
    public List<int> Selected { get; }
    public string? Text { get; set; }
    public bool? BoolValue { get; set; }

    public bool Answered => Dto.Type switch
    {
        "Choice" => Selected.Count > 0,
        "TrueFalse" => BoolValue is not null,
        _ => !string.IsNullOrWhiteSpace(Text)
    };
}
