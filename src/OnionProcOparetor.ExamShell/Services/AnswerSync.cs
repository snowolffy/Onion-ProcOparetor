namespace OnionProcOparetor.ExamShell.Services;

/// <summary>
/// คิวส่งคำตอบ/ตำแหน่งขึ้น Server เบื้องหลัง (UI ไม่รอเน็ตเลย):
///  - FIFO ตัวเดียว: คำตอบของข้อ N ต้องถึง Server ก่อน "ย้ายตำแหน่งไปข้อ N+1" (โหมดห้ามย้อนเช็คตามตำแหน่ง)
///  - คำตอบข้อเดิมที่ยังไม่ได้ส่งถูกแทนที่ด้วยค่าล่าสุด (พิมพ์รัวไม่ล้นคิว) · clientSeq = เวลา unix ms ที่
///    เพิ่มเสมอ (ข้ามการรีบูต/เปิด Shell ใหม่ได้ เพราะ Server เก็บค่ามากสุดไว้)
///  - เน็ต/Server ขัดข้องชั่วคราว (ต่อไม่ได้ / 5xx / 401 / 429) = รอ 2→5 วิแล้วส่งใหม่ไม่จำกัดจำนวนครั้ง
///  - error ถาวร: time_up / attempt_finished / round_ended -> Terminal ทั้งคิว · อื่นๆ (backtrack_forbidden,
///    invalid_answer, ...) ทิ้งรายการนั้นแล้วแจ้ง Dropped
/// event ทั้งหมดยิงจากเธรดเบื้องหลัง - ฝั่ง UI ต้อง Dispatcher.BeginInvoke เอง
/// </summary>
public sealed class AnswerSync : IDisposable
{
    private abstract class Item { public long Seq; }
    private sealed class AnswerItem : Item
    {
        public int QuestionId;
        public List<int> Selected = new();
        public string? Text;
        public bool? BoolValue;
        public bool InFlight;
    }
    private sealed class PositionItem : Item { public int Index; public bool InFlight; }

    private readonly ExamApi _api;
    private readonly int _attemptId;
    private readonly List<Item> _items = new();
    private readonly object _lock = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly CancellationTokenSource _cts = new();
    private long _seq = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
    private bool _terminal;

    public AnswerSync(ExamApi api, int attemptId)
    {
        _api = api;
        _attemptId = attemptId;
        _ = Task.Run(LoopAsync);
    }

    /// <summary>ส่งสำเร็จล่าสุด (เวลาเครื่อง) - ใช้โชว์ "บันทึกแล้ว hh:mm:ss"</summary>
    public event Action<DateTime>? Saved;
    /// <summary>จำนวนรายการที่ยังค้าง (รวมที่กำลังส่ง) เปลี่ยน</summary>
    public event Action<int>? PendingChanged;
    /// <summary>true = ต่อ Server ไม่ได้อยู่ตอนนี้</summary>
    public event Action<bool>? OfflineChanged;
    /// <summary>Server ปฏิเสธถาวรทั้งคิว: time_up | attempt_finished | round_ended</summary>
    public event Action<string>? Terminal;
    /// <summary>ทิ้งรายการเพราะ Server ปฏิเสธ (code, message ไทย)</summary>
    public event Action<string, string>? Dropped;

    public int PendingCount
    {
        get { lock (_lock) return _items.Count; }
    }

    private long NextSeq() => Interlocked.Increment(ref _seq);

    public void EnqueueAnswer(QuestionState q)
    {
        lock (_lock)
        {
            if (_terminal) return;
            var existing = _items.OfType<AnswerItem>().FirstOrDefault(a => a.QuestionId == q.Dto.Id && !a.InFlight);
            if (existing is null)
            {
                existing = new AnswerItem { QuestionId = q.Dto.Id };
                _items.Add(existing);
            }
            existing.Seq = NextSeq();
            existing.Selected = new List<int>(q.Selected);
            existing.Text = q.Text;
            existing.BoolValue = q.BoolValue;
        }
        Kick();
    }

