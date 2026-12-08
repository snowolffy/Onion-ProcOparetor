namespace OnionProcOparetor.Server.Exam;

// ===== โมดูล Exam (M1-1, 2026-11-10) - ตารางทั้งหมดอยู่ใน exam.db (ExamDbContext) =====
// ไม่มี FK ข้ามไฟล์: อ้างครู/นักเรียน/เครื่อง/เว็บ preset ด้วย username, id, ClientGuid ธรรมดา
// enum ทุกตัว "ต่อท้ายเท่านั้น" (เก็บเป็น int)

public enum QuestionType
{
    /// <summary>ปรนัย - ตัวเลือกเดียวหรือหลายตัวเลือก (MultiSelect)</summary>
    Choice = 0,
    /// <summary>ถูก-ผิด</summary>
    TrueFalse = 1,
    /// <summary>เติมคำสั้น - ตรวจอัตโนมัติด้วยรายการคำตอบที่ยอมรับ</summary>
    ShortAnswer = 2,
    /// <summary>อัตนัย - ครูตรวจเอง</summary>
    Essay = 3
}

public enum ExamIdentityMode
{
    /// <summary>บังคับล็อกอินนักเรียน (ต้องเปิดโมดูล Sign-in)</summary>
    RequireLogin = 0,
    /// <summary>Guest กรอกชื่อ + โรงเรียน + เลขที่นั่งสอบ</summary>
    GuestWithInfo = 1,
    /// <summary>Guest ไม่ระบุตัว</summary>
    GuestAnonymous = 2
}

public enum ScoreVisibility
{
    /// <summary>เห็นทันทีหลังส่ง</summary>
    Immediate = 0,
    /// <summary>ผู้สอบไม่เห็นคะแนน</summary>
    Hidden = 1,
    /// <summary>เห็นหลังครูประกาศ</summary>
    AfterRelease = 2
}

public enum ExamSourceKind
{
    /// <summary>โจทย์ข้อเดียวที่เลือกตรงๆ</summary>
    Fixed = 0,
    /// <summary>สุ่ม N ข้อจากคลัง (ทั้งคลัง หรือเฉพาะหมวด)</summary>
    Random = 1
}

public enum ExamRoundState
{
    Lobby = 0,
    Running = 1,
    Ended = 2
}

public enum AttemptIdentityKind
{
    Student = 0,
    GuestInfo = 1,
    Anonymous = 2
}

public enum AttemptState
{
    /// <summary>ระบุตัวแล้ว ยังไม่เริ่มทำ / กำลังทำ</summary>
    InProgress = 0,
    /// <summary>ส่งเอง</summary>
    Submitted = 1,
    /// <summary>หมดเวลา ระบบส่งให้</summary>
    TimedOut = 2,
    /// <summary>ครูเอาเครื่องออกจากรอบ / จบรอบ ระบบส่งให้</summary>
    ForceSubmitted = 3
}

/// <summary>ตัวเลือกของปรนัย (เก็บเป็น JSON ในคอลัมน์ของ Question)</summary>
public class QuestionOption
{
    /// <summary>รหัสตัวเลือกภายในข้อ (คงที่ แม้สลับลำดับ) 1..n</summary>
    public int Id { get; set; }
    public string Text { get; set; } = string.Empty;
    /// <summary>ชื่อไฟล์รูปใน exam-assets (null = ไม่มีรูป)</summary>
    public string? Image { get; set; }
}

