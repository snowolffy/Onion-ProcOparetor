using Microsoft.EntityFrameworkCore;
using OnionProcOparetor.Server.Models;

namespace OnionProcOparetor.Server.Data;

/// <summary>
/// Website: กฎเว็บ, แหล่งรายการ, hardening, ชุด Allow-list, ประวัติเว็บ
/// ไฟล์ website.db (M0-1, 2026-11-10: แยกจาก AppDbContext เดิม - 1 โมดูล = 1 DbContext = 1 ไฟล์ .db)
/// ข้ามโมดูลอ้างกันด้วย ID ธรรมดา ห้ามมี FK ข้ามไฟล์ - ดู Data/DbModules.cs
/// </summary>
public class WebsiteDbContext : DbContext
{
    public WebsiteDbContext(DbContextOptions<WebsiteDbContext> options) : base(options)
    {
    }

    public DbSet<WebsiteRule> WebsiteRules => Set<WebsiteRule>();

    public DbSet<WebsiteCatalogSource> WebsiteCatalogSources => Set<WebsiteCatalogSource>();

    public DbSet<BrowserHardeningSettings> BrowserHardeningSettings => Set<BrowserHardeningSettings>();

    public DbSet<AllowListPreset> AllowListPresets => Set<AllowListPreset>();

    public DbSet<AllowListPresetDomain> AllowListPresetDomains => Set<AllowListPresetDomain>();

    public DbSet<WebVisit> WebVisits => Set<WebVisit>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // UrlPattern ต้องไม่ซ้ำกัน (2026-09-12) - เดิมไม่มีอะไรกันเลย ทั้ง bulk-add และ
        // WebsiteCatalogSyncer เช็คซ้ำเองตอน insert อยู่แล้ว แต่ยังเผื่อไว้เป็นเกราะชั้นสุดท้ายกัน
        // race condition เหมือนกับ Username/ClientGuid/Token ข้างบน
        modelBuilder.Entity<WebsiteRule>()
            .HasIndex(r => r.UrlPattern)
            .IsUnique();

        modelBuilder.Entity<WebsiteRule>()
            .HasIndex(r => r.RoomId);

        // โดเมนของชุด Allow-list (WP2-2, 2026-10-31) - query หลักคือ "โดเมนทั้งหมดของชุดนี้" ทุกครั้งที่
        // แก้ชุดในหน้า Website Control และทุกครั้งที่ประกอบ allow-list ตอนเปิด/poll โหมดสอบ
        modelBuilder.Entity<AllowListPresetDomain>()
            .HasIndex(d => d.PresetId);


        // ประวัติเว็บ (WP2-4, 2026-10-31) - หน้า "ประวัติเว็บ" กรองตามช่วงเวลาเป็นหลักเสมอ (เหมือน
        // StudentSession ข้างบน) และ cleanup (MainDbRetentionService) ก็ scan ด้วยคอลัมน์เดียวกัน
        modelBuilder.Entity<WebVisit>()
            .HasIndex(v => v.VisitedAt);

        // query หลักของ /api/web-visits/top-domains (GroupBy Domain) + ตัวกรองโดเมนในหน้าประวัติเว็บ
        modelBuilder.Entity<WebVisit>()
            .HasIndex(v => v.Domain);

        // เผื่อ query ประวัติของเครื่องเดียวเจาะจง (ยังไม่มี UI ใช้ตรงนี้ในรอบแรก แต่ pattern เดียวกับ
        // LogEntry.(ClientGuid, Timestamp) ข้างบน - เครื่อง 40 ตัวจะมี WebVisit มากกว่าตารางอื่นๆ ทั้งหมด
        // รวมกันในระยะยาว)
        modelBuilder.Entity<WebVisit>()
            .HasIndex(v => new { v.ClientGuid, v.VisitedAt });

        // Seed ค่าเริ่มต้นของ BrowserHardeningSettings (WP2-1, 2026-10-31) - เหตุผล DateTime คงที่
        // เดียวกับ GlobalState ข้างบน (ห้าม DateTime.UtcNow/Guid.NewGuid() ใน HasData)
        // ค่า default ตรงกับ wireframe con-website.dc.html: 4 ข้อแรกเปิดไว้ก่อน, "บล็อกเบราว์เซอร์อื่น" ปิดไว้
        modelBuilder.Entity<BrowserHardeningSettings>().HasData(
            new BrowserHardeningSettings
            {
                Id = 1,
                BlockExtensions = true,
                BlockGuestAndIncognito = true,
                BlockDevTools = true,
                LockDnsAndProxy = true,
                BlockOtherBrowsers = false,
                UpdatedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            }
        );

