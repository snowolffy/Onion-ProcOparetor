using System.Diagnostics;

namespace OnionProcOparetor.ExamShell.Services;

/// <summary>แหล่งเวลาของเครื่อง (แยกเป็น interface เพื่อให้ทดสอบจำลองนาฬิกาเครื่องเพี้ยนได้ · ดู --clock-skew)</summary>
public interface IClockSource
{
    /// <summary>ตัวนับเวลา monotonic (Stopwatch) - ไม่ถูกกระทบเมื่อผู้ใช้ปรับเวลาเครื่อง</summary>
    long Timestamp { get; }
    long Frequency { get; }
    /// <summary>เวลาติดผนังของเครื่อง (UTC) - เชื่อไม่ได้ ใช้โชว์/ล็อกเท่านั้น ห้ามใช้คำนวณเวลาสอบ</summary>
    DateTime WallUtcNow { get; }
}

public sealed class SystemClockSource : IClockSource
{
    public long Timestamp => Stopwatch.GetTimestamp();
    public long Frequency => Stopwatch.Frequency;
    public DateTime WallUtcNow => DateTime.UtcNow;
}

/// <summary>จำลองเครื่องที่นาฬิกาเพี้ยน: เวลาติดผนังเลื่อน skew วินาที และจุดเริ่มของตัวนับ monotonic ถูกเลื่อนไปไกลๆ (ทดสอบเท่านั้น)</summary>
public sealed class SkewedClockSource : IClockSource
{
    private readonly TimeSpan _skew;
    private readonly long _monoShift;
    public SkewedClockSource(double skewSeconds)
    {
        _skew = TimeSpan.FromSeconds(skewSeconds);
        _monoShift = Stopwatch.Frequency * 86400L * 3;   // เลื่อนตัวนับไป 3 วัน - ถ้าโค้ดไปพึ่งค่า absolute จะเพี้ยนทันที
    }
    public long Timestamp => Stopwatch.GetTimestamp() + _monoShift;
    public long Frequency => Stopwatch.Frequency;
    public DateTime WallUtcNow => DateTime.UtcNow + _skew;
}

/// <summary>
/// นาฬิกาอ้างอิงเวลา Server (P2-E7 · ทุกเครื่องต้องเห็นเวลาเหลือเท่ากัน)
///
/// หลักการ (เหมือน NTP): ทุกครั้งที่ถาม Server วัดเวลาส่ง/รับด้วย Stopwatch ได้ RTT · เวลา Server ณ ตอนรับ ≈ serverNow + RTT/2
/// แล้วเก็บ offset = (เวลา Server ณ ตอนรับ) − (ค่า monotonic ณ ตอนรับ) ซึ่งคงที่ตลอดเวลาที่นาฬิกาเครื่องเดินปกติ
/// เก็บ 10 ตัวอย่างล่าสุด เลือกตัวที่ RTT ต่ำสุด (ตัวที่เส้นทางสมมาตรที่สุด/คลาดเคลื่อนน้อยสุด) · อัปเดตทุก poll
/// ระหว่าง poll เดินต่อด้วย Stopwatch เท่านั้น - ไม่แตะ DateTime.Now/UtcNow ที่ผู้ใช้ปรับเองได้
/// Server ยังเป็นคนตัดสินหมดเวลาเสมอ ตัวนี้ใช้โชว์นับถอยหลัง
/// </summary>
public static class ExamClock
{
    private const int MaxSamples = 10;
    private readonly record struct Sample(long RttTicks, long OffsetTicks);

    private static readonly object Lock = new();
    private static readonly List<Sample> Samples = new();
    private static long _bestOffset;
    private static long _bestRtt = long.MaxValue;
    private static bool _synced;

