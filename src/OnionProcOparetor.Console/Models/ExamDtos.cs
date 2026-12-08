namespace OnionProcOparetor.Console.Models;

// DTO ของระบบสอบ (M1-4, 2026-11-11) - รูปตามสัญญา API ของ M1-1 (Server/Endpoints/Exam*Endpoints.cs)
// เวลาทั้งหมดจาก Server เป็น UTC · enum ส่งมาเป็นสตริง (State "Lobby"/"Running"/"Ended", Type "Choice"/...)

public class ExamBankDto
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public string? Description { get; set; }
    public string OwnerUsername { get; set; } = "";
    public int QuestionCount { get; set; }
    public string Display => $"{Name} ({QuestionCount} ข้อ)";
}

public class ExamOptionDto
{
    public int Id { get; set; }
    public string Text { get; set; } = "";
    public string? Image { get; set; }
}

public class ExamQuestionDto
{
    public int Id { get; set; }
    public int BankId { get; set; }
    public string? Category { get; set; }
    public string Type { get; set; } = "Choice";
    public string Text { get; set; } = "";
    public string? Image { get; set; }
    public double Points { get; set; } = 1;
    public bool MultiSelect { get; set; }
    public List<ExamOptionDto> Options { get; set; } = new();
    public List<int> CorrectOptionIds { get; set; } = new();
    public bool? TrueFalseAnswer { get; set; }
    public List<string> AcceptedAnswers { get; set; } = new();
    public string? Explanation { get; set; }
    public int SortOrder { get; set; }

    public string TypeLabel => Type switch
    {
        "Choice" => MultiSelect ? "ปรนัย (หลายข้อ)" : "ปรนัย",
        "TrueFalse" => "ถูก/ผิด",
        "ShortAnswer" => "เติมคำ",
        "Essay" => "อัตนัย",
        _ => Type
    };

    /// <summary>ข้อความเฉลยสั้นๆ สำหรับแสดงตารางตรวจ</summary>
    public string AnswerKeyText => Type switch
    {
        "Choice" => string.Join(", ", Options.Where(o => CorrectOptionIds.Contains(o.Id)).Select(o => o.Text)),
        "TrueFalse" => TrueFalseAnswer == true ? "ถูก" : "ผิด",
        "ShortAnswer" => string.Join(" / ", AcceptedAnswers),
        _ => ""
    };
}

/// <summary>เครื่องที่ติดรอบอื่นที่ยังไม่จบ (GET /api/exam/busy-clients)</summary>
public class ExamBusyClientDto
{
    public string ClientGuid { get; set; } = "";
    public int RoundId { get; set; }
    public string RoundTitle { get; set; } = "";
}

public class ExamSetSummaryDto
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string OwnerUsername { get; set; } = "";
    public List<string> SharedWith { get; set; } = new();
    public int DurationMinutes { get; set; }
    public string IdentityMode { get; set; } = "";
    public string ScoreVisibility { get; set; } = "";
    public int FixedQuestionCount { get; set; }
    public int RandomPickTotal { get; set; }
    public bool IsOwner { get; set; }
    public string Summary => $"{FixedQuestionCount + RandomPickTotal} ข้อ · {DurationMinutes} นาที"
        + (IdentityMode == "RequireLogin" ? "" : " · Guest")
        + (OwnerUsername.Length > 0 && !IsOwner ? $" · ของ {OwnerUsername}" : "");
}

public class ExamSetDto
{
    public int Id { get; set; }
    public string Title { get; set; } = "";
    public string? Description { get; set; }
    public string OwnerUsername { get; set; } = "";
    public List<string> SharedWith { get; set; } = new();
    public int DurationMinutes { get; set; } = 60;
    public string IdentityMode { get; set; } = "RequireLogin";
    public string ScoreVisibility { get; set; } = "Immediate";
    public bool ShuffleQuestions { get; set; }
    public bool ShuffleOptions { get; set; }
    public bool NoBacktrack { get; set; }
    public bool CollectFilesOnEnd { get; set; }
    /// <summary>ผู้คุมสอบดูผลสอบ (สรุป + คะแนนรายคน) ของรอบที่ใช้ชุดนี้ได้ (M1-8)</summary>
    public bool ProctorCanSeeResults { get; set; }
    public string? CollectFolder { get; set; }
    public string? CollectPattern { get; set; }
    /// <summary>P2-E3: สวิตช์แสดงโลโก้บนจอสอบ · hasLogo = มีภาพเก็บอยู่ใน exam.db</summary>
    public bool ShowLogo { get; set; }
    /// <summary>P2-E7: สีแถบหัวจอสอบ #RRGGBB · null = ค่าเริ่มต้น</summary>
    public string? HeaderColor { get; set; }
    public bool HasLogo { get; set; }
    public bool IsOwner { get; set; }
}

