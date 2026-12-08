namespace OnionProcOparetor.OnlineConsole.Models;

/// <summary>M1-5: shapes of the exam Server endpoints (Endpoints/ExamRoundEndpoints.cs). All times are UTC.</summary>
public class ExamRoundDto
{
    public int Id { get; set; }
    public int SetId { get; set; }
    public string? SetTitle { get; set; }
    public string Title { get; set; } = string.Empty;
    public bool TargetAll { get; set; }
    public List<string> ProctorUsernames { get; set; } = new();
    /// <summary>"Lobby" | "Running" | "Ended"</summary>
    public string State { get; set; } = "Lobby";
    public int DurationMinutes { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? EndsAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public string? EndReason { get; set; }
    public bool ScoresReleased { get; set; }
    public int AttemptCount { get; set; }
    public string? IdentityMode { get; set; }
    public string? ScoreVisibility { get; set; }
    /// <summary>M1-8: the set owner lets Proctors read this round's results</summary>
    public bool ProctorCanSeeResults { get; set; }

    public bool IsLobby => State == "Lobby";
    public bool IsRunning => State == "Running";
    public bool IsEnded => State == "Ended";
    public string DisplayTitle => string.IsNullOrWhiteSpace(Title) ? (SetTitle ?? $"รอบสอบ #{Id}") : Title;
}

public class ExamBusyClientDto
{
    public string ClientGuid { get; set; } = string.Empty;
    public int RoundId { get; set; }
    public string RoundTitle { get; set; } = string.Empty;
}

public class ExamLiveDto
{
    public ExamRoundDto Round { get; set; } = new();
    public DateTime ServerNowUtc { get; set; }
    public ExamLiveSummaryDto Summary { get; set; } = new();
    public List<ExamLiveClientDto> Clients { get; set; } = new();
}

public class ExamLiveSummaryDto
{
    public int Machines { get; set; }
    public int Online { get; set; }
    public int Identified { get; set; }
    public int InProgress { get; set; }
    public int Submitted { get; set; }
}

public class ExamLiveClientDto
{
    public string ClientGuid { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
    public int? SeatRow { get; set; }
    public int? SeatCol { get; set; }
    public bool Online { get; set; }
    public bool Removed { get; set; }
    public int ExtraMinutes { get; set; }
    public DateTime? EndsAtUtc { get; set; }
    public ExamLiveAttemptDto? Attempt { get; set; }
    public ExamLiveEventDto? LastEvent { get; set; }
}

public class ExamLiveAttemptDto
{
    public int Id { get; set; }
    public string? IdentityKind { get; set; }
    public string? DisplayName { get; set; }
    public string? StudentCode { get; set; }
    public string? SchoolName { get; set; }
    public string? SeatNo { get; set; }
    /// <summary>"InProgress" | "Submitted" | "TimedOut" | "ForceSubmitted"</summary>
    public string State { get; set; } = "InProgress";
    public int Total { get; set; }
    public int Answered { get; set; }
    public int CurrentIndex { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    public DateTime? LastAnswerAt { get; set; }
    public int MoveCount { get; set; }
    public double? Score { get; set; }
    public double? Max { get; set; }
    public bool NeedsGrading { get; set; }
}

public class ExamLiveEventDto
{
    public string Type { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public DateTime At { get; set; }
}

public class ExamEventDto
{
    public int Id { get; set; }
    public string Type { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public string? ClientGuid { get; set; }
    public string? MachineName { get; set; }
    public int? AttemptId { get; set; }
    public DateTime At { get; set; }
}

/// <summary>Row of GET /api/exam/rounds/{id}/attempts (Admin/Teacher only)</summary>
public class ExamAttemptSummaryDto
{
    public int Id { get; set; }
    public string? MachineName { get; set; }
    public string? IdentityKind { get; set; }
    public string? StudentCode { get; set; }
    public string? DisplayName { get; set; }
    public string? SchoolName { get; set; }
    public string? SeatNo { get; set; }
    public string State { get; set; } = string.Empty;
    public DateTime? SubmittedAt { get; set; }
    public double TotalScore { get; set; }
    public double MaxScore { get; set; }
    public bool NeedsManualGrading { get; set; }
}

/// <summary>Result of an exam API call: Status 0 = could not reach the Server. Message = Server's Thai message when it gave one.</summary>
public sealed record ExamResult<T>(T? Value, int Status, string? Message)
{
    public bool Ok => Status is >= 200 and < 300;
    public bool Forbidden => Status == 403;
    public bool NotFound => Status == 404;
    public bool ModuleOff => Status == 503;
}

/// <summary>How a seat is shown on the proctor page. Kind: work | done | warn | lost | off | idle</summary>
public sealed record ExamSeatStatus(string Label, string Css, string Kind);