    public void EnqueuePosition(int index)
    {
        lock (_lock)
        {
            if (_terminal) return;
            // ตำแหน่งที่ยังไม่ได้ส่งอยู่ท้ายคิวพอดี = แทนที่ (กดข้ามรัวๆ) ไม่งั้นต่อท้ายเพื่อคงลำดับหลังคำตอบ
            if (_items.Count > 0 && _items[^1] is PositionItem last && !last.InFlight)
            {
                last.Index = index;
                last.Seq = NextSeq();
            }
            else
            {
                _items.Add(new PositionItem { Index = index, Seq = NextSeq() });
            }
        }
        Kick();
    }

    private void Kick()
    {
        PendingChanged?.Invoke(PendingCount);
        _signal.Release();
    }

    /// <summary>รอจนคิวว่าง (หรือหมดเวลา) - ใช้ก่อนส่งข้อสอบ/ตอนหมดเวลา · true = ว่างแล้ว</summary>
    public async Task<bool> FlushAsync(TimeSpan timeout)
    {
        var until = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < until)
        {
            lock (_lock)
            {
                if (_items.Count == 0 || _terminal) return _items.Count == 0;
            }
            await Task.Delay(100);
        }
        return PendingCount == 0;
    }

    private async Task LoopAsync()
    {
        var ct = _cts.Token;
        var wasOffline = false;
        var backoff = 2;
        try
        {
            while (!ct.IsCancellationRequested)
            {
                Item? item;
                lock (_lock)
                {
                    item = _items.FirstOrDefault();
                    if (item is AnswerItem a) a.InFlight = true;
                    else if (item is PositionItem p) p.InFlight = true;
                }
                if (item is null)
                {
                    await _signal.WaitAsync(ct);
                    continue;
                }

                var r = item switch
                {
                    AnswerItem a => await _api.PutAsync(
                        $"/api/exam/agent/attempts/{_attemptId}/answers/{a.QuestionId}",
                        new { selected = a.Selected, text = a.Text, boolValue = a.BoolValue, clientSeq = a.Seq }, 10, ct),
                    PositionItem p => await _api.PostAsync(
                        $"/api/exam/agent/attempts/{_attemptId}/position", new { index = p.Index }, 10, ct),
                    _ => throw new InvalidOperationException()
                };

                if (r.Ok)
                {
                    lock (_lock) _items.Remove(item);
                    backoff = 2;
                    if (wasOffline) { wasOffline = false; OfflineChanged?.Invoke(false); }
                    Saved?.Invoke(DateTime.Now);
                    PendingChanged?.Invoke(PendingCount);
                    continue;
                }

                if (ErrorMessages.IsTransient(r))
                {
                    lock (_lock)
                    {
                        if (item is AnswerItem a) a.InFlight = false;
                        else if (item is PositionItem p) p.InFlight = false;
                    }
                    if (!r.Reachable && !wasOffline) { wasOffline = true; OfflineChanged?.Invoke(true); }
                    await Task.Delay(TimeSpan.FromSeconds(backoff), ct);
                    backoff = Math.Min(backoff + 1, 5);
                    continue;
                }

                // error ถาวร
                if (r.Error is "time_up" or "attempt_finished" or "round_ended")
                {
                    lock (_lock) { _terminal = true; _items.Clear(); }
                    PendingChanged?.Invoke(0);
                    Terminal?.Invoke(r.Error);
                    continue;
                }
                lock (_lock) _items.Remove(item);
                PendingChanged?.Invoke(PendingCount);
                Dropped?.Invoke(r.Error ?? $"http_{r.Status}", ErrorMessages.For(r));
            }
        }
        catch (OperationCanceledException) { }
    }

    public void Dispose()
    {
        _cts.Cancel();
    }
}