        // ---- ชุด Allow-list สำเร็จรูป (WP2-2, 2026-10-31) ----
        // Id ของทั้ง Preset และ Domain ต้องตั้งตรงๆ (ไม่ปล่อยให้ EF auto-increment เอง) เพราะ HasData
        // ต้องระบุ key ที่แน่นอนเสมอ - เหตุผล DateTime คงที่เดียวกับ seed อื่นๆ ข้างบน (ห้าม
        // DateTime.UtcNow ใน HasData ไม่งั้น EF มองว่า model ไม่นิ่งแล้ว throw PendingModelChangesWarning)
        //
        // รายชื่อโดเมนประกอบนี้เป็น best-effort จากการอ่านเอกสาร/สังเกตการใช้งานจริงของแต่ละบริการ
        // (ไม่มีเครื่องมือ browser ให้ทดสอบจริงตอนเขียน WP นี้ - ดู docs/roadmap.md WP2-2 "เกณฑ์เสร็จ"
        // ที่ระบุไว้ตรงๆ ว่าต้องทดสอบเปิดเว็บจริงในแล็บ) ครู/Admin แก้เพิ่ม/ลบโดเมนได้เองที่ Website
        // Control › ชุด Allow-list ถ้าเจอว่าเปิดไม่ครบ
        var seedTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        modelBuilder.Entity<AllowListPreset>().HasData(
            new AllowListPreset { Id = 1, Name = "Google Forms", IsBuiltIn = true, CreatedAt = seedTime, UpdatedAt = seedTime },
            new AllowListPreset { Id = 2, Name = "Google Classroom", IsBuiltIn = true, CreatedAt = seedTime, UpdatedAt = seedTime },
            new AllowListPreset { Id = 3, Name = "Quizizz / Wayground", IsBuiltIn = true, CreatedAt = seedTime, UpdatedAt = seedTime },
            new AllowListPreset { Id = 4, Name = "Kahoot", IsBuiltIn = true, CreatedAt = seedTime, UpdatedAt = seedTime },
            new AllowListPreset { Id = 5, Name = "Scratch", IsBuiltIn = true, CreatedAt = seedTime, UpdatedAt = seedTime },
            new AllowListPreset { Id = 6, Name = "Canva", IsBuiltIn = true, CreatedAt = seedTime, UpdatedAt = seedTime }
        );

        modelBuilder.Entity<AllowListPresetDomain>().HasData(
            // Google Forms (7 โดเมน - ตรงกับ wireframe con-website-allow.dc.html)
            new AllowListPresetDomain { Id = 1, PresetId = 1, Domain = "docs.google.com" },
            new AllowListPresetDomain { Id = 2, PresetId = 1, Domain = "forms.gle" },
            new AllowListPresetDomain { Id = 3, PresetId = 1, Domain = "accounts.google.com" },
            new AllowListPresetDomain { Id = 4, PresetId = 1, Domain = "ssl.gstatic.com" },
            new AllowListPresetDomain { Id = 5, PresetId = 1, Domain = "www.gstatic.com" },
            new AllowListPresetDomain { Id = 6, PresetId = 1, Domain = "fonts.googleapis.com" },
            new AllowListPresetDomain { Id = 7, PresetId = 1, Domain = "lh3.googleusercontent.com" },

            // Google Classroom (9 โดเมน - ต่อยอดจาก Google Forms เพิ่ม classroom.google.com/drive)
            new AllowListPresetDomain { Id = 8, PresetId = 2, Domain = "classroom.google.com" },
            new AllowListPresetDomain { Id = 9, PresetId = 2, Domain = "drive.google.com" },
            new AllowListPresetDomain { Id = 10, PresetId = 2, Domain = "docs.google.com" },
            new AllowListPresetDomain { Id = 11, PresetId = 2, Domain = "accounts.google.com" },
            new AllowListPresetDomain { Id = 12, PresetId = 2, Domain = "ssl.gstatic.com" },
            new AllowListPresetDomain { Id = 13, PresetId = 2, Domain = "www.gstatic.com" },
            new AllowListPresetDomain { Id = 14, PresetId = 2, Domain = "fonts.googleapis.com" },
            new AllowListPresetDomain { Id = 15, PresetId = 2, Domain = "lh3.googleusercontent.com" },
            new AllowListPresetDomain { Id = 16, PresetId = 2, Domain = "ogs.google.com" },

            // Quizizz / Wayground (4 โดเมน - รีแบรนด์เป็น Wayground แล้วแต่โดเมนเก่ายังใช้งานอยู่)
            new AllowListPresetDomain { Id = 17, PresetId = 3, Domain = "quizizz.com" },
            new AllowListPresetDomain { Id = 18, PresetId = 3, Domain = "cdn.quizizz.com" },
            new AllowListPresetDomain { Id = 19, PresetId = 3, Domain = "wayground.com" },
            new AllowListPresetDomain { Id = 20, PresetId = 3, Domain = "cdn.wayground.com" },

            // Kahoot (3 โดเมน)
            new AllowListPresetDomain { Id = 21, PresetId = 4, Domain = "kahoot.it" },
            new AllowListPresetDomain { Id = 22, PresetId = 4, Domain = "kahoot.com" },
            new AllowListPresetDomain { Id = 23, PresetId = 4, Domain = "akamaized.net" },

            // Scratch (3 โดเมน)
            new AllowListPresetDomain { Id = 24, PresetId = 5, Domain = "scratch.mit.edu" },
            new AllowListPresetDomain { Id = 25, PresetId = 5, Domain = "assets.scratch.mit.edu" },
            new AllowListPresetDomain { Id = 26, PresetId = 5, Domain = "cdn.scratch.mit.edu" },

            // Canva (5 โดเมน)
            new AllowListPresetDomain { Id = 27, PresetId = 6, Domain = "canva.com" },
            new AllowListPresetDomain { Id = 28, PresetId = 6, Domain = "www.canva.com" },
            new AllowListPresetDomain { Id = 29, PresetId = 6, Domain = "static.canva.com" },
            new AllowListPresetDomain { Id = 30, PresetId = 6, Domain = "media-public.canva.com" },
            new AllowListPresetDomain { Id = 31, PresetId = 6, Domain = "app-api.canva.com" }
        );
    }
}
