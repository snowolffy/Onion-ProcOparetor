using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OnionProcOparetor.ExamShell.Services;

namespace OnionProcOparetor.ExamShell;

/// <summary>
/// --preview --shot DIR (ทดสอบเท่านั้น · ไม่ต่อ Server): สร้างจอทำโจทย์ตัวอย่างตาม wireframe q0 … q12 ทุกกรณี
/// แล้วจับภาพด้วย RenderTargetBitmap ในแอป (ขนาด 1440x900 เท่า wireframe)
/// </summary>
public partial class ShellWindow
{
    private const string PvTitle = "แบบทดสอบท้ายบทที่ 3 · ฟังก์ชันใน Excel";
    private const string PvDesc = "วิชาคอมพิวเตอร์ ม.2 · รอบสอบกลางภาค ห้อง 2/1";

    private static ImageSource PvImage(int w, int h, string label, Color bg)
    {
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(bg, Color.FromRgb((byte)(bg.R / 2), (byte)(bg.G / 2), (byte)(bg.B / 2)), 45), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(null, new Pen(Brushes.White, 3), new Rect(6, 6, w - 12, h - 12));
            var ft = new FormattedText(label, CultureInfo.GetCultureInfo("th-TH"), FlowDirection.LeftToRight, new Typeface("Segoe UI"), Math.Max(12, h / 9.0), Brushes.White, 1.0);
            dc.DrawText(ft, new Point((w - ft.Width) / 2, (h - ft.Height) / 2));
        }
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(dv);
        rtb.Freeze();
        return rtb;
    }

    private static QuestionDto PvQ(int i, string type, string text, string[]? options = null, bool multi = false, bool image = false, bool optImages = false, double points = 1)
    {
        var q = new QuestionDto { Index = i, Id = i + 1, Type = type, Text = text, Points = points, MultiSelect = multi, ImageUrl = image ? "preview:q" : null };
        for (var k = 0; options is not null && k < options.Length; k++)
            q.Options.Add(new OptionDto { Id = (i + 1) * 10 + k, Text = options[k], ImageUrl = optImages ? $"preview:o{k}" : null });
        return q;
    }

    private static List<QuestionDto> PvBank()
    {
        var list = new List<QuestionDto>();
        for (var i = 0; i < 40; i++)
        {
            list.Add(i switch
            {
                // P2-E4 (q7-math): โจทย์/ตัวเลือกมีสูตร LaTeX
                1 => PvQ(i, "Choice", @"จงหาค่าของ $x$ จากสมการ $\frac{2x+3}{5} = 4 - \frac{x}{2}$ เมื่อ $x > 0$",
                    new[] { @"$6$", @"$12^2$", @"$\sqrt{36}+1$", @"$\frac{3}{2}x^{2}$" }, image: true),
                2 => PvQ(i, "Choice", @"ผลรวมของอนุกรมต่อไปนี้ มีค่าเท่าไร (ราคา \$5 ไม่เกี่ยว)
$$\sum_{k=1}^{n} k = \frac{n(n+1)}{2}, \quad n = 10$$
เมื่อ $a^2 + b^2 = c^2$ และสูตรเสีย $\frac{1}{ ที่ปิดไม่ครบ $\frac{1}{$",
                    new[] { @"$55$", @"$\frac{10}{2}$", @"สูตรเสีย $\frac{1}{$", @"ราคา \$5 ครับ" }),
                4 => PvQ(i, "Choice", "ฟังก์ชันใดใช้หาค่าเฉลี่ยของข้อมูลในช่วง B2:B20 โดยไม่นับช่องว่าง และควรใช้คู่กับฟังก์ชันใดถ้าต้องการปัดเป็นทศนิยม 2 ตำแหน่ง",
                    new[] { "AVERAGE กับ ROUND", "SUM กับ INT", "COUNT กับ ROUND", "AVERAGE กับ TRUNC" }),
                8 => PvQ(i, "Choice", "ข้อใดเป็นชื่อตัวแปรที่ถูกต้องในภาษา Python", new[] { "total_1", "1total", "_count", "my-name" }, multi: true, image: true, points: 2),
                11 => PvQ(i, "TrueFalse", "ภาษา Python แยกความแตกต่างระหว่างตัวพิมพ์เล็กกับตัวพิมพ์ใหญ่ในชื่อตัวแปร"),
                17 => PvQ(i, "Choice", "ข้อใดคือผลลัพธ์ของสูตร =SUM(A1:A3) เมื่อ A1=2, A2=5, A3=8", new[] { "10", "15", "16", "40" }, image: true),
                20 => PvQ(i, "ShortAnswer", "หน่วยความจำที่ข้อมูลหายไปเมื่อปิดเครื่องเรียกว่า ______", image: true),
                29 => PvQ(i, "Choice", "ภาพใดคือสัญลักษณ์ของการเริ่ม/จบ (Terminal) ในผังงาน (Flowchart)", new[] { "", "", "", "" }, optImages: true),
                32 => PvQ(i, "Choice", "ข้อใดอธิบายการทำงานของคำสั่ง VLOOKUP ได้ถูกต้องที่สุด",
                    new[] { "ค้นหาค่าในคอลัมน์แรกของตาราง แล้วคืนค่าจากคอลัมน์ที่ระบุในแถวเดียวกัน", "ค้นหาค่าในแถวแรกของตาราง แล้วคืนค่าจากแถวที่ระบุในคอลัมน์เดียวกัน",
                        "นับจำนวนช่องที่มีค่าตรงกับเงื่อนไขในช่วงที่กำหนด", "รวมค่าทุกช่องในคอลัมน์ที่ตรงกับเงื่อนไข" }),
                37 => PvQ(i, "Essay", "อธิบายความแตกต่างระหว่าง list กับ tuple ในภาษา Python พร้อมยกตัวอย่างการใช้งานที่เหมาะสมของแต่ละแบบ", points: 5),
                39 => PvQ(i, "Choice", "ข้อใดเป็นอุปกรณ์รับข้อมูล (Input device)", new[] { "จอภาพ", "ลำโพง", "แป้นพิมพ์", "เครื่องพิมพ์" }),
                _ => PvQ(i, "Choice", $"โจทย์ตัวอย่างข้อที่ {i + 1}", new[] { "ตัวเลือก ก", "ตัวเลือก ข", "ตัวเลือก ค", "ตัวเลือก ง" })
            });
        }
        return list;
    }

    /// <summary>สร้างรายการคำตอบ: answered = ข้อ (index) ที่ตอบแล้ว · picks = ข้อที่ระบุว่าเลือกตัวเลือกที่ n</summary>
    private static List<QuestionState> PvStates(IEnumerable<int> answered, IDictionary<int, int[]>? picks = null)
    {
        var states = PvBank().Select(d => new QuestionState(d)).ToList();
        foreach (var i in answered)
        {
            var q = states[i];
            switch (q.Dto.Type)
            {
                case "Choice": q.Selected.Add(q.Dto.Options[1].Id); break;
                case "TrueFalse": q.BoolValue = true; break;
                default: q.Text = "คำตอบ"; break;
            }
        }
        if (picks is not null)
            foreach (var (i, ks) in picks) { states[i].Selected.Clear(); foreach (var k in ks) states[i].Selected.Add(states[i].Dto.Options[k].Id); }
        return states;
    }

    private async Task RunPreviewAsync()
    {
        _shotSize = (1440, 900);
        Left = _o.Offscreen ? -32000 : 20; Top = _o.Offscreen ? -32000 : 20;
        var qImg = PvImage(800, 500, "[รูปประกอบโจทย์]", Color.FromRgb(0x3B, 0x6E, 0xA5));
        var logo = PvImage(216, 216, "โลโก้", Color.FromRgb(0x8A, 0x8F, 0x98));
        Question.ImageLoader = path => Task.FromResult<ImageSource?>(path switch
        {
            "preview:q" => qImg,
            _ when path.StartsWith("preview:o") => PvImage(300, 220, $"[รูปตัวเลือก {path[^1]}]", Color.FromRgb(0x4F, 0x8A, 0x6B)),
            _ => null
        });
        Question.SetExaminee("สมหญิง รักเรียน", "61002 · ม.2/1 · COM-12");
        Question.SetSaveStatus("บันทึกแล้ว 10:42:17");

        async Task Case(string name, int index, bool noBack, IEnumerable<int> answered, int secs = 42 * 60 + 17, bool showLogo = true, string? color = null,
            IDictionary<int, int[]>? picks = null, string? t2 = PvDesc, Action? after = null)
        {
            ResetPreviewOverlays();
            Question.SetHeader(PvTitle, t2, color);
            Question.SetLogo(showLogo ? logo : null);
            Question.Load(PvStates(answered, picks), noBack, index);
            Question.SetCountdown(secs);
            ShowPhase(Phase.Question);
            await Task.Delay(700);
            after?.Invoke();
            await Task.Delay(250);
            Shot(name);
        }

        ShowPhase(Phase.Question);
        var firstN = (int n) => Enumerable.Range(0, n);
        // q0: หัวจอ 4 สถานะ (ใช้ข้อ 5 ที่ย้อนได้เป็นเนื้อหา)
        await Case("q0a-logo-normal", 4, false, firstN(4));
        await Case("q0b-nologo", 4, false, firstN(4), showLogo: false);
        await Case("q0c-warn-0459", 4, false, firstN(4), secs: 4 * 60 + 59);
        await Case("q0d-crit-0048", 4, false, firstN(4), secs: 48);
        await Case("q0e-boundary-0500", 4, false, firstN(4), secs: 5 * 60);     // ขอบ: 5:00 ยังไม่เหลือง
        await Case("q0f-boundary-0100", 4, false, firstN(4), secs: 60);         // ขอบ: 1:00 ยังเหลือง ไม่แดง
        await Case("q0g-nodesc", 4, false, firstN(4), t2: null, showLogo: false);
        // สีแถบกำหนดเอง
        await Case("q0h-custom-dark-navy", 4, false, firstN(4), color: "#1E3A8A");
        await Case("q0i-custom-light-yellow", 4, false, firstN(4), color: "#FDE68A", secs: 4 * 60 + 59);
        await Case("q0j-custom-light-crit", 4, false, firstN(4), color: "#E5E7EB", secs: 48, showLogo: false);
        // q1..q12
        await Case("q1-mc-img", 17, true, firstN(17), picks: new Dictionary<int, int[]> { [17] = new[] { 1 } });
        await Case("q7a-math-img", 1, false, firstN(1), picks: new Dictionary<int, int[]> { [1] = new[] { 2 } });
        await Case("q7b-math-display-bad", 2, false, firstN(2), picks: new Dictionary<int, int[]> { [2] = new[] { 1 } });
        await Case("q2-mc-noimg", 4, false, new[] { 0, 1, 2, 3, 5, 6 });
        await Case("q3-multi", 8, false, new[] { 0, 1, 2, 3 }, picks: new Dictionary<int, int[]> { [8] = new[] { 0, 2 } });
        await Case("q4-tf", 11, false, Enumerable.Range(0, 11), picks: null);
        await Case("q5-fill", 20, false, Enumerable.Range(0, 20));
        await Case("q6-essay", 37, false, Enumerable.Range(0, 37), after: () =>
        {
            Question.AutoType("list แก้ไขค่าได้ ส่วน tuple แก้ไขไม่ได้ เช่น รายชื่อนักเรียนที่เพิ่ม/ลบได้ใช้ list\nส่วนพิกัด (x, y) ที่ไม่ควรเปลี่ยนใช้ tuple");
        });
        await Case("q8-optimg", 29, false, firstN(29), picks: new Dictionary<int, int[]> { [29] = new[] { 1 } });
        await Case("q9-long", 32, false, firstN(32), picks: new Dictionary<int, int[]> { [32] = new[] { 0 } });
        var lastAnswered = Enumerable.Range(0, 39).Where(i => i != 6 && i != 21);
        await Case("q10-last", 39, false, lastAnswered, picks: new Dictionary<int, int[]> { [39] = new[] { 2 } });
        await Case("q11-confirm", 39, false, lastAnswered, picks: new Dictionary<int, int[]> { [39] = new[] { 2 } }, after: OpenConfirm);
        await Case("q12-zoom", 17, true, firstN(17), picks: new Dictionary<int, int[]> { [17] = new[] { 1 } }, after: () => Question.OpenQuestionImageZoom());
        await Case("q13-zoom-esc-closed", 17, true, firstN(17), picks: new Dictionary<int, int[]> { [17] = new[] { 1 } }, after: () => { Question.OpenQuestionImageZoom(); Question.CloseZoom(); });
        // รูปตัวเลือกขยายได้: เลือก ข. ไว้ แล้วขยายรูป ค. · ต้องไม่เปลี่ยนตัวเลือก (ยังเป็น ข.)
        await Case("q8b-optimg-zoom", 29, false, firstN(29), picks: new Dictionary<int, int[]> { [29] = new[] { 1 } }, after: () => Question.ZoomOption(2));
        Log($"optzoom: isOpen={Question.IsZoomOpen} selected={string.Join(",", Question.Questions[29].Selected)} expected={Question.Questions[29].Dto.Options[1].Id}");
        // ขนาดจอต่างกัน: q1 + q8 + นาฬิกาแดงที่ 1920x1080 / 1366x768 / 1280x1024 (ตัวคูณ min(w/1920,h/1080))
        foreach (var (w, h) in new[] { (1920, 1080), (1366, 768), (1280, 1024) })
        {
            _shotSize = (w, h); Left = _o.Offscreen ? -32000 : 0; Top = _o.Offscreen ? -32000 : 0;
            await Task.Delay(300);
            await Case($"res{w}x{h}-q7a", 1, false, firstN(1), picks: new Dictionary<int, int[]> { [1] = new[] { 2 } });
            await Case($"res{w}x{h}-q7b", 2, false, firstN(2), picks: new Dictionary<int, int[]> { [2] = new[] { 1 } });
            await Case($"res{w}x{h}-q1", 17, true, firstN(17), picks: new Dictionary<int, int[]> { [17] = new[] { 1 } });
            await Case($"res{w}x{h}-q8-crit", 29, false, firstN(29), secs: 48, picks: new Dictionary<int, int[]> { [29] = new[] { 1 } });
        }
        // จอรอเริ่ม / จบสอบ / กล่องยกมือ (P2-F1) · ถ่ายที่ขนาดปัจจุบันของทุกรอบ
        foreach (var (w, h) in new[] { (1440, 900), (1920, 1080), (1366, 768), (1280, 1024) })
        {
            _shotSize = (w, h); Left = _o.Offscreen ? -32000 : 0; Top = _o.Offscreen ? -32000 : 0;
            await Task.Delay(300);
            ResetPreviewOverlays();
            Lobby.ShowWaiting("สมหญิง รักเรียน", "61002 · ม.2/1", 40, 60, true, false);
            ShowPhase(Phase.Lobby);
            await Task.Delay(700); Shot($"f1-{w}x{h}-lobby-wait");
            End.ShowSubmitted(DateTime.Now, 38, 40, null);
            ShowPhase(Phase.End);
            await Task.Delay(700); Shot($"f1-{w}x{h}-end-submitted");
            ShowPhase(Phase.Question);
            Question.Load(PvStates(firstN(5)), false, 4);
            OpenHand();
            HandMessage.Text = "ติดต่อโปรแกรมในเครื่อง (Agent) ไม่ได้\nลองใหม่อีกครั้ง หรือเรียกครูด้วยวิธีอื่น";
            HandMessage.Foreground = (Brush)FindResource("Brush.Danger.Default");
            HandMessage.Visibility = Visibility.Visible;
            await Task.Delay(700); Shot($"f1-{w}x{h}-hand-error");
            HandOverlay.Visibility = Visibility.Collapsed;
        }
        Log($"preview done");
        FlushLog();
        ExitSelf();
    }

    private void ResetPreviewOverlays()
    {
        ConfirmOverlay.Visibility = Visibility.Collapsed;
        Question.CloseZoom();
    }
}