public class ExamSourceDto
{
    public string Kind { get; set; } = "Fixed";
    public int BankId { get; set; }
    public int? QuestionId { get; set; }
    public string? Category { get; set; }
    public int? PickCount { get; set; }
    public string? QuestionText { get; set; }
}

public class ExamSetDetailDto
{
    public ExamSetDto Set { get; set; } = new();
    public List<ExamSourceDto> Sources { get; set; } = new();
}

public class ExamRoundDto
{
    public int Id { get; set; }
    public int SetId { get; set; }
    public string? SetTitle { get; set; }
    public string Title { get; set; } = "";
    public bool TargetAll { get; set; }
    public List<string> ProctorUsernames { get; set; } = new();
    public string State { get; set; } = "Lobby";
    public int DurationMinutes { get; set; }
    public string CreatedBy { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? EndsAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public bool ScoresReleased { get; set; }
    public int AttemptCount { get; set; }
    public string? IdentityMode { get; set; }
    public string? ScoreVisibility { get; set; }
    public bool? NoBacktrack { get; set; }
    public bool ProctorCanSeeResults { get; set; }

    public string StateLabel => State switch { "Lobby" => "รอเริ่ม", "Running" => "กำลังสอบ", _ => "จบแล้ว" };

    public string ListText => $"{Title} · {StateLabel} · {OnionProcOparetor.UI.Services.ThaiTime.Format(StartedAt ?? CreatedAt)}";
}

public class ExamLiveAttemptDto
{
    public int Id { get; set; }
    public string IdentityKind { get; set; } = "";
    public string? DisplayName { get; set; }
    public string? StudentCode { get; set; }
    public string State { get; set; } = "InProgress";
    public int Total { get; set; }
    public int Answered { get; set; }
    public int CurrentIndex { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public double? Score { get; set; }
    public double? Max { get; set; }
    public bool NeedsGrading { get; set; }
}

public class ExamLastEventDto
{
    public string Type { get; set; } = "";
    public string? Detail { get; set; }
    public DateTime At { get; set; }
}

public class ExamLiveClientDto
{
    public string ClientGuid { get; set; } = "";
    public string MachineName { get; set; } = "";
    public int? SeatRow { get; set; }
    public int? SeatCol { get; set; }
    public bool Online { get; set; }
    public bool Removed { get; set; }
    public int ExtraMinutes { get; set; }
    public DateTime? EndsAtUtc { get; set; }
    public ExamLiveAttemptDto? Attempt { get; set; }
    public ExamLastEventDto? LastEvent { get; set; }
}

public class ExamLiveSummaryDto
{
    public int Machines { get; set; }
    public int Online { get; set; }
    public int Identified { get; set; }
    public int InProgress { get; set; }
    public int Submitted { get; set; }
}

public class ExamLiveDto
{
    public ExamRoundDto Round { get; set; } = new();
    public DateTime ServerNowUtc { get; set; }
    public ExamLiveSummaryDto Summary { get; set; } = new();
    public List<ExamLiveClientDto> Clients { get; set; } = new();
}

public class ExamEventDto
{
    public int Id { get; set; }
    public string Type { get; set; } = "";
    public string? Detail { get; set; }
    public string? ClientGuid { get; set; }
    public string? MachineName { get; set; }
    public DateTime At { get; set; }
}

public class ExamAttemptSummaryDto
{
    public int Id { get; set; }
    public int RoundId { get; set; }
    public string ClientGuid { get; set; } = "";
    public string? MachineName { get; set; }
    public string IdentityKind { get; set; } = "";
    public string? StudentCode { get; set; }
    public string? DisplayName { get; set; }
    public string? SchoolName { get; set; }
    public string? SeatNo { get; set; }
    public string State { get; set; } = "";
    public DateTime? SubmittedAt { get; set; }
    public double AutoScore { get; set; }
    public double ManualScore { get; set; }
    public double TotalScore { get; set; }
    public double MaxScore { get; set; }
    public bool NeedsManualGrading { get; set; }