public class QuestionBank
{
    public int Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public string? Description { get; set; }
    /// <summary>username ของครูเจ้าของ (AdminUser.Username ใน core.db)</summary>
    public string OwnerUsername { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class Question
{
    public int Id { get; set; }
    public int BankId { get; set; }
    /// <summary>หมวด (ใช้สุ่มต่อหมวด) - null = ไม่มีหมวด</summary>
    public string? Category { get; set; }
    public QuestionType Type { get; set; }
    public string Text { get; set; } = string.Empty;
    /// <summary>ชื่อไฟล์รูปประกอบโจทย์ใน exam-assets</summary>
    public string? Image { get; set; }
    public double Points { get; set; } = 1;
    /// <summary>ปรนัยเลือกได้หลายตัว (ให้คะแนนเมื่อเลือกตรงชุดเฉลยเป๊ะ)</summary>
    public bool MultiSelect { get; set; }
    public List<QuestionOption> Options { get; set; } = new();
    /// <summary>Id ของตัวเลือกที่ถูก (ปรนัย)</summary>
    public List<int> CorrectOptionIds { get; set; } = new();
    /// <summary>เฉลยถูก-ผิด</summary>
    public bool? TrueFalseAnswer { get; set; }
    /// <summary>คำตอบที่ยอมรับ (เติมคำ) - เทียบไม่สนตัวพิมพ์/ช่องว่างหัวท้าย</summary>
    public List<string> AcceptedAnswers { get; set; } = new();
    /// <summary>คำอธิบายเฉลย (ครูเห็นเท่านั้น)</summary>
    public string? Explanation { get; set; }
    public int SortOrder { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

public class ExamSet
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
    public string? Description { get; set; }
    public string OwnerUsername { get; set; } = string.Empty;
    /// <summary>username ของครูที่แชร์ให้ (เห็น/แก้/เปิดรอบได้เหมือนเจ้าของ ยกเว้นลบชุด + แก้รายชื่อแชร์)</summary>
    public List<string> SharedWith { get; set; } = new();
    public int DurationMinutes { get; set; } = 60;
    public ExamIdentityMode IdentityMode { get; set; } = ExamIdentityMode.RequireLogin;
    public ScoreVisibility ScoreVisibility { get; set; } = ScoreVisibility.Immediate;
    public bool ShuffleQuestions { get; set; }
    public bool ShuffleOptions { get; set; }
    /// <summary>ทำทีละข้อห้ามย้อน - Server ปฏิเสธการแก้ข้อก่อนหน้า</summary>
    public bool NoBacktrack { get; set; }
    // P2-E1 (13 พ.ย.): ตัด AllowedProcesses / AllowedWebPresetIds / AllowedDomains ออก - ระหว่างสอบไม่ใช้โปรแกรมอื่น/เว็บเลย
    // Agent ปิดเฉพาะรายการห้ามที่ฮาร์ดโค้ดใน ExamProcessPolicy และล็อกคีย์ลัดที่ Exam Shell
    /// <summary>เก็บไฟล์อัตโนมัติตอนหมดเวลา (ใช้ได้เมื่อเปิดโมดูลเครื่องมือสอน)</summary>
    public bool CollectFilesOnEnd { get; set; }
    /// <summary>ผู้คุมสอบ (Proctor) ดูผลสอบ (สรุป + คะแนนรายคน) ของรอบที่ใช้ชุดนี้ได้ - ค่าเริ่มต้นปิด (M1-8)</summary>
    public bool ProctorCanSeeResults { get; set; }
    /// <summary>P2-E3: โลโก้ชุดสอบ (PNG/JPG ≤ 512 KB เก็บใน exam.db ส่งให้ Shell ผ่าน /api/exam/agent/logo) · null = ไม่มี</summary>
    public byte[]? LogoData { get; set; }
    public string? LogoContentType { get; set; }
    /// <summary>สวิตช์แสดงโลโก้บนจอสอบ (ปิด = ไม่แสดงแต่ยังเก็บภาพไว้)</summary>
    // P2-E7: ค่าเริ่มต้นของชุดใหม่ = ปิดโลโก้ (ชุดเดิมคงค่าที่เก็บไว้)
    public bool ShowLogo { get; set; }
    /// <summary>P2-E7: สีแถบหัวจอสอบเป็น hex #RRGGBB · null = ค่าเริ่มต้น (สีเข้มเดิม) · Shell เลือกตัวอักษรขาว/ดำตามความสว่าง</summary>
    public string? HeaderColor { get; set; }
    public string? CollectFolder { get; set; }
    public string? CollectPattern { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>แหล่งโจทย์ของชุดสอบ: ข้อเดียว (Fixed) หรือสุ่ม N ข้อจากคลัง (Random)</summary>
public class ExamSetSource
{
    public int Id { get; set; }
    public int SetId { get; set; }
    public ExamSourceKind Kind { get; set; }
    public int BankId { get; set; }
    /// <summary>Fixed: โจทย์ที่เลือก</summary>
    public int? QuestionId { get; set; }
    /// <summary>Random: จำกัดหมวด (null = ทั้งคลัง)</summary>
    public string? Category { get; set; }
    /// <summary>Random: จำนวนข้อที่สุ่ม</summary>
    public int? PickCount { get; set; }
    public int SortOrder { get; set; }
}

public class ExamRound
{
    public int Id { get; set; }
    public int SetId { get; set; }
    public string Title { get; set; } = string.Empty;
    /// <summary>true = ทุกเครื่อง (แล็บมีห้องเดียว) · false = เฉพาะเครื่องใน ExamRoundClient</summary>
    public bool TargetAll { get; set; } = true;
    /// <summary>username ผู้คุมสอบที่มอบหมาย</summary>
    public List<string> ProctorUsernames { get; set; } = new();
    public ExamRoundState State { get; set; } = ExamRoundState.Lobby;
    public int DurationMinutes { get; set; }
    public string CreatedBy { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    /// <summary>เวลาหมดของทั้งรอบ (UTC) - ต่อเวลาทั้งรอบ = เลื่อนค่านี้ · รายเครื่องบวก ExamRoundClient.ExtraMinutes</summary>
    public DateTime? EndsAt { get; set; }
    public DateTime? EndedAt { get; set; }
    public string? EndReason { get; set; }
    /// <summary>ระบบประมวลผล "หมดเวลา" ของรอบนี้แล้ว (ส่งข้อสอบที่ค้างอัตโนมัติ)</summary>
    public DateTime? TimeUpProcessedAt { get; set; }
    /// <summary>จบรอบเองหลังหมดเวลากี่นาที (null = รอครูจบ)</summary>
    public int? AutoEndGraceMinutes { get; set; }
    public bool ScoresReleased { get; set; }
    public DateTime? ScoresReleasedAt { get; set; }
    /// <summary>รอบทดลองล็อกเครื่อง (M1-7): Agent แค่ log/รายงาน "[ทดลอง]" ว่าจะปิดโปรแกรมอะไร ไม่ kill จริง</summary>
    public bool LockdownDryRun { get; set; }
    /// <summary>
    /// id งานเก็บไฟล์ (teaching.db FileCollectionJobs) ที่ระบบสร้างตอนหมดเวลา (M1-7) · ไม่มี FK ข้ามไฟล์
    /// มีค่าแล้ว = ไม่สร้างซ้ำอีกเลย (รวมถึงต่อเวลาแล้วหมดอีกรอบ)
    /// </summary>
    public int? CollectionJobId { get; set; }
}

/// <summary>เครื่องในรอบสอบ: รายชื่อเป้าหมาย (เมื่อไม่ใช่ TargetAll) + ต่อเวลารายเครื่อง + เอาออกจากรอบ</summary>
public class ExamRoundClient
{
    public int Id { get; set; }
    public int RoundId { get; set; }
    public string ClientGuid { get; set; } = string.Empty;
    public int ExtraMinutes { get; set; }
    public bool Removed { get; set; }
}

public class ExamAttempt
{
    public int Id { get; set; }
    public int RoundId { get; set; }
    public string ClientGuid { get; set; } = string.Empty;
    public string MachineName { get; set; } = string.Empty;
    public AttemptIdentityKind IdentityKind { get; set; }
    public int? StudentId { get; set; }
    public string? StudentCode { get; set; }
    public string DisplayName { get; set; } = string.Empty;
    public string? SchoolName { get; set; }
    public string? SeatNo { get; set; }
    /// <summary>ลำดับโจทย์ที่สุ่มแล้ว (QuestionId) - เก็บไว้ให้ resume ได้เหมือนเดิม</summary>
    public List<int> QuestionOrder { get; set; } = new();
    /// <summary>ลำดับตัวเลือกที่สลับแล้วของแต่ละข้อ (key = QuestionId)</summary>
    public Dictionary<int, List<int>> OptionOrder { get; set; } = new();
    public AttemptState State { get; set; } = AttemptState.InProgress;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    /// <summary>เวลาที่ดึงโจทย์ครั้งแรก (เริ่มทำจริง)</summary>
    public DateTime? StartedAt { get; set; }
    public DateTime? SubmittedAt { get; set; }
    /// <summary>ตำแหน่งสูงสุดที่เดินไปถึง (0-based) - ใช้บังคับ "ห้ามย้อน"</summary>
    public int CurrentIndex { get; set; }
    public double AutoScore { get; set; }
    public double ManualScore { get; set; }
    public double TotalScore { get; set; }
    public double MaxScore { get; set; }
    /// <summary>มีข้ออัตนัยที่ยังไม่ตรวจ</summary>
    public bool NeedsManualGrading { get; set; }
    public int MoveCount { get; set; }
}

public class ExamAnswer
{
    public int Id { get; set; }
    public int AttemptId { get; set; }
    public int QuestionId { get; set; }
    public List<int> Selected { get; set; } = new();
    public string? Text { get; set; }
    public bool? BoolValue { get; set; }
    /// <summary>ลำดับการบันทึกจาก client (ใช้กันคำตอบเก่ามาทับ) - เพิ่มขึ้นเรื่อยๆ</summary>
    public long ClientSeq { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
    public bool? IsCorrect { get; set; }
    public double? AutoPoints { get; set; }
    /// <summary>คะแนนที่ครูให้ (อัตนัย หรือครูแก้ทับข้ออื่น)</summary>
    public double? ManualPoints { get; set; }
    public string? TeacherComment { get; set; }
}

public class ExamEvent
{
    public int Id { get; set; }
    public int RoundId { get; set; }
    public int? AttemptId { get; set; }
    public string? ClientGuid { get; set; }
    public string? MachineName { get; set; }
    /// <summary>ดู <see cref="ExamEventTypes"/></summary>
    public string Type { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public DateTime At { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// ตั้งค่าระบบสอบทั้งระบบ (P2-E6) - แถวเดียว Id=1 · ForbiddenProcessesJson = JSON array ของชื่อ process (ไม่มี .exe)
/// ที่ Agent ปิดระหว่างสอบ · seed ด้วยรายการเดิมที่ฮาร์ดโค้ดใน Agent (ExamForbiddenList.Defaults)
/// </summary>
public class ExamSettings
{
    public int Id { get; set; }
    public string ForbiddenProcessesJson { get; set; } = "[]";
    public DateTime UpdatedAt { get; set; }
}

public static class ExamEventTypes
{
    public const string RoundStarted = "RoundStarted";
    public const string RoundEnded = "RoundEnded";
    public const string TimeUp = "TimeUp";
    public const string Identified = "Identified";
    public const string Resumed = "Resumed";
    public const string Submitted = "Submitted";
    public const string TimedOut = "TimedOut";
    public const string ClientLost = "ClientLost";
    public const string ClientBack = "ClientBack";
    public const string Rebooted = "Rebooted";
    public const string ForbiddenProcess = "ForbiddenProcess";
    public const string ForbiddenWeb = "ForbiddenWeb";
    public const string Extended = "Extended";
    public const string Moved = "Moved";
    public const string ClientRemoved = "ClientRemoved";
    public const string ScoresReleased = "ScoresReleased";

    /// <summary>ชนิดที่ Agent/Exam Shell รายงานเองได้ (ที่เหลือ Server สร้างเอง)</summary>
    public static readonly HashSet<string> AgentReportable = new(StringComparer.OrdinalIgnoreCase)
    {
        Rebooted, ForbiddenProcess, ForbiddenWeb, "ShellClosed", "ShellRestarted", "FocusLost", "Note"
    };
}
