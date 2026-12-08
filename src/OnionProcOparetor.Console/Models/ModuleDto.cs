namespace OnionProcOparetor.Console.Models;

/// <summary>แถวจาก GET /api/modules (M0-1) - ใช้สร้างเมนู sidebar</summary>
public class ModuleDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; }
}

/// <summary>แถวจาก GET /api/modules/details (M0-3, Admin เท่านั้น) - ไฟล์ DB + ขนาดของแต่ละโมดูล</summary>
public class ModuleDetailDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string? DbFile { get; set; }
    public long SizeBytes { get; set; }
}

/// <summary>ผลของ POST /api/modules/{key}/purge-data</summary>
public class PurgeModuleDataResult
{
    public string? BackupDirectory { get; set; }
    public List<string> BackupFiles { get; set; } = new();
}
