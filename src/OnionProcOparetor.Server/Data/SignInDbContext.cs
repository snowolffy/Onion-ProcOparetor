using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Models;

namespace OnionProcOparetor.Server.Data;

/// <summary>
/// Sign-in: นักเรียน, session, ตั้งค่า Sign-in
/// ไฟล์ signin.db (M0-1, 2026-11-10: แยกจาก AppDbContext เดิม - 1 โมดูล = 1 DbContext = 1 ไฟล์ .db)
/// ข้ามโมดูลอ้างกันด้วย ID ธรรมดา ห้ามมี FK ข้ามไฟล์ - ดู Data/DbModules.cs
/// </summary>
public class SignInDbContext : DbContext
{
    public SignInDbContext(DbContextOptions<SignInDbContext> options) : base(options)
    {
    }

    public DbSet<Student> Students => Set<Student>();

    public DbSet<StudentSession> StudentSessions => Set<StudentSession>();

    public DbSet<Models.SignInSettings> SignInSettings => Set<Models.SignInSettings>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // รหัสนักเรียนต้องไม่ซ้ำกัน (WP3-1, 2026-10-31) - ใช้ login ได้เหมือน Username ของ AdminUser ข้างบน
        modelBuilder.Entity<Student>()
            .HasIndex(s => s.StudentCode)
            .IsUnique();

        // เมลโรงเรียนต้องไม่ซ้ำกัน "ถ้ามี" - filtered unique index เพราะไม่ใช่นักเรียนทุกคนมีเมล (nullable)
        // SQLite ถือว่า NULL ทุกแถวไม่เท่ากัน (ปกติของ unique index อยู่แล้ว) แต่ใส่ HasFilter ไว้ชัดเจน
        // กันกรณีอนาคตเปลี่ยนไปใช้ provider อื่นที่พฤติกรรมต่างกัน
        modelBuilder.Entity<Student>()
            .HasIndex(s => s.SchoolEmail)
            .IsUnique()
            .HasFilter("[SchoolEmail] IS NOT NULL");

        // query หลัก: Roster ค้นด้วยชั้น/ห้องเรียน (nf-roster ฝั่งซ้าย) + Console ประวัติ "ห้องเรียนของนักเรียน"
        modelBuilder.Entity<Student>()
            .HasIndex(s => s.ClassName);

        // query หลักของ "มี session เปิดอยู่ไหมบนเครื่องนี้" (ทุกครั้งที่ login/poll ต้องเช็ค) - EndedAt ==
        // null คือ session ที่ยังเปิดอยู่ มีได้แถวเดียวต่อ ClientGuid ในเวลาเดียวกัน (บังคับที่ endpoint)
        modelBuilder.Entity<StudentSession>()
            .HasIndex(s => new { s.ClientGuid, s.EndedAt });

        // query หลักของ "นักเรียนคนนี้ login อยู่เครื่องไหนอยู่ไหม" (กติกาบัญชีเดียวหลายเครื่อง - ต้องหาทุก
        // session ที่เปิดอยู่ของนักเรียนคนนี้ก่อนยอม login เครื่องใหม่)
        modelBuilder.Entity<StudentSession>()
            .HasIndex(s => new { s.StudentId, s.EndedAt });

        // ประวัติการใช้เครื่อง (nf-attendance) กรองตามช่วงเวลาเป็นหลักเสมอ
        modelBuilder.Entity<StudentSession>()
            .HasIndex(s => s.StartedAt);

        // Seed ค่าเริ่มต้นของ SignInSettings (WP3-1, 2026-10-31) - เหตุผลเดียวกับ GlobalState
        // ข้างบน (ต้องมีแถว Id=1 เสมอตั้งแต่ DB ใหม่ที่สุด ไม่ต้องมี GetOrCreate ที่จุดอ่านทุกจุด)
        modelBuilder.Entity<Models.SignInSettings>().HasData(
            new Models.SignInSettings { Id = 1, UpdatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc) }
        );
    }
}
