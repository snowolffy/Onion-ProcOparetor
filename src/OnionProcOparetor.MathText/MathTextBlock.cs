using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using WpfMath;

namespace OnionProcOparetor.MathText;

/// <summary>
/// แสดงข้อความที่มีสูตร LaTeX ($...$ แทรกบรรทัด, $$...$$ บรรทัดเดี่ยวกึ่งกลาง) ด้วย WpfMath (MIT)
/// ไม่มี $ = เป็น TextBlock ธรรมดา · LaTeX ผิดรูป: ไม่ throw แสดงข้อความดิบ (ShowErrors=true = ขีดเส้นแดงจาง + tooltip)
/// สืบทอด FontSize/Foreground/FontFamily/FontWeight จาก parent เหมือน TextBlock
/// </summary>
public sealed class MathTextBlock : Decorator
{
    public static readonly DependencyProperty TextProperty = DependencyProperty.Register(
        nameof(Text), typeof(string), typeof(MathTextBlock), new PropertyMetadata("", OnChanged));
    public static readonly DependencyProperty TextWrappingProperty = DependencyProperty.Register(
        nameof(TextWrapping), typeof(TextWrapping), typeof(MathTextBlock), new PropertyMetadata(TextWrapping.Wrap, OnChanged));
    public static readonly DependencyProperty LineHeightProperty = DependencyProperty.Register(
        nameof(LineHeight), typeof(double), typeof(MathTextBlock), new PropertyMetadata(double.NaN, OnChanged));
    public static readonly DependencyProperty ShowErrorsProperty = DependencyProperty.Register(
        nameof(ShowErrors), typeof(bool), typeof(MathTextBlock), new PropertyMetadata(false, OnChanged));
    public static readonly DependencyProperty FontSizeProperty = TextElement.FontSizeProperty.AddOwner(typeof(MathTextBlock),
        new FrameworkPropertyMetadata(SystemFonts.MessageFontSize, FrameworkPropertyMetadataOptions.Inherits, OnChanged));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(MathTextBlock),
        new FrameworkPropertyMetadata(SystemColors.ControlTextBrush, FrameworkPropertyMetadataOptions.Inherits, OnChanged));
    public static readonly DependencyProperty FontFamilyProperty = TextElement.FontFamilyProperty.AddOwner(typeof(MathTextBlock));
    public static readonly DependencyProperty FontWeightProperty = TextElement.FontWeightProperty.AddOwner(typeof(MathTextBlock));

    public string Text { get => (string)GetValue(TextProperty); set => SetValue(TextProperty, value); }
    public TextWrapping TextWrapping { get => (TextWrapping)GetValue(TextWrappingProperty); set => SetValue(TextWrappingProperty, value); }
    public double LineHeight { get => (double)GetValue(LineHeightProperty); set => SetValue(LineHeightProperty, value); }
    public bool ShowErrors { get => (bool)GetValue(ShowErrorsProperty); set => SetValue(ShowErrorsProperty, value); }
    public double FontSize { get => (double)GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }
    public FontFamily FontFamily { get => (FontFamily)GetValue(FontFamilyProperty); set => SetValue(FontFamilyProperty, value); }
    public FontWeight FontWeight { get => (FontWeight)GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }

    /// <summary>มีสูตรที่แปลงไม่ได้ในข้อความล่าสุดหรือไม่</summary>
    public bool HasError { get; private set; }

    public MathTextBlock() { Rebuild(); }

    private static void OnChanged(DependencyObject d, DependencyPropertyChangedEventArgs e) => ((MathTextBlock)d).Rebuild();

    private void Rebuild()
    {
        var text = Text ?? "";
        HasError = false;
        var segs = MathSegmenter.Split(text);
        if (segs.All(s => s.Kind == MathSegmentKind.Text))
        {
            // ไม่มีสูตร: TextBlock ธรรมดา (\$ ถูกแปลงเป็น $)
            Child = NewParagraph(MathSegmenter.ContainsMath(text) ? string.Concat(segs.Select(s => s.Value)) : text);
            return;
        }

        var panel = new StackPanel();
        double maxDepth = 0;
        var para = NewParagraph(null);
        bool paraHasContent = false;
        void FlushPara()
        {
            if (paraHasContent)
            {
                if (maxDepth > 0)
                {
                    // มีสูตร: เผื่อที่ใต้ย่อหน้าให้ส่วนห้อยใต้ baseline (เศษส่วน/ตัวห้อย) ไม่ล้นออกนอกกรอบ
                    para.Margin = new Thickness(0, 0, 0, maxDepth * 0.6);
                }
                panel.Children.Add(para);
            }
            para = NewParagraph(null); paraHasContent = false; maxDepth = 0;
        }

        foreach (var seg in segs)
        {
            switch (seg.Kind)
            {
                case MathSegmentKind.Text:
                    para.Inlines.Add(new Run(seg.Value)); paraHasContent = true; break;
                case MathSegmentKind.Inline:
                {
                    var el = TryRender(seg.Value, false);
                    if (el is null) para.Inlines.Add(ErrorRun("$" + seg.Value + "$"));
                    else
                    {
                        // ขอบล่างของ InlineUIContainer อยู่ที่ baseline ของข้อความ -> เลื่อนลงเท่า depth ของสูตร
                        // ขอบล่างของ InlineUIContainer อยู่ที่ baseline -> เลื่อนวาดลงเท่า depth (เผื่อที่ใต้บรรทัดด้วย LineHeight ตอน flush)
                        maxDepth = Math.Max(maxDepth, el.Depth);
                        // สูตรสูงกว่า LineHeight (เศษส่วน/ซิกมา): ให้บรรทัดขยายตามสูตร ไม่ให้ส่วนบนล้นขอบบนจนถูกตัด
                        if (!double.IsNaN(LineHeight)) para.LineStackingStrategy = LineStackingStrategy.MaxHeight;
                        para.Inlines.Add(new InlineUIContainer(el) { BaselineAlignment = BaselineAlignment.Baseline });
                    }
                    paraHasContent = true; break;
                }
                default:
                {
                    FlushPara();
                    var el = TryRender(seg.Value, true);
                    if (el is null)
                    {
                        var p = NewParagraph(null); p.Inlines.Add(ErrorRun("$$" + seg.Value + "$$")); panel.Children.Add(p);
                    }
                    else
                    {
                        el.HorizontalAlignment = HorizontalAlignment.Center;
                        el.Margin = new Thickness(0, 6, 0, 6);
                        panel.Children.Add(el);
                    }
                    break;
                }
            }
        }
        FlushPara();
        Child = panel;
    }

    private TextBlock NewParagraph(string? text)
    {
        var tb = new TextBlock { TextWrapping = TextWrapping };
        // ผูกฟอนต์กับ MathTextBlock ตรงๆ: ย่อหน้าที่มี Run + InlineUIContainer ไม่ได้ค่า FontSize ผ่าน property inheritance
        // (ข้อความไทยบรรทัดเดียวกับสูตรเหลือ ~12px) จึงไม่พึ่งการสืบทอด
        foreach (var dp in new[] { TextBlock.FontSizeProperty, TextBlock.ForegroundProperty, TextBlock.FontFamilyProperty, TextBlock.FontWeightProperty })
            tb.SetBinding(dp, new System.Windows.Data.Binding(dp.Name) { Source = this });
        if (!double.IsNaN(LineHeight)) { tb.LineHeight = LineHeight; tb.LineStackingStrategy = LineStackingStrategy.BlockLineHeight; }
        if (text is not null) tb.Text = text;
        return tb;
    }

    private Run ErrorRun(string raw)
    {
        HasError = true;
        var run = new Run(raw);
        if (ShowErrors)
        {
            var pen = new Pen(new SolidColorBrush(Color.FromRgb(0xE0, 0x4B, 0x4B)), 1) { DashStyle = DashStyles.Dot };
            pen.Freeze();
            run.TextDecorations = new TextDecorationCollection { new TextDecoration(TextDecorationLocation.Underline, pen, 2, TextDecorationUnit.Pixel, TextDecorationUnit.Pixel) };
            run.ToolTip = "สูตร LaTeX ไม่ถูกต้อง · ตรวจวงเล็บ { } และคำสั่ง";
        }
        return run;
    }

    /// <summary>WpfMath ไม่รู้จักบางคำสั่งที่ครูใช้บ่อย: แปลงเป็นคำสั่งที่เทียบเท่า</summary>
    internal static string Normalize(string latex) => latex
        .Replace(@"\dfrac", @"\frac").Replace(@"\tfrac", @"\frac")
        .Replace(@"\qquad", @"\;\;\;\;\;\;").Replace(@"\quad", @"\;\;\;");

    private FormulaVisual? TryRender(string latex, bool display)
    {
        try
        {
            var formula = new TexFormulaParser().Parse(Normalize(latex));
            // ใช้ Display style เสมอ (เศษส่วนในบรรทัดอ่านง่ายกว่า) · scale ของ WpfMath = DIP ของ em · ฟอนต์ไทยตัวใหญ่กว่าละติน จึงขยายเล็กน้อย
            var renderer = formula.GetRenderer(TexStyle.Display, FontSize * (display ? 1.15 : 1.05), "Arial", Foreground, Brushes.Transparent);
            return new FormulaVisual(renderer, Foreground);
        }
        catch
        {
            return null;
        }
    }
}
