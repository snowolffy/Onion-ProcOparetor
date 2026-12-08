using System.Windows;
using System.Windows.Media;
using WpfMath;

namespace OnionProcOparetor.MathText;

/// <summary>องค์ประกอบวาดสูตรที่ render แล้ว 1 สูตร (ขนาดตาม renderer · ใช้ใน InlineUIContainer ได้)</summary>
internal sealed class FormulaVisual : FrameworkElement
{
    private readonly TexRenderer _renderer;
    private readonly Brush _fg;
    private Geometry? _geometry;

    /// <summary>ส่วนที่ต่ำกว่า baseline (เช่นตัวห้อย, ส่วนล่างของเศษส่วน)</summary>
    public double Depth { get; }

    public FormulaVisual(TexRenderer renderer, Brush foreground)
    {
        _renderer = renderer;
        _fg = foreground;
        var size = renderer.RenderSize;
        // renderer.Baseline ของ WpfMath ไม่ใช่ระยะจากขอบบนถึง baseline (ได้ค่า ~ขนาด em) → คำนวณเองจาก Box (หน่วย em คูณ Scale)
        var above = Math.Max(0, renderer.Box.Height * renderer.Scale);
        Depth = Math.Max(0, size.Height - above);
        // ความสูงที่รายงานให้ layout = ส่วนเหนือ baseline เท่านั้น: InlineUIContainer วางขอบล่างของ element ที่ baseline ข้อความ
        // ส่วนใต้ baseline (Depth) วาดล้นออกใต้ขอบล่าง (ไม่ clip) → baseline ของสูตรตรงกับ baseline ของตัวอักษรพอดี
        Width = Math.Max(1, size.Width);
        Height = Math.Max(1, above);
        UseLayoutRounding = false;
        SnapsToDevicePixels = false;
    }

    protected override Size MeasureOverride(Size availableSize) => new(Width, Height);

    protected override void OnRender(DrawingContext dc)
    {
        try { dc.DrawGeometry(_fg, null, _geometry ??= _renderer.RenderToGeometry(0, 0)); } catch { /* วาดไม่ได้ = เว้นว่าง ไม่ให้ทั้งจอล่ม */ }
    }
}