    public string WhoText
    {
        get
        {
            var name = string.IsNullOrWhiteSpace(DisplayName) ? "(ไม่ระบุตัว)" : DisplayName;
            if (IdentityKind == "GuestInfo") name = $"[Guest] {name}" + (string.IsNullOrWhiteSpace(SchoolName) ? "" : $" · {SchoolName}");
            return $"{name} · {MachineName}";
        }
    }

    public string StateText => State switch
    {
        "InProgress" => "กำลังทำ",
        "Submitted" => "ส่งแล้ว",
        "TimedOut" => "หมดเวลา",
        "ForceSubmitted" => "ถูกส่งโดยครู",
        _ => State
    };

    public string ScoreText => NeedsManualGrading ? $"{TotalScore:0.##}+?" : $"{TotalScore:0.##}/{MaxScore:0.##}";
    public string PercentText => MaxScore > 0 ? $"{TotalScore * 100 / MaxScore:0.#}%" : "-";
}

public class ExamAnswerDto
{
    public List<int> Selected { get; set; } = new();
    public string? Text { get; set; }
    public bool? BoolValue { get; set; }
    public bool? IsCorrect { get; set; }
    public double? AutoPoints { get; set; }
    public double? ManualPoints { get; set; }
    public string? TeacherComment { get; set; }
}

public class ExamAttemptItemDto
{
    public int Index { get; set; }
    public ExamQuestionDto Question { get; set; } = new();
    public ExamAnswerDto? Answer { get; set; }
}

public class ExamAttemptDetailDto
{
    public ExamAttemptSummaryDto Attempt { get; set; } = new();
    public List<ExamAttemptItemDto> Items { get; set; } = new();
}

public class ExamImportErrorDto
{
    public int Row { get; set; }
    public string Message { get; set; } = "";
}

/// <summary>แถวในพรีวิวนำเข้า (P2-E5) - ค่าดิบตามไฟล์ + เหตุผลถ้าแถวนี้มีปัญหา</summary>
public class ExamImportPreviewRowDto
{
    public int Row { get; set; }
    public string Type { get; set; } = "";
    public string Category { get; set; } = "";
    public string Text { get; set; } = "";
    public List<string> Options { get; set; } = new();
    public string Answer { get; set; } = "";
    public string Points { get; set; } = "";
    public string? Issue { get; set; }

    public bool HasIssue => !string.IsNullOrEmpty(Issue);
    public string IssueText => Issue ?? "—";
    public string OptA => Options.Count > 0 ? Options[0] : "";
    public string OptB => Options.Count > 1 ? Options[1] : "";
    public string OptC => Options.Count > 2 ? Options[2] : "";
    public string OptD => Options.Count > 3 ? Options[3] : "";
    public string TextOneLine => Text.Replace("\r", " ").Replace("\n", " ");
}

public class ExamImportReportDto
{
    public int TotalRows { get; set; }
    public int ValidRows { get; set; }
    public List<ExamImportErrorDto> Errors { get; set; } = new();
    public List<ExamImportPreviewRowDto> Rows { get; set; } = new();
    public string? Sheet { get; set; }
    public List<string> Sheets { get; set; } = new();
}

public class ExamImportResultDto
{
    public int Imported { get; set; }
    public bool DryRun { get; set; }
    public ExamImportReportDto? Report { get; set; }
    public string? Error { get; set; }
    public string? Message { get; set; }
}

/// <summary>เหตุการณ์สดจาก LabHub (ExamRoundChanged / ExamLiveChanged)</summary>
public class ExamHubEvent
{
    public int RoundId { get; set; }
    public string? State { get; set; }
    public string? Reason { get; set; }
}
