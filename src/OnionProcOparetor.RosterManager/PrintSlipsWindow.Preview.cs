using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Effects;

namespace OnionProcOparetor.RosterManager;

/// <summary>P2-R2b: ตัวอย่างหน้ากระดาษแบบโปรแกรมอ่าน PDF (r12) - หน้าเรียงลงล่าง · ซูม −/+ · Ctrl+ล้อเมาส์ซูม (ตรึงจุดใต้เมาส์) ·
/// ล้อเมาส์เลื่อน · ลากเลื่อน · พอดีหน้า/พอดีความกว้าง (ปรับตามขนาดหน้าต่างเอง) · ‹ หน้า x / y ›</summary>
public partial class PrintSlipsWindow
{
    private enum FitMode { None, Page, Width }

    private const double MinZoom = 0.25;
    private const double MaxZoom = 4.0;
    private const double PageGap = 16;
    private static readonly double[] ZoomSteps = { 0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0 };

    private readonly ScaleTransform _scale = new(1, 1);
    private FitMode _fit = FitMode.Width;
    private double _zoom = 1.0;
    private bool _panning;
    private Point _panStart;
    private double _panStartH, _panStartV;
    private readonly List<FrameworkElement> _pageHosts = new();

    /// <summary>ซูมปัจจุบัน (1.0 = 100%) - ให้เครื่องมือจับภาพ/ทดสอบอ่านค่า</summary>
    internal double Zoom => _zoom;

    /// <summary>สร้างหน้าตัวอย่างใหม่ทั้งหมด (เปลี่ยนตัวเลือก/สลับโหมด) - คงระดับซูม/ตำแหน่งเลื่อนเดิมไว้</summary>
    private void RebuildPreview(object? sender, RoutedEventArgs e)
    {
        if (!_ready) return;

        var pages = BuildPages();
        PagesPanel.LayoutTransform = _scale;
        PagesPanel.Children.Clear();
        _pageHosts.Clear();
        for (var i = 0; i < pages.Count; i++)
        {
            var visual = BuildPageVisual(pages[i], i + 1, pages.Count);
            var host = new Border
            {
                Width = PageWidth,
                Height = PageHeight,
                Background = Brushes.White,
                Margin = new Thickness(0, 0, 0, i == pages.Count - 1 ? 0 : PageGap),
                Child = visual,
                Effect = new DropShadowEffect { BlurRadius = 14, ShadowDepth = 3, Opacity = 0.25, Color = Colors.Black }
            };
            PagesPanel.Children.Add(host);
            _pageHosts.Add(host);
        }

        ApplyFitIfNeeded();
        UpdatePageIndicator();
    }

    // ==================== ซูม ====================

    private void SetZoom(double zoom, Point? anchor = null)
    {
        zoom = Math.Clamp(zoom, MinZoom, MaxZoom);
        var old = _zoom;
        // จุดใต้เมาส์ (หรือกลางจอ) ในพิกัดเนื้อหาที่ซูม 1.0 - ต้องคงอยู่ที่เดิมหลังซูม
        var a = anchor ?? new Point(Viewer.ViewportWidth / 2, Viewer.ViewportHeight / 2);
        var cx = (Viewer.HorizontalOffset + a.X) / old;
        var cy = (Viewer.VerticalOffset + a.Y) / old;

        _zoom = zoom;
        _scale.ScaleX = _scale.ScaleY = zoom;
        ZoomText.Text = $"{Math.Round(zoom * 100)}%";

        Viewer.UpdateLayout();
        Viewer.ScrollToHorizontalOffset(Math.Max(0, cx * zoom - a.X));
        Viewer.ScrollToVerticalOffset(Math.Max(0, cy * zoom - a.Y));
    }

    private void ZoomOut_Click(object sender, RoutedEventArgs e)
    {
        _fit = FitMode.None;
        var smaller = ZoomSteps.Where(z => z < _zoom - 0.005).DefaultIfEmpty(MinZoom).Max();
        SetZoom(smaller);
    }

    private void ZoomIn_Click(object sender, RoutedEventArgs e)
    {
        _fit = FitMode.None;
        var larger = ZoomSteps.Where(z => z > _zoom + 0.005).DefaultIfEmpty(MaxZoom).Min();
        SetZoom(larger);
    }

    private void FitPage_Click(object sender, RoutedEventArgs e)
    {
        _fit = FitMode.Page;
        ApplyFitIfNeeded();
    }

    private void FitWidth_Click(object sender, RoutedEventArgs e)
    {
        _fit = FitMode.Width;
        ApplyFitIfNeeded();
    }

    /// <summary>ซูมให้พอดีหน้า/ความกว้างตามขนาดช่องมองปัจจุบัน (เรียกซ้ำเมื่อหน้าต่างเปลี่ยนขนาดตราบที่ยังอยู่ในโหมดพอดี)</summary>
    private void ApplyFitIfNeeded()
    {
        if (_fit == FitMode.None || Viewer.ActualWidth < 50 || Viewer.ActualHeight < 50) return;

        // เผื่อขอบ margin ของ PagesPanel (28 ทั้งสองข้าง) และแถบเลื่อนแนวตั้ง
        const double pad = 28 * 2;
        var availW = Viewer.ActualWidth - pad - SystemParameters.VerticalScrollBarWidth;
        var availH = Viewer.ActualHeight - pad;
        var byWidth = availW / PageWidth;
        var byPage = Math.Min(byWidth, availH / PageHeight);
        var target = _fit == FitMode.Width ? byWidth : byPage;

        _zoom = Math.Clamp(target, MinZoom, MaxZoom);
        _scale.ScaleX = _scale.ScaleY = _zoom;
        ZoomText.Text = $"{Math.Round(_zoom * 100)}%";
        Viewer.UpdateLayout();
        if (_fit == FitMode.Page) ScrollToPage(CurrentPageIndex());
    }

