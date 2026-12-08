using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using OnionProcOparetor.RosterManager.Services;

namespace OnionProcOparetor.RosterManager;

/// <summary>P2-R2b: เลื่อนชั้น (r13) · ใช้ API เลื่อนชั้นเดิม (mapping ห้องเดิม → ห้องใหม่ / null = จบการศึกษา + graduateAction)</summary>
public partial class PromoteWindow : Window
{
    internal const string GraduateLabel = "จบการศึกษา";

    private readonly ApiClient _api;
    private List<PromoteRow> _rows = new();

    public sealed class PromoteRow : INotifyPropertyChanged
    {
        private string _toClassName = string.Empty;
        private string _note = string.Empty;
        private bool _noteIsError;

        public required string ClassName { get; init; }
        public int Count { get; init; }
        public IReadOnlyList<string> Options { get; set; } = Array.Empty<string>();

        public string ToClassName
        {
            get => _toClassName;
            set
            {
                if (_toClassName == value) return;
                _toClassName = value ?? string.Empty;
                OnChanged(nameof(ToClassName));
                OnChanged(nameof(IsGraduate));
                Changed?.Invoke();
            }
        }

        public bool IsGraduate => string.Equals(_toClassName.Trim(), GraduateLabel, StringComparison.Ordinal);
        public bool IsUnresolved => string.IsNullOrWhiteSpace(_toClassName);

        public string Note
        {
            get => _note;
            set { _note = value; OnChanged(nameof(Note)); }
        }

        public bool NoteIsError
        {
            get => _noteIsError;
            set { _noteIsError = value; OnChanged(nameof(NoteBrush)); }
        }

        public Brush NoteBrush => (Brush)Application.Current.FindResource(_noteIsError ? "Brush.Danger.Default" : "Brush.Status.WarningText");

        internal Action? Changed;
        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public PromoteWindow(ApiClient api)
    {
        InitializeComponent();
        _api = api;
        _ = LoadAsync();
    }

    /// <summary>ห้องปลายทางที่แนะนำ: ม.N/x → ม.(N+1)/x · ม.3 และ ม.6 → จบการศึกษา · อ่านรูปแบบไม่ออก = "" (ให้ครูกรอกเอง)</summary>
    internal static string Suggest(string className)
    {
        var m = Regex.Match(className.Trim(), @"^ม\.?\s*(?<lvl>\d+)(?<rest>\s*/\s*.+)?$");
        if (!m.Success || !int.TryParse(m.Groups["lvl"].Value, out var level)) return string.Empty;
        if (level is 3 or 6) return GraduateLabel;
        if (level is < 1 or > 6) return string.Empty;
        var rest = m.Groups["rest"].Success ? "/" + m.Groups["rest"].Value.Trim().TrimStart('/').Trim() : string.Empty;
        return $"ม.{level + 1}{rest}";
    }

    private async Task LoadAsync()
    {
        try
        {
            var counts = await _api.GetClassCountsAsync();
            var ordered = counts.OrderBy(c => c.ClassName, StringComparer.OrdinalIgnoreCase).ToList();
            _rows = ordered.Select(c => new PromoteRow { ClassName = c.ClassName, Count = c.Count, ToClassName = Suggest(c.ClassName) }).ToList();

            // ตัวเลือกในดรอปดาวน์ = ห้องที่มีอยู่ + ห้องที่ระบบแนะนำ + จบการศึกษา (พิมพ์ห้องอื่นเองได้)
            var options = ordered.Select(c => c.ClassName)
                .Concat(_rows.Select(r => r.ToClassName).Where(t => t.Length > 0 && t != GraduateLabel))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(x => x, StringComparer.OrdinalIgnoreCase)
                .Append(GraduateLabel)
                .ToList();
            foreach (var row in _rows)
            {
                row.Options = options;
                row.Changed = Recompute;
            }

            RowsGrid.ItemsSource = _rows;
            Recompute();
        }
        catch (Exception ex)
        {
            StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Danger.Default");
            StatusText.Text = $"โหลดรายชื่อห้องไม่สำเร็จ: {ex.Message}";
        }
    }

