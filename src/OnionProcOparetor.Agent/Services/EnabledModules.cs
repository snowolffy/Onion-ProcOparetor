namespace OnionProcOparetor.Agent.Services;

/// <summary>
/// สวิตช์โมดูลที่ Server ส่งมาใน /api/poll (M0-4, 2026-11-10) - เก็บใน memory เท่านั้น (disk freeze)
/// null = Server เวอร์ชันเก่าที่ไม่มี field นี้ → ถือว่าเปิดทุกโมดูล (backward compatible)
/// Core เปิดเสมอ ไม่มีสวิตช์
/// </summary>
public sealed class EnabledModules
{
    public const string Website = "website";
    public const string SignIn = "signin";
    public const string Teaching = "teaching";
    public const string Exam = "exam"; // M1-2

    private readonly HashSet<string>? _keys;

    private EnabledModules(HashSet<string>? keys) => _keys = keys;

    /// <summary>ค่าเริ่มต้น/ตอน Server ไม่ส่งรายการมา = เปิดทุกโมดูล</summary>
    public static EnabledModules All { get; } = new(null);

    public static EnabledModules From(IEnumerable<string>? keys) =>
        keys is null ? All : new EnabledModules(new HashSet<string>(keys, StringComparer.OrdinalIgnoreCase));

    public bool IsEnabled(string key) => _keys is null || _keys.Contains(key);

    public bool WebsiteEnabled => IsEnabled(Website);
    public bool SignInEnabled => IsEnabled(SignIn);
    public bool TeachingEnabled => IsEnabled(Teaching);

    /// <summary>คำสั่งของโมดูลสอน - ถ้าปิดอยู่ต้องปฏิเสธ (คืนชื่อโมดูลที่เกี่ยว หรือ null ถ้าไม่ผูกกับโมดูลใด)</summary>
    public static string? ModuleOfCommand(string commandType) => commandType switch
    {
        // StopScreenBroadcast ตั้งใจไม่กั้น: คำสั่ง "หยุด/เก็บกวาด" ต้องผ่านเสมอ ไม่งั้นถ้าปิดโมดูลระหว่าง
        // กำลังส่งจอ หน้าต่างดูจอครูบนเครื่องนักเรียนจะค้างและครูสั่งหยุดไม่ได้
        "OpenUrl" or "LaunchProgram" or "DownloadFile" or "CollectFile"
            or "StartScreenBroadcast" => Teaching,
        _ => null
    };
}
