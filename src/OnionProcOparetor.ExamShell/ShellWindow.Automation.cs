using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OnionProcOparetor.ExamShell.Services;

namespace OnionProcOparetor.ExamShell;

/// <summary>
/// สคริปต์อัตโนมัติสำหรับทดสอบ/จับภาพ (--script "cmd;cmd" หรือ --script @ไฟล์.txt) · ไม่ใช้ SendInput/เมาส์จริง
/// คำสั่งขับ UI ผ่านโค้ดในแอปเอง และ shot ใช้ RenderTargetBitmap ในแอป (ภาพจาก desktop จับผิดหน้าต่าง)
///   wait:ms · waitfor:phase=Lobby|Question|End | panel=login|guest|wait|status [:timeoutMs]
///   changepw:รหัสใหม่ (ตอบหน้าบังคับตั้งรหัส) · shot:ชื่อ · login:id:pw (กรอกช่อง+กดเข้าสู่ระบบ) · fill-login:id:pw (กรอกอย่างเดียว) · force (กดใช้ที่เครื่องนี้แทน)
///   guest:ชื่อ:โรงเรียน:ที่นั่ง · fill-guest:... · pick:n (เลือกตัวเลือกที่ n เริ่ม 1) · type:ข้อความ
///   next · prev · goto:n · submit (เปิดยืนยัน) · confirm (ส่งเลย) · back (กลับไปทำต่อ) · hand · handreason:n · handsend
///   block:on|off (จำลองเน็ตขาด) · expect:phase=End (ผลลง script.log) · log:ข้อความ · exit
/// </summary>
public partial class ShellWindow
{
    private readonly List<string> _scriptLog = new();
    private (int W, int H)? _shotSize;   // ทดสอบ: ขนาดภาพที่จะเรนเดอร์ (ใช้จริงเฉพาะ DEBUG)