    private void Viewer_SizeChanged(object sender, SizeChangedEventArgs e) => ApplyFitIfNeeded();

    // ==================== ล้อเมาส์ / ลากเลื่อน ====================

    private void Viewer_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0) return; // ล้อเฉยๆ = ScrollViewer เลื่อนเอง

        _fit = FitMode.None;
        var factor = Math.Pow(1.1, e.Delta / 120.0);
        SetZoom(_zoom * factor, e.GetPosition(Viewer));
        e.Handled = true;
    }

    private static bool IsOverScrollBar(DependencyObject? source)
    {
        while (source is not null)
        {
            if (source is ScrollBar) return true;
            source = source is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source);
        }

        return false;
    }

    private void Viewer_MouseDown(object sender, MouseButtonEventArgs e)
    {
        if (IsOverScrollBar(e.OriginalSource as DependencyObject)) return;
        _panning = true;
        _panStart = e.GetPosition(Viewer);
        _panStartH = Viewer.HorizontalOffset;
        _panStartV = Viewer.VerticalOffset;
        Viewer.CaptureMouse();
        Viewer.Cursor = Cursors.ScrollAll;
    }

    private void Viewer_MouseMove(object sender, MouseEventArgs e)
    {
        if (!_panning) return;
        var p = e.GetPosition(Viewer);
        Viewer.ScrollToHorizontalOffset(_panStartH - (p.X - _panStart.X));
        Viewer.ScrollToVerticalOffset(_panStartV - (p.Y - _panStart.Y));
    }

    private void Viewer_MouseUp(object sender, MouseButtonEventArgs e) => EndPan();

    private void Viewer_LostCapture(object sender, MouseEventArgs e) => EndPan();

    private void EndPan()
    {
        if (!_panning) return;
        _panning = false;
        Viewer.ReleaseMouseCapture();
        Viewer.Cursor = Cursors.Hand;
    }

    /// <summary>ทดสอบตรรกะลากเลื่อนโดยไม่ต้องใช้เมาส์จริง (dx,dy = ระยะที่ลากเป็นพิกเซลหน้าจอ)</summary>
    internal void DebugPan(double dx, double dy)
    {
        Viewer.ScrollToHorizontalOffset(Viewer.HorizontalOffset - dx);
        Viewer.ScrollToVerticalOffset(Viewer.VerticalOffset - dy);
    }

    /// <summary>ทดสอบ Ctrl+ล้อเมาส์ผ่านตรรกะเดียวกับ handler (anchor = ตำแหน่งในช่องมอง)</summary>
    internal void DebugWheelZoom(int delta, Point anchor)
    {
        _fit = FitMode.None;
        SetZoom(_zoom * Math.Pow(1.1, delta / 120.0), anchor);
    }

    internal void DebugSetZoom(double zoom)
    {
        _fit = FitMode.None;
        SetZoom(zoom);
    }

    internal void DebugFit(bool page)
    {
        _fit = page ? FitMode.Page : FitMode.Width;
        ApplyFitIfNeeded();
    }

    internal (double H, double V, double Zoom) DebugOffsets() => (Viewer.HorizontalOffset, Viewer.VerticalOffset, _zoom);

    // ==================== หน้า x / y ====================

    private void Viewer_ScrollChanged(object sender, ScrollChangedEventArgs e) => UpdatePageIndicator();

    /// <summary>หน้าที่ครอบกลางช่องมองอยู่ (0-based) · ไม่มีหน้าใดครอบ = หน้าที่ใกล้กลางช่องมองที่สุด</summary>
    private int CurrentPageIndex()
    {
        if (_pageHosts.Count == 0 || Viewer.ViewportHeight <= 0) return 0;
        var mid = Viewer.ViewportHeight / 2;
        var best = 0;
        var bestDist = double.MaxValue;
        for (var i = 0; i < _pageHosts.Count; i++)
        {
            if (!_pageHosts[i].IsLoaded) continue;
            var top = _pageHosts[i].TransformToAncestor(Viewer).Transform(new Point(0, 0)).Y;
            var bottom = top + PageHeight * _zoom;
            var dist = mid >= top && mid <= bottom ? 0 : Math.Min(Math.Abs(mid - top), Math.Abs(mid - bottom));
            if (dist < bestDist)
            {
                bestDist = dist;
                best = i;
            }
        }

        return best;
    }

    private void UpdatePageIndicator()
    {
        var count = Math.Max(1, _pageHosts.Count);
        var current = CurrentPageIndex();
        PageIndicatorText.Text = $"หน้า {current + 1} / {count}";
        PrevPageButton.IsEnabled = current > 0;
        NextPageButton.IsEnabled = current < count - 1;
    }

    private void ScrollToPage(int index)
    {
        if (index < 0 || index >= _pageHosts.Count) return;
        Viewer.UpdateLayout();
        var top = _pageHosts[index].TransformToAncestor(Viewer).Transform(new Point(0, 0)).Y;
        Viewer.ScrollToVerticalOffset(Math.Max(0, Viewer.VerticalOffset + top - 14));
    }

    private void PrevPage_Click(object sender, RoutedEventArgs e) => ScrollToPage(CurrentPageIndex() - 1);

    private void NextPage_Click(object sender, RoutedEventArgs e) => ScrollToPage(CurrentPageIndex() + 1);
}