    public static IClockSource Source { get; set; } = new SystemClockSource();
    public static bool Synced => _synced;
    /// <summary>RTT (มิลลิวินาที) ของตัวอย่างที่ใช้อยู่ - ไว้ล็อก/วินิจฉัย</summary>
    public static double BestRttMs => _synced ? _bestRtt / 10000.0 : -1;
    public static int SampleCount { get { lock (Lock) return Samples.Count; } }
    /// <summary>offset ที่ใช้ (ms) = เวลา Server − เวลาติดผนังเครื่อง (ใช้ดูว่าเครื่องเพี้ยนเท่าไร)</summary>
    public static double WallSkewMs => _synced ? (new DateTime(_bestOffset + MonoTicks, DateTimeKind.Utc) - Source.WallUtcNow).TotalMilliseconds : 0;

    /// <summary>ค่า monotonic เป็นหน่วย 100 ns (เท่า DateTime tick)</summary>
    public static long MonoTicks => ToTicks(Source.Timestamp);
    private static long ToTicks(long ts) => (long)((double)ts * 10_000_000.0 / Source.Frequency);

    /// <summary>เวลา monotonic ณ ตอนจะส่งคำขอ (ใช้คู่กับ AddSample)</summary>
    public static long Stamp() => Source.Timestamp;

    /// <summary>ตัวอย่างจากการถามเวลา Server หนึ่งครั้ง · sendTs/recvTs = ค่าจาก Stamp() ก่อนส่ง/หลังรับ</summary>
    public static void AddSample(DateTime serverNowUtc, long sendTs, long recvTs)
    {
        var rtt = Math.Max(0, ToTicks(recvTs) - ToTicks(sendTs));
        var serverAtRecv = Utc(serverNowUtc).Ticks + rtt / 2;
        Add(new Sample(rtt, serverAtRecv - ToTicks(recvTs)));
    }

    /// <summary>ทางสำรอง: ได้ serverNowUtc มาโดยไม่รู้ RTT (จาก identify/questions) - ใช้ก็ต่อเมื่อยังไม่มีตัวอย่างจริง (ตัวอย่างจริง RTT ต่ำกว่าเสมอ)</summary>
    public static void Sync(DateTime serverNowUtc)
    {
        lock (Lock) { if (Samples.Any(s => s.RttTicks < TimeSpan.FromSeconds(30).Ticks)) return; }
        Add(new Sample(TimeSpan.FromSeconds(30).Ticks, Utc(serverNowUtc).Ticks - MonoTicks));
    }

    private static void Add(Sample s)
    {
        lock (Lock)
        {
            Samples.Add(s);
            if (Samples.Count > MaxSamples) Samples.RemoveAt(0);
            // RTT ต่ำสุด · เท่ากันเอาตัวใหม่กว่า
            var best = Samples[0];
            foreach (var x in Samples) if (x.RttTicks <= best.RttTicks) best = x;
            _bestOffset = best.OffsetTicks;
            _bestRtt = best.RttTicks;
            _synced = true;
        }
    }

    /// <summary>เวลา Server ตอนนี้ (UTC) = offset + monotonic</summary>
    public static DateTime NowUtc => new(_bestOffset + MonoTicks, DateTimeKind.Utc);

    /// <summary>เวลาติดผนังของเครื่อง (อาจเพี้ยน) - สำหรับโชว์เท่านั้น</summary>
    public static DateTime WallLocalNow => Source.WallUtcNow.ToLocalTime();

    /// <summary>บังคับ Kind=Utc (JSON ที่ไม่มี Z จะมาเป็น Unspecified)</summary>
    public static DateTime Utc(DateTime dt) =>
        dt.Kind == DateTimeKind.Utc ? dt : DateTime.SpecifyKind(dt, DateTimeKind.Utc);

    /// <summary>วินาทีที่เหลือแบบที่ทุกเครื่องต้องโชว์เท่ากัน: ปัดขึ้น (ceil) · ไม่ติดลบ</summary>
    public static int RemainingSeconds(DateTime endsAtUtc, out TimeSpan remaining)
    {
        remaining = endsAtUtc - NowUtc;
        return remaining <= TimeSpan.Zero ? 0 : (int)Math.Ceiling(remaining.TotalSeconds);
    }
}
