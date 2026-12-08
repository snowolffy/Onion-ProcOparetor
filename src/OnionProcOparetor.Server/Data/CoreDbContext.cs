using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Models;

namespace OnionProcOparetor.Server.Data;

/// <summary>
/// Core: เครื่อง, คำสั่ง, กฎโปรแกรม + override + verdict, GlobalState, ผู้ใช้ครู + token, ห้อง, backup, รหัสฉุกเฉิน, สวิตช์โมดูล
/// ไฟล์ core.db (M0-1, 2026-11-10: แยกจาก AppDbContext เดิม - 1 โมดูล = 1 DbContext = 1 ไฟล์ .db)
/// ข้ามโมดูลอ้างกันด้วย ID ธรรมดา ห้ามมี FK ข้ามไฟล์ - ดู Data/DbModules.cs
/// </summary>
public class CoreDbContext : DbContext
{
    public CoreDbContext(DbContextOptions<CoreDbContext> options) : base(options)
    {
    }

    public DbSet<Rule> Rules => Set<Rule>();

    public DbSet<ClientMachine> ClientMachines => Set<ClientMachine>();

    public DbSet<LogEntry> LogEntries => Set<LogEntry>();

    public DbSet<GlobalState> GlobalStates => Set<GlobalState>();

    public DbSet<AdminUser> AdminUsers => Set<AdminUser>();

    public DbSet<AuthToken> AuthTokens => Set<AuthToken>();

    public DbSet<ClientCommand> ClientCommands => Set<ClientCommand>();

    public DbSet<RuleOverride> RuleOverrides => Set<RuleOverride>();

    public DbSet<ProgramVerdict> ProgramVerdicts => Set<ProgramVerdict>();

    public DbSet<Room> Rooms => Set<Room>();

    public DbSet<BackupSettings> BackupSettings => Set<BackupSettings>();

    public DbSet<EmergencyCodeSettings> EmergencyCodeSettings => Set<EmergencyCodeSettings>();

    public DbSet<EmergencyCodeUsage> EmergencyCodeUsages => Set<EmergencyCodeUsage>();

    public DbSet<ModuleSwitch> ModuleSwitches => Set<ModuleSwitch>();

    /// <summary>ค่าตั้งเมนูต่อบัญชี (M0-3) - กลุ่มที่พับไว้</summary>
    public DbSet<AdminUiPref> AdminUiPrefs => Set<AdminUiPref>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // สวิตช์โมดูล: ไม่มีแถว = เปิด (ค่าเริ่มต้นเปิดทุกโมดูล) - Key (string) เป็น PK
        modelBuilder.Entity<ModuleSwitch>().HasKey(m => m.Key);

        // ค่าตั้งเมนูต่อบัญชี (M0-3): AdminUserId เป็น PK เอง (ไม่ auto-increment) หนึ่งแถวต่อบัญชี
        modelBuilder.Entity<AdminUiPref>().HasKey(p => p.AdminUserId);
        modelBuilder.Entity<AdminUiPref>().Property(p => p.AdminUserId).ValueGeneratedNever();

        // ClientGuid ต้องไม่ซ้ำกัน - ใช้ระบุตัวตนเครื่อง client
        modelBuilder.Entity<ClientMachine>()
            .HasIndex(c => c.ClientGuid)
            .IsUnique();

        // Username ต้องไม่ซ้ำกัน
        modelBuilder.Entity<AdminUser>()
            .HasIndex(u => u.Username)
            .IsUnique();

        // ค่า default ของคอลัมน์ใหม่ (WP4, 2026-10-30) ต้องระบุตรงนี้เพื่อให้ migration เพิ่มคอลัมน์แบบ
        // NOT NULL ลงบน DB เก่าที่มีข้อมูลอยู่แล้วได้โดยไม่พัง (SQLite ต้องมี default ถ้าคอลัมน์ไม่ nullable)
        // - Role default Admin: บัญชีเดิมทุกบัญชีต้องไม่โดนล็อกออกจากระบบ
        // - DisplayName default "" แล้ว migration (Up()) ค่อย backfill เป็น Username ทีหลังด้วย SQL ตรงๆ
        modelBuilder.Entity<AdminUser>()
            .Property(u => u.Role)
            .HasDefaultValue(AdminRole.Admin);

        modelBuilder.Entity<AdminUser>()
            .Property(u => u.DisplayName)
            .HasDefaultValue(string.Empty);

        // Token ต้องไม่ซ้ำกัน และ query หา token ได้เร็ว
        modelBuilder.Entity<AuthToken>()
            .HasIndex(t => t.Token)
            .IsUnique();

        // ทำ index ให้ query log ตาม client + เวลาได้เร็ว (จะมี log เยอะสุดในบรรดา table ทั้งหมด)
        modelBuilder.Entity<LogEntry>()
            .HasIndex(l => new { l.ClientGuid, l.Timestamp });

        // ทำ index ให้ query pending command ตาม client ได้เร็ว (ใช้ทุกครั้งที่ poll)
        modelBuilder.Entity<ClientCommand>()
            .HasIndex(c => new { c.ClientGuid, c.Status });

