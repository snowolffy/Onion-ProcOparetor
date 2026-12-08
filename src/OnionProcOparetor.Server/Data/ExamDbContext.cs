using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking;
using Microsoft.EntityFrameworkCore.Design;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using OnionProcOparetor.Server.Exam;

namespace OnionProcOparetor.Server.Data;

/// <summary>
/// exam.db (M1-1, 2026-11-10) - โมดูล Exam: คลังโจทย์, ชุดสอบ, รอบสอบ, การทำข้อสอบ, คำตอบ, เหตุการณ์
/// ไม่มี FK ข้ามไฟล์ (อ้างครู/นักเรียน/เครื่องด้วย username / id / ClientGuid ธรรมดา)
/// รายการ (List/Dictionary) เก็บเป็น JSON ในคอลัมน์เดียว - ไม่ต้อง query ข้ามค่าในรายการ
/// </summary>
public class ExamDbContext : DbContext
{
    public ExamDbContext(DbContextOptions<ExamDbContext> options) : base(options)
    {
    }

    public DbSet<QuestionBank> QuestionBanks => Set<QuestionBank>();
    public DbSet<Question> Questions => Set<Question>();
    public DbSet<ExamSet> ExamSets => Set<ExamSet>();
    public DbSet<ExamSetSource> ExamSetSources => Set<ExamSetSource>();
    public DbSet<ExamRound> ExamRounds => Set<ExamRound>();
    public DbSet<ExamRoundClient> ExamRoundClients => Set<ExamRoundClient>();
    public DbSet<ExamAttempt> ExamAttempts => Set<ExamAttempt>();
    public DbSet<ExamAnswer> ExamAnswers => Set<ExamAnswer>();
    public DbSet<ExamEvent> ExamEvents => Set<ExamEvent>();
    public DbSet<ExamSettings> ExamSettings => Set<ExamSettings>();

    private static readonly JsonSerializerOptions Json = new();

    private static PropertyBuilder<T> AsJson<T>(PropertyBuilder<T> p) where T : class, new()
    {
        p.HasConversion(
            v => JsonSerializer.Serialize(v, Json),
            v => string.IsNullOrEmpty(v) ? new T() : JsonSerializer.Deserialize<T>(v, Json) ?? new T(),
            new ValueComparer<T>(
                (a, b) => JsonSerializer.Serialize(a, Json) == JsonSerializer.Serialize(b, Json),
                v => JsonSerializer.Serialize(v, Json).GetHashCode(),
                v => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(v, Json), Json)!));
        return p;
    }

    protected override void OnModelCreating(ModelBuilder b)
    {
        base.OnModelCreating(b);

        b.Entity<QuestionBank>().HasIndex(x => x.OwnerUsername);

        b.Entity<Question>(e =>
        {
            e.HasIndex(x => new { x.BankId, x.Category });
            AsJson(e.Property(x => x.Options));
            AsJson(e.Property(x => x.CorrectOptionIds));
            AsJson(e.Property(x => x.AcceptedAnswers));
        });

        b.Entity<ExamSet>(e =>
        {
            e.HasIndex(x => x.OwnerUsername);
            AsJson(e.Property(x => x.SharedWith));
        });

        b.Entity<ExamSetSource>().HasIndex(x => x.SetId);

        b.Entity<ExamRound>(e =>
        {
            e.HasIndex(x => x.State);
            e.HasIndex(x => x.SetId);
            AsJson(e.Property(x => x.ProctorUsernames));
        });

        b.Entity<ExamRoundClient>().HasIndex(x => new { x.RoundId, x.ClientGuid }).IsUnique();

        b.Entity<ExamAttempt>(e =>
        {
            // 1 เครื่องมีผู้สอบได้ 1 คนต่อรอบ (ย้ายเครื่อง = เปลี่ยน ClientGuid ของแถวเดิม)
            e.HasIndex(x => new { x.RoundId, x.ClientGuid }).IsUnique();
            e.HasIndex(x => new { x.RoundId, x.StudentId });
            AsJson(e.Property(x => x.QuestionOrder));
            AsJson(e.Property(x => x.OptionOrder));
        });

        b.Entity<ExamAnswer>(e =>
        {
            e.HasIndex(x => new { x.AttemptId, x.QuestionId }).IsUnique();
            AsJson(e.Property(x => x.Selected));
        });

        b.Entity<ExamEvent>().HasIndex(x => new { x.RoundId, x.At });

        // P2-E6: ตั้งค่าระบบสอบ (แถวเดียว) seed ด้วยรายการต้องห้ามเดิม
        b.Entity<ExamSettings>().HasData(new ExamSettings
        {
            Id = 1,
            ForbiddenProcessesJson = ExamForbiddenList.DefaultsJson,
            UpdatedAt = new DateTime(2026, 11, 13, 0, 0, 0, DateTimeKind.Utc)
        });
    }
}

// Factory สำหรับ `dotnet ef migrations add --context ExamDbContext --output-dir Migrations/Exam` เท่านั้น
public class ExamDbContextFactory : IDesignTimeDbContextFactory<ExamDbContext>
{
    public ExamDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ExamDbContext>().UseSqlite("Data Source=design-time-exam.db").Options);
}
