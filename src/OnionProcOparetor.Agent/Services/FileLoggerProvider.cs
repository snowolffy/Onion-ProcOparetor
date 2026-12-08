namespace OnionProcOparetor.Agent.Services;

/// <summary>
/// Logger provider เขียนไฟล์ตรงๆ เสริมจาก console/debug/eventlog provider ปกติของ host
/// จำเป็นเพราะตอนรันเป็น Windows Service (ไม่มี console attach) log ทาง console จะหายไปเงียบๆ
/// ถ้าไม่มี provider อื่นมารับ - ไฟล์นี้เปิดดูได้เสมอไม่ว่าจะรันแบบ console ตรงๆ หรือเป็น service จริง
/// </summary>
public sealed class FileLoggerProvider : ILoggerProvider
{
    private readonly object _lock = new();
    private readonly LogSink _sink;

    /// <param name="filePath">ไฟล์ log หลัก</param>
    /// <param name="reportFailure">
    /// เรียกครั้งเดียวต่อโปรเซสเมื่อเขียนไฟล์หลักไม่ได้ (P3-C1) · ค่าเริ่มต้น = startup-debug.log + Windows Event Log
    /// (ทดสอบส่ง delegate ของตัวเองเข้ามาได้ ไม่ต้องแตะ ProgramData จริง)
    /// </param>
    public FileLoggerProvider(string filePath, Action<string>? reportFailure = null)
    {
        _sink = new LogSink(filePath, _lock, reportFailure ?? DefaultReportFailure);
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir))
        {
            try { Directory.CreateDirectory(dir); } catch { /* ไปจัดการตอนเขียนจริง (มี fallback) */ }
        }
    }

    /// <summary>ไฟล์ที่ sink เขียนอยู่จริงตอนนี้ (ไฟล์หลัก หรือไฟล์สำรองถ้าหลักเขียนไม่ได้) - ไว้ทดสอบ/ตรวจ</summary>
    public string ActivePath => _sink.ActivePath;

    public ILogger CreateLogger(string categoryName) => new FileLogger(categoryName, _sink);

    public void Dispose()
    {
    }

    private static void DefaultReportFailure(string message)
    {
        try { StartupDiagnostics.WriteLine(message); } catch { }
        try
        {
            const string source = "OnionProcOparetor Agent";
            if (!System.Diagnostics.EventLog.SourceExists(source))
            {
                System.Diagnostics.EventLog.CreateEventSource(source, "Application");
            }
            System.Diagnostics.EventLog.WriteEntry(source, message, System.Diagnostics.EventLogEntryType.Warning, 4001);
        }
        catch { /* ไม่มีสิทธิ์/ไม่มี Event Log ก็ช่าง */ }
    }

    /// <summary>
    /// ตัวเขียนไฟล์ร่วมของทุก logger (P3-C1, Pilot3-2): เดิมเขียนพลาดแล้วกลืนเงียบทุกครั้ง ทำให้ COM-31 ไม่มี agent.log
    /// ใหม่เลย และไม่มีใครรู้ · ลำดับเมื่อเขียนไฟล์หลักไม่ได้:
    ///  1) ซ่อมครั้งเดียว: ปลด ReadOnly แล้วลบไฟล์เดิม (ซึ่งติดมาจาก baseline ที่ ACL/แอตทริบิวต์เพี้ยน) แล้วสร้างใหม่
    ///  2) ส่งสัญญาณ 1 ครั้ง (startup-debug.log + Event Log) พร้อมสาเหตุ
    ///  3) เขียนไฟล์สำรอง agent-{pid}-{เวลา}.log ในโฟลเดอร์เดิม → ถ้าไม่ได้ ใช้ %WINDIR%\Temp\OnionProcOparetor\agent-fallback.log
    ///  4) ลองไฟล์หลักใหม่ทุก 10 นาที (เผื่อมีคนแก้ ACL) · log ไม่ต้องรอดรีบูต (disk freeze) จึงไม่ต้องย้ายข้อมูล
    /// เปิดไฟล์ด้วย FileShare.ReadWrite|Delete เพื่อให้ admin เปิดอ่าน/ลบระหว่าง Agent รันได้
    /// </summary>
    private sealed class LogSink
    {
        private readonly string _primary;
        private readonly object _lock;
        private readonly Action<string> _report;
        private string _active;
        private bool _reported;
        private bool _repaired;
        private DateTime _nextPrimaryRetryUtc = DateTime.MinValue;
        private string? _lastFallback;

        public LogSink(string primary, object @lock, Action<string> report)
        {
            _primary = primary;
            _active = primary;
            _lock = @lock;
            _report = report;
        }

        public string ActivePath { get { lock (_lock) { return _active; } } }

        public void Write(string line)
        {
            lock (_lock)
            {
                if (_active != _primary && DateTime.UtcNow >= _nextPrimaryRetryUtc)
                {
                    _active = _primary;
                }

                if (_active == _primary)
                {
                    RotateIfNeeded(_primary);
                    var ex = TryAppend(_primary, line);
                    if (ex is null) return;

                    if (!_repaired)
                    {
                        _repaired = true;
                        TryRepair(_primary);
                        if (TryAppend(_primary, line) is null) return;
                    }

                    Report(ex);
                    _nextPrimaryRetryUtc = DateTime.UtcNow.AddMinutes(10);
                    _active = PickFallback(line);
                    return;
                }

                // อยู่บนไฟล์สำรอง - เขียนไม่ได้อีกก็หาตัวถัดไป ไม่ให้ log หายทั้งรอบ
                if (TryAppend(_active, line) is not null)
                {
                    _active = PickFallback(line);
                }
            }
        }

        private void Report(Exception ex)
        {
            if (_reported) return;
            _reported = true;
            try
            {
                _report($"FileLoggerProvider: เขียน {_primary} ไม่ได้ ({ex.GetType().Name}: {ex.Message}) - สลับไปไฟล์สำรอง");
            }
            catch { }
        }

        private string PickFallback(string line)
        {
            var dir = Path.GetDirectoryName(_primary) ?? string.Empty;
            var candidates = new List<string>();
            if (_lastFallback is not null) candidates.Add(_lastFallback);
            candidates.Add(Path.Combine(dir, $"agent-{Environment.ProcessId}-{DateTime.Now:yyyyMMdd-HHmmss}.log"));
            candidates.Add(Path.Combine(Environment.GetEnvironmentVariable("WINDIR") ?? @"C:\Windows", "Temp", "OnionProcOparetor", "agent-fallback.log"));
            foreach (var c in candidates)
            {
                if (TryAppend(c, line) is null)
                {
                    _lastFallback = c;
                    return c;
                }
            }
            return _primary; // ไม่มีที่เขียนเลย - ลองหลักใหม่รอบหน้า (ปล่อยผ่านเงียบ ไม่ให้ Agent พัง)
        }

        private static Exception? TryAppend(string path, string line)
        {
            try
            {
                var dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
                using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete);
                using var w = new StreamWriter(fs, new System.Text.UTF8Encoding(false));
                w.WriteLine(line);
                return null;
            }
            catch (Exception ex)
            {
                return ex;
            }
        }

        private static void TryRepair(string path)
        {
            try
            {
                if (!File.Exists(path)) return;
                try { File.SetAttributes(path, FileAttributes.Normal); } catch { }
                File.Delete(path);
            }
            catch { /* ซ่อมไม่ได้ - ไปทางไฟล์สำรอง */ }
        }

        /// <summary>
        /// ตัดไฟล์ log เมื่อโตเกินเพดาน แล้วเก็บไฟล์ก่อนหน้าไว้ 1 รุ่น (.1) (2026-08-31)
        /// log พวกนี้ใช้ debug ปัญหาที่เพิ่งเกิด ไม่ใช่ audit trail (audit trail จริงอยู่ที่ Activity Log ใน DB)
        /// เรียกใต้ lock เดียวกับที่เขียนไฟล์เสมอ
        /// </summary>
        private static void RotateIfNeeded(string filePath)
        {
            const long MaxBytes = 8 * 1024 * 1024;

            try
            {
                var info = new FileInfo(filePath);
                if (!info.Exists || info.Length < MaxBytes)
                {
                    return;
                }

                var previous = filePath + ".1";
                if (File.Exists(previous))
                {
                    File.Delete(previous);
                }
                File.Move(filePath, previous);
            }
            catch
            {
                // rotate ไม่ได้ (ไฟล์ถูก lock) - เขียนต่อลงไฟล์เดิมดีกว่าทิ้ง log ทั้งรอบ
            }
        }
    }

    private sealed class FileLogger : ILogger
    {
        private readonly string _categoryName;
        private readonly LogSink _sink;

        public FileLogger(string categoryName, LogSink sink)
        {
            _categoryName = categoryName;
            _sink = sink;
        }

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => logLevel != LogLevel.None;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (!IsEnabled(logLevel))
            {
                return;
            }

            try
            {
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} [{logLevel}] {_categoryName}: {formatter(state, exception)}";
                if (exception is not null)
                {
                    line += Environment.NewLine + exception;
                }
                _sink.Write(line);
            }
            catch
            {
                // log ต้องไม่ทำให้ agent ทำงานหลักพัง
            }
        }
    }
}