    private async Task RunScriptAsync(string script)
    {
        if (script.StartsWith('@') && File.Exists(script[1..])) script = File.ReadAllText(script[1..]);
        var cmds = script.Split(new[] { ';', '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(c => !c.StartsWith('#')).ToList();
        foreach (var raw in cmds)
        {
            try { await RunCommandAsync(raw); }
            catch (Exception ex) { Log($"ERROR {raw}: {ex.Message}"); }
        }
        Log("script done");
        FlushLog();
    }

    private void Log(string m) => _scriptLog.Add($"{DateTime.Now:HH:mm:ss.fff} {m}");

    private void FlushLog()
    {
        try
        {
            if (string.IsNullOrEmpty(_o.ShotDir)) return;
            Directory.CreateDirectory(_o.ShotDir);
            File.AppendAllLines(Path.Combine(_o.ShotDir, "script.log"), _scriptLog);
            _scriptLog.Clear();
        }
        catch { /* ทดสอบเท่านั้น */ }
    }

    private async Task RunCommandAsync(string raw)
    {
        var parts = raw.Split(':');
        var cmd = parts[0].ToLowerInvariant();
        string A(int i) => i < parts.Length ? parts[i] : "";
        await Dispatcher.InvokeAsync(() => { });

        switch (cmd)
        {
            case "wait": await Task.Delay(int.Parse(A(1))); break;
            case "waitfor": await WaitForAsync(A(1), parts.Length > 2 ? int.Parse(A(2)) : 20000); break;
            case "shot": await Task.Delay(400); Shot(A(1)); break;
            case "log": Log(raw.Length > 4 ? raw[4..].TrimStart(':') : ""); break;
            case "expect": Log(Check(A(1)) ? $"PASS expect {A(1)}" : $"FAIL expect {A(1)}"); break;
            case "clock": Log($"clock est={ExamClock.NowUtc:HH:mm:ss.fff} real={DateTime.UtcNow:HH:mm:ss.fff} wall={ExamClock.Source.WallUtcNow:HH:mm:ss.fff} samples={ExamClock.SampleCount} bestRttMs={ExamClock.BestRttMs:0.000} wallSkewMs={ExamClock.WallSkewMs:0} text={Question.CountdownText}"); break;
            case "zoom": Question.OpenQuestionImageZoom(); break;
            case "unzoom": Question.CloseZoom(); break;
            case "zoomopt": Log(Question.ZoomOption(int.Parse(A(1)) - 1) ? "zoomopt ok" : "zoomopt FAIL"); break;
            case "size": { var sz = A(1).Split('x'); _shotSize = (int.Parse(sz[0]), int.Parse(sz[1])); await Task.Delay(300); break; }
            case "block": if (_api is not null) _api.DebugBlocked = A(1) == "on"; Log($"block {A(1)}"); break;
            case "exit": FlushLog(); ExitSelf(); break;
            case "info": Log($"info {Width}x{Height} at {Left},{Top} topmost={Topmost} style={WindowStyle} taskbar={ShowInTaskbar} state={WindowState} screen={SystemParameters.PrimaryScreenWidth}x{SystemParameters.PrimaryScreenHeight}"); break;
            case "tryclose": Close(); Log($"tryclose: still open={IsVisible}"); break;
            case "crash": FlushLog(); Environment.Exit(1); break;   // จำลองเครื่องดับ/รีบูตกลางสอบ

            case "fill-login": FillLogin(A(1), A(2)); break;
            case "login": FillLogin(A(1), A(2)); await HandleLoginAsync(A(1), A(2), false); break;
            case "changepw": await HandleChangePasswordAsync(A(1), A(1)); break;
            case "force": await HandleLoginAsync(_lastLoginId ?? "", _lastLoginPw ?? "", true); break;
            case "fill-guest": Lobby.SetGuestValues(A(1), A(2), A(3)); break;
            case "guest": Lobby.SetGuestValues(A(1), A(2), A(3)); await IdentifyAsync((A(1), A(2), A(3)), probe: false); break;

            case "pick": Log(Question.AutoChoose(int.Parse(A(1)) - 1) ? "pick ok" : "pick FAIL"); break;
            case "type": Log(Question.AutoType(raw[5..]) ? "type ok" : "type FAIL"); break;
            case "next": Question.TryMove(Question.CurrentIndex + 1); break;
            case "prev": Question.TryMove(Question.CurrentIndex - 1); break;
            case "goto": Question.TryMove(int.Parse(A(1)) - 1); break;
            case "submit": OpenConfirm(); break;
            case "confirm": await SubmitAsync(); break;
            case "back": ConfirmOverlay.Visibility = Visibility.Collapsed; break;
            case "hand": OpenHand(); break;
            case "handreason": SelectHandReason(int.Parse(A(1)) - 1); break;
            case "handsend": await SendHandAsync(); break;
            case "handclose": HandOverlay.Visibility = Visibility.Collapsed; break;
            default: Log($"unknown command: {raw}"); break;
        }
    }

    private bool Check(string cond)
    {
        var kv = cond.Split('=', 2);
        return kv[0] switch
        {
            "phase" => _phase.ToString() == kv[1],
            "pending" => (_sync?.PendingCount ?? 0).ToString() == kv[1],
            "answered" => Question.AnsweredCount.ToString() == kv[1],
            "index" => (Question.CurrentIndex + 1).ToString() == kv[1],
            _ => false
        };
    }

    private async Task WaitForAsync(string cond, int timeoutMs)
    {
        var until = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (DateTime.UtcNow < until)
        {
            var kv = cond.Split('=', 2);
            var ok = kv[0] switch
            {
                "phase" => _phase.ToString() == kv[1],
                "panel" => kv[1] switch
                {
                    "login" => Lobby.IsVisible && IsShown("LoginPanel"),
                    "guest" => Lobby.IsVisible && IsShown("GuestPanel"),
                    "wait" => Lobby.IsVisible && IsShown("WaitPanel"),
                    "status" => Lobby.IsVisible && IsShown("StatusPanel"),
                    _ => false
                },
                "pending" => (_sync?.PendingCount ?? 0).ToString() == kv[1],
                _ => false
            };
            if (ok) { Log($"waitfor {cond} ok"); return; }
            await Task.Delay(150);
        }
        Log($"waitfor {cond} TIMEOUT");
    }

    private bool IsShown(string name) => Lobby.FindName(name) is UIElement e && e.Visibility == Visibility.Visible;

    private void FillLogin(string id, string pw)
    {
        foreach (var tb in Descendants<TextBox>(Lobby.LoginForm)) { tb.Text = id; break; }
        foreach (var pb in Descendants<PasswordBox>(Lobby.LoginForm)) { pb.Password = pw; break; }
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var d in Descendants<T>(c)) yield return d;
        }
    }

    /// <summary>จับภาพด้วย RenderTargetBitmap ในแอป (ตามกติกา CLAUDE.md) แล้วเก็บเป็น PNG ใน --shot DIR</summary>
    private void Shot(string name)
    {
        if (string.IsNullOrEmpty(_o.ShotDir)) return;
        Directory.CreateDirectory(_o.ShotDir);
        UpdateLayout();
        var w = (int)Root.ActualWidth;
        var h = (int)Root.ActualHeight;
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
#if DEBUG
        if (_shotSize is { } ss)
        {
            // หน้าต่างจริงขยายเกินจอ (DIP) ไม่ได้ → ย้าย Root ไปจัดวางใน host ขนาดที่ต้องการ แล้วเรนเดอร์ที่ขนาดนั้นพอดี
            w = ss.W; h = ss.H;
            var content = Content;
            Content = null;
            var host = new Grid { Width = w, Height = h, Background = Background };
            host.Children.Add(Root);
            host.Measure(new Size(w, h));
            host.Arrange(new Rect(0, 0, w, h));
            host.UpdateLayout();
            rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);
            host.Children.Clear();
            Content = content;
            UpdateLayout();
        }
        else
#endif
        rtb.Render(Root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        var path = Path.Combine(_o.ShotDir, name + ".png");
        using (var fs = File.Create(path)) enc.Save(fs);
        Log($"shot {path} {w}x{h}");
    }
}
