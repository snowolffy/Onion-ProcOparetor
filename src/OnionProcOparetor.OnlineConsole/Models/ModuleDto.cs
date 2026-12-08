namespace OnionProcOparetor.OnlineConsole.Models;

/// <summary>Row of GET /api/modules (M0-1) - used to build the menu.</summary>
public class ModuleDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; }
}

/// <summary>Row of GET /api/modules/details (M0-3, Admin only) - DB file + size per module.</summary>
public class ModuleDetailDto
{
    public string Key { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; }
    public string? DbFile { get; set; }
    public long SizeBytes { get; set; }
}

/// <summary>Result of POST /api/modules/{key}/purge-data.</summary>
public class PurgeModuleDataResult
{
    public string? BackupDirectory { get; set; }
    public List<string> BackupFiles { get; set; } = new();
}