        // (ClientGuid, RuleId) ต้องไม่ซ้ำกัน - override หนึ่งแถวต่อ (กฎ x เครื่อง) เท่านั้น (upsert
        // semantics ไม่ใช่ history) เรียง ClientGuid ไว้หน้าเพราะ query หลักคือ "ดึง override
        // ทั้งหมดของเครื่องนี้" (ทุกครั้งที่ poll) - ให้ index ตัวเดียวใช้ได้ทั้ง unique constraint
        // และ lookup เร็วโดยไม่ต้องมี index แยก
        modelBuilder.Entity<RuleOverride>()
            .HasIndex(o => new { o.ClientGuid, o.RuleId })
            .IsUnique();

        // Console ดึงสถานะทั้งชุดด้วย BatchId (GET /api/commands/batch/{batchId}) ทุกๆ 2 วิ
        // ระหว่างที่หน้า report เปิดอยู่ - ต้องมี index ไม่งั้นเป็น full table scan บนตารางที่
        // โตขึ้นเรื่อยๆ ทุกครั้งที่ครูสั่ง action
        modelBuilder.Entity<ClientCommand>()
            .HasIndex(c => c.BatchId);

        // CommandResultTimeoutService สแกนหา command ที่ยังไม่มีผลจริงกลับมาทุก 5 วิ - query
        // ด้วย ExecutionStatus + CreatedAt ตรงๆ
        modelBuilder.Entity<ClientCommand>()
            .HasIndex(c => new { c.ExecutionStatus, c.CreatedAt });

        // Sha256 คือ key จริงของตารางนี้ (Id เป็นแค่ surrogate) - ทุก lookup จาก /api/classify
        // ค้นด้วยค่านี้ และการมีสองแถวสำหรับไฟล์เดียวกันจะทำให้ครูตัดสินซ้ำซ้อนโดยไม่รู้ตัว
        modelBuilder.Entity<ProgramVerdict>()
            .HasIndex(v => v.Sha256)
            .IsUnique();

        // คิวตรวจสอบของครูเรียงตาม "เจอบ่อยแค่ไหน" - query หลักคือ Action == Flag เรียงตาม
        // SightingCount ซึ่งเป็นตารางที่จะโตเรื่อยๆ ตามจำนวนโปรแกรมที่เคยเจอทั้งห้อง
        modelBuilder.Entity<ProgramVerdict>()
            .HasIndex(v => new { v.Action, v.SightingCount });

        // ชื่อห้องต้องไม่ซ้ำกัน (WP3, 2026-10-30) - ป้องกันครูสร้างห้อง "ห้องคอม 1" สองรอบโดยไม่ตั้งใจ
        // เหมือนกับ index อื่นข้างบนทั้งหมดในกลุ่มนี้
        modelBuilder.Entity<Room>()
            .HasIndex(r => r.Name)
            .IsUnique();

        // query หลักของ GET /api/clients?roomId= (ดู ClientEndpoints.cs) - เครื่อง 40 ตัวไม่จำเป็นต้องมี
        // index จริงจังขนาดนี้ แต่ทำไว้ให้ตรงกับ pattern เดียวกับ index อื่นๆ ของ ClientMachine/ClientCommand
        modelBuilder.Entity<ClientMachine>()
            .HasIndex(c => c.RoomId);

        // กฎรายห้อง (WP2-3, 2026-10-31) - /api/poll กรองทั้ง Rules และ WebsiteRules ด้วย RoomId ทุกรอบ
        // poll ของทั้ง 40 เครื่อง เหตุผลเดียวกับ index ของ ClientMachine.RoomId ข้างบน
        modelBuilder.Entity<Rule>()
            .HasIndex(r => r.RoomId);

        // ประวัติการใช้รหัสฉุกเฉิน (WP3-4, 2026-10-31) - หน้าตั้งค่าแสดง "ล่าสุด" + "ดูทั้งหมด" เรียงตามเวลาเสมอ
        modelBuilder.Entity<EmergencyCodeUsage>()
            .HasIndex(u => u.UsedAtUtc);

        // Seed ค่าเริ่มต้นของ GlobalState ให้มี row เดียวเสมอ (Id = 1, เปิดใช้งานเป็นค่าเริ่มต้น)
        // สำคัญ: ต้องใช้ค่า DateTime แบบ fixed/static เท่านั้น ห้ามใช้ DateTime.UtcNow หรือ
        // Guid.NewGuid() ใน HasData() เด็ดขาด เพราะ EF Core จะมองว่า model "ไม่นิ่ง" แล้ว throw
        // PendingModelChangesWarning ตอน Migrate() ทำงาน
        modelBuilder.Entity<GlobalState>().HasData(
            new GlobalState { Id = 1, IsEnabled = true, Note = "Default state", UpdatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) }
        );

        // Seed ค่าเริ่มต้นของ BackupSettings (WP3-1, 2026-10-31) - แถว Id=1 ต้องมีเสมอตั้งแต่ DB ใหม่
        modelBuilder.Entity<BackupSettings>().HasData(
            new BackupSettings { Id = 1, UpdatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) }
        );
    }
}
