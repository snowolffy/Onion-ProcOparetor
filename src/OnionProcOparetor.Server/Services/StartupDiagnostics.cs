namespace OnionProcOparetor.Server.Services;

/// <summary>
/// เขียน diagnostic log ตรงๆ ลงไฟล์แบบไม่พึ่ง DI/ILogger เลย ใช้เฉพาะช่วง startup
/// ก่อนที่ host จะ build เสร็จ (ตอนนั้น ILogger ยังไม่พร้อมใช้งาน) เพื่อไล่ปัญหา
/// working directory / content root ผิดตอนรันเป็น Windows Service (ไม่มี console ให้ดู)
/// </summary>
public static class StartupDiagnostics
{
    /// <summary>
    /// รากโฟลเดอร์ข้อมูลของ Server (log + cert) - ปกติ %ProgramData%\OnionProcOparetor · ตั้ง env ONION_DATA_ROOT
    /// เพื่อชี้ไปที่อื่นตอนรัน Server ทดสอบ (กัน Server ทดสอบเขียน log/ใช้ cert ปนกับ Server จริงของเครื่อง)
    /// </summary>
    public static string DataRoot { get; } =
        Environment.GetEnvironmentVariable("ONION_DATA_ROOT") is { Length: > 0 } overrideRoot
            ? overrideRoot
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "OnionProcOparetor");

    public static string LogPath { get; } = Path.Combine(DataRoot, "Server", "logs", "startup-debug.log");

    public static void WriteLine(string message)
    {
        try
        {
            var dir = Path.GetDirectoryName(LogPath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            File.AppendAllText(LogPath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {message}{Environment.NewLine}");
        }
        catch
        {
            // เขียนไม่ได้ก็ปล่อยผ่าน - ไม่ควรทำให้ service ทำงานหลักพังเพราะ log เขียนไม่ได้
        }
    }
}
