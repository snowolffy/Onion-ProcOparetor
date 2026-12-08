using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Models;

namespace OnionProcOparetor.Server.Data;

/// <summary>
/// เครื่องมือสอน: โปรแกรมที่เปิดได้, แจก/เก็บไฟล์
/// ไฟล์ teaching.db (M0-1, 2026-11-10: แยกจาก AppDbContext เดิม - 1 โมดูล = 1 DbContext = 1 ไฟล์ .db)
/// ข้ามโมดูลอ้างกันด้วย ID ธรรมดา ห้ามมี FK ข้ามไฟล์ - ดู Data/DbModules.cs
/// </summary>
public class TeachingDbContext : DbContext
{
    public TeachingDbContext(DbContextOptions<TeachingDbContext> options) : base(options)
    {
    }

    public DbSet<LaunchableProgram> LaunchablePrograms => Set<LaunchableProgram>();

    public DbSet<DistributedFile> DistributedFiles => Set<DistributedFile>();

    public DbSet<FileCollectionJob> FileCollectionJobs => Set<FileCollectionJob>();

    public DbSet<CollectedFile> CollectedFiles => Set<CollectedFile>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // ชื่อโปรแกรมที่เปิดได้ทั้งห้องต้องไม่ซ้ำกัน (WP4-1, 2026-11-01) - เหตุผลเดียวกับ Room.Name ข้างบน
        modelBuilder.Entity<LaunchableProgram>()
            .HasIndex(p => p.Name)
            .IsUnique();

        // แจก/เก็บไฟล์ (WP4-3, 2026-11-01) - มีได้แค่ 1 แถวต่อ (JobId, ClientGuid) เท่านั้น (ส่งซ้ำทับของ
        // เดิม - ดู doc comment บน Models/CollectedFile.cs และ FileTransferEndpoints POST .../upload)
        modelBuilder.Entity<CollectedFile>()
            .HasIndex(f => new { f.JobId, f.ClientGuid })
            .IsUnique();
    }
}
