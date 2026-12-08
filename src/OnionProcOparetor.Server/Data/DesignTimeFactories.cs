using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace OnionProcOparetor.Server.Data;

// Factory สำหรับ `dotnet ef migrations add` เท่านั้น (M0-1, 2026-11-10) - ทำให้ dotnet ef ไม่ต้องรัน Program.cs
// (ซึ่งโหลด certificate/เขียน log ใต้ %ProgramData% จริงของเครื่อง) connection string เป็นไฟล์ชั่วคราวที่ไม่มีใครใช้
// ไม่เกี่ยวกับ runtime เลย สร้าง migration: dotnet ef migrations add <ชื่อ> --context <X>DbContext --output-dir Migrations/<X>
public class CoreDbContextFactory : IDesignTimeDbContextFactory<CoreDbContext>
{
    public CoreDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<CoreDbContext>().UseSqlite("Data Source=design-time-core.db").Options);
}

public class WebsiteDbContextFactory : IDesignTimeDbContextFactory<WebsiteDbContext>
{
    public WebsiteDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<WebsiteDbContext>().UseSqlite("Data Source=design-time-website.db").Options);
}

public class SignInDbContextFactory : IDesignTimeDbContextFactory<SignInDbContext>
{
    public SignInDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<SignInDbContext>().UseSqlite("Data Source=design-time-signin.db").Options);
}

public class TeachingDbContextFactory : IDesignTimeDbContextFactory<TeachingDbContext>
{
    public TeachingDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<TeachingDbContext>().UseSqlite("Data Source=design-time-teaching.db").Options);
}

public class ActivityLogDbContextFactory : IDesignTimeDbContextFactory<ActivityLogDbContext>
{
    public ActivityLogDbContext CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<ActivityLogDbContext>().UseSqlite("Data Source=design-time-activitylog.db").Options);
}