    /// <summary>คำนวณหมายเหตุของแต่ละแถว + จำนวนผู้จบ + เปิด/ปิดปุ่มหลัก (ต้องระบุปลายทางครบทุกห้อง)</summary>
    private void Recompute()
    {
        var existing = _rows.Select(r => r.ClassName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var targets = _rows.Where(r => !r.IsUnresolved && !r.IsGraduate)
            .GroupBy(r => r.ToClassName.Trim(), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        foreach (var row in _rows)
        {
            if (row.IsUnresolved)
            {
                row.Note = "ระบุห้องปลายทางหรือเลือก \"จบการศึกษา\"";
                row.NoteIsError = true;
                continue;
            }

            row.NoteIsError = false;
            row.Note = string.Empty;
            if (row.IsGraduate) continue;

            var dest = row.ToClassName.Trim();
            // ปลายทางเป็นห้องที่ยังมีคนเก่าอยู่ (ห้องนั้นเองไม่ได้ย้ายออก) = เตือนเหลือง · เลื่อนทุกห้องพร้อมกันในครั้งเดียว ห้องที่ย้ายออกจึงไม่ชน
            if (existing.Contains(dest))
            {
                var occupant = _rows.First(r => string.Equals(r.ClassName, dest, StringComparison.OrdinalIgnoreCase));
                if (!occupant.IsUnresolved && !occupant.IsGraduate &&
                    string.Equals(occupant.ToClassName.Trim(), dest, StringComparison.OrdinalIgnoreCase))
                {
                    row.Note = $"ห้อง {dest} ยังมีคนเก่าอยู่ (จะรวมกัน)";
                    continue;
                }
            }

            if (targets.TryGetValue(dest, out var n) && n > 1)
            {
                row.Note = $"รวมจาก {n} ห้องเข้า {dest}";
            }
        }

        var graduates = _rows.Where(r => r.IsGraduate).Sum(r => r.Count);
        GraduateTitleText.Text = $"นักเรียนที่จบ ({graduates} คน)";
        ReviewButton.IsEnabled = _rows.Count > 0 && !_rows.Any(r => r.IsUnresolved);
    }

    private void Grad_Changed(object sender, RoutedEventArgs e)
    {
        // ไม่มีอะไรต้องคำนวณ - ตัวเลือกใช้ตอนกด "ตรวจสรุป" เท่านั้น (เมธอดไว้ให้ XAML ผูกชัดเจน)
    }

    private int GraduateAction => DeleteRadio.IsChecked == true ? 1 : 0;

    private (int promoted, int promotedRooms, int graduated, int graduatedRooms) Totals() => (
        _rows.Where(r => !r.IsGraduate).Sum(r => r.Count),
        _rows.Count(r => !r.IsGraduate),
        _rows.Where(r => r.IsGraduate).Sum(r => r.Count),
        _rows.Count(r => r.IsGraduate));

    /// <summary>"ตรวจสรุปก่อนเลื่อน…" เปิดหน้ายืนยันสีแดง (ไม่ default) สรุป "เลื่อน N คน · ปิดใช้งาน M คน" ก่อนทำจริง</summary>
    private async void ReviewButton_Click(object sender, RoutedEventArgs e)
    {
        if (_rows.Count == 0) return;

        var (promoted, promotedRooms, graduated, graduatedRooms) = Totals();
        var graduateVerb = GraduateAction == 1 ? "ลบบัญชีและประวัติ (ย้อนไม่ได้)" : "ปิดใช้งานบัญชี (เก็บประวัติไว้)";
        var warnings = _rows.Count(r => !r.NoteIsError && r.Note.Length > 0);
        var message =
            $"เลื่อนชั้น {promoted:N0} คน ใน {promotedRooms} ห้อง\n" +
            $"จบการศึกษา {graduated:N0} คน ใน {graduatedRooms} ห้อง → {graduateVerb}\n" +
            (warnings > 0 ? $"มีห้องที่ควรตรวจอีกครั้ง {warnings} ห้อง (ดูคอลัมน์หมายเหตุ)\n" : "") +
            "ระบบสำรองฐานข้อมูลอัตโนมัติก่อนเลื่อน · ทำแล้วย้อนกลับเองไม่ได้";

        if (!ConfirmWindow.Ask(this, "ยืนยันเลื่อนชั้นทั้งหมด", message,
                GraduateAction == 1 ? "เลื่อนชั้นและลบบัญชี" : "เลื่อนชั้นเลย", danger: true))
        {
            return;
        }

        await PromoteCoreAsync();
    }

    private async Task<bool> PromoteCoreAsync()
    {
        ReviewButton.IsEnabled = false;
        var mappings = _rows
            .Select(r => (r.ClassName, r.IsGraduate ? (string?)null : r.ToClassName.Trim()))
            .ToList();

        var (success, message, promotedCount, graduatedCount, backupFileName) = await _api.PromoteAsync(mappings, GraduateAction);
        if (success)
        {
            ToastService.Success($"เลื่อนชั้นสำเร็จ: เลื่อนชั้น {promotedCount} คน · จบการศึกษา {graduatedCount} คน" +
                (backupFileName is null ? "" : $" (สำรอง DB ไว้ที่ {backupFileName})"));
            try { DialogResult = true; } catch (InvalidOperationException) { /* เปิดแบบไม่ใช่ dialog (โหมดจับภาพ) */ }
            Close();
            return true;
        }

        StatusText.SetResourceReference(System.Windows.Controls.TextBlock.ForegroundProperty, "Brush.Danger.Default");
        StatusText.Text = message;
        ReviewButton.IsEnabled = true;
        return false;
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }

#if DEBUG
    /// <summary>จับภาพ/ทดสอบ: รอโหลดห้อง · (apply) เลื่อนชั้นจริงโดยไม่ถามยืนยัน</summary>
    internal async Task DebugAsync(bool apply, bool deleteGraduates)
    {
        for (var i = 0; i < 50 && _rows.Count == 0; i++) await Task.Delay(100);
        if (deleteGraduates) DeleteRadio.IsChecked = true;
        if (apply) await PromoteCoreAsync();
    }

    internal string DebugRowsText() => string.Join("; ", _rows.Select(r => $"{r.ClassName}({r.Count})→{(r.IsUnresolved ? "?" : r.ToClassName)}" + (r.Note.Length > 0 ? $" [{r.Note}]" : "")));
#endif
}
