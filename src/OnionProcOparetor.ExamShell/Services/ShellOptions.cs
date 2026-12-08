namespace OnionProcOparetor.ExamShell.Services;

/// <summary>
/// อาร์กิวเมนต์บรรทัดคำสั่งของ Exam Shell · โหมดใช้งานจริง AgentTray เรียกแบบไม่มี arg เลย
/// (GUID/Server อ่านจาก Agent + registry เอง) ส่วนด้านล่างเป็นธง dev/ทดสอบทั้งหมด:
///   --server URL     บังคับใช้ Server ตัวนี้ (ไม่ถาม Agent/appsettings)
///   --guid GUID      บังคับ client GUID (ไม่อ่านจาก Agent/registry)
///   --machine NAME   ชื่อเครื่องที่โชว์ (ค่าเริ่มต้น Environment.MachineName)
///   --agent URL      Agent local API (ค่าเริ่มต้น http://localhost:8788) ใช้กับ /status และยกมือ
///   --windowed       หน้าต่างธรรมดา 1280x720 ไม่เต็มจอ/ไม่ topmost/ปิดได้ (กัน dev ติดจอ)
///   --shot DIR       โฟลเดอร์เก็บภาพหน้าจอ (RenderTargetBitmap ในแอป) ใช้คู่กับ --script
///   --script "a;b"   สคริปต์อัตโนมัติ (ดู ShellWindow.Automation.cs) สำหรับทดสอบโดยไม่ต้องใช้เมาส์/คีย์บอร์ด
///   --multi          อนุญาตหลาย instance (ทดสอบเท่านั้น)
///   --clock-skew S   จำลองนาฬิกาเครื่องเพี้ยน S วินาที (ทดสอบนาฬิกานับถอยหลังที่ต้องตรงกันทุกเครื่อง)
///   --preview        สร้างหน้าสอบตัวอย่างทุกกรณีโดยไม่ต่อ Server แล้วจับภาพลง --shot DIR
/// </summary>
public sealed class ShellOptions
{
    public string? Server { get; private set; }
    public string? Guid { get; private set; }
    public string? MachineName { get; private set; }
    public string AgentUrl { get; private set; } = "http://localhost:8788";
    public bool Windowed { get; private set; }
    public string? ShotDir { get; private set; }
    public string? Script { get; private set; }
    public bool Multi { get; private set; }
    /// <summary>ทดสอบ: จำลองนาฬิกาเครื่องเพี้ยน (วินาที) - ดู SkewedClockSource</summary>
    public double ClockSkewSeconds { get; private set; }
    /// <summary>ทดสอบ: ไม่ต่อ Server - สร้างหน้าสอบตัวอย่างทุกกรณี (q0..q12) แล้วจับภาพลง --shot DIR</summary>
    public bool Preview { get; private set; }
    /// <summary>ทดสอบ (DEBUG): --size 1920x1080 กำหนดขนาดหน้าต่างตอน --windowed (ใช้ถ่ายภาพหลายความละเอียด)</summary>
    public (int W, int H)? Size { get; private set; }
    /// <summary>ทดสอบ (DEBUG): --offscreen วางหน้าต่าง --windowed นอกจอ (RenderTargetBitmap ยังเรนเดอร์ได้) ไม่รบกวนจอจริง</summary>
    public bool Offscreen { get; private set; }

    public static ShellOptions Parse(string[] args)
    {
        var o = new ShellOptions();
        for (var i = 0; i < args.Length; i++)
        {
            string? Next() => i + 1 < args.Length ? args[++i] : null;
            switch (args[i].ToLowerInvariant())
            {
                case "--server": o.Server = Next(); break;
                case "--guid": o.Guid = Next(); break;
                case "--machine": o.MachineName = Next(); break;
                case "--agent": o.AgentUrl = Next() ?? o.AgentUrl; break;
                case "--windowed": o.Windowed = true; break;
                case "--shot": o.ShotDir = Next(); break;
                case "--script": o.Script = Next(); break;
                case "--multi": o.Multi = true; break;
                case "--clock-skew": double.TryParse(Next(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var sk); o.ClockSkewSeconds = sk; break;
                case "--preview": o.Preview = true; break;
#if DEBUG
                case "--size": { var sz = (Next() ?? "").Split('x'); if (sz.Length == 2 && int.TryParse(sz[0], out var sw) && int.TryParse(sz[1], out var sh)) o.Size = (sw, sh); break; }
                case "--offscreen": o.Offscreen = true; break;
#endif
            }
        }
        return o;
    }
}
