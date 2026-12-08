using System.Windows;
using System.Windows.Controls;

namespace OnionProcOparetor.UI.Controls;

/// <summary>
/// P2-U1: สองแผงที่ลากเส้นแบ่งปรับขนาดได้ (GridSplitter) - ใช้ในคลังโจทย์ หน้าตรวจ และ log
///
/// <code>
/// &lt;controls:SplitPane FirstLength="280" MinFirst="160" MinSecond="240"&gt;
///     &lt;controls:SplitPane.First&gt;...รายการ...&lt;/controls:SplitPane.First&gt;
///     &lt;controls:SplitPane.Second&gt;...รายละเอียด...&lt;/controls:SplitPane.Second&gt;
/// &lt;/controls:SplitPane&gt;
/// </code>
/// Orientation=Horizontal (ค่าเริ่มต้น) = แผงซ้าย|ขวา · Vertical = บน/ล่าง
/// FirstLength เป็น GridLength (เลขพิกเซล หรือ "2*") · แผงที่สองกินที่เหลือเสมอ
/// </summary>
[System.Windows.Markup.ContentProperty(nameof(Second))]
public sealed class SplitPane : Grid
{
    public static readonly DependencyProperty FirstProperty = DependencyProperty.Register(
        nameof(First), typeof(UIElement), typeof(SplitPane), new PropertyMetadata(null, (d, _) => ((SplitPane)d).Rebuild()));
    public static readonly DependencyProperty SecondProperty = DependencyProperty.Register(
        nameof(Second), typeof(UIElement), typeof(SplitPane), new PropertyMetadata(null, (d, _) => ((SplitPane)d).Rebuild()));
    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
        nameof(Orientation), typeof(Orientation), typeof(SplitPane),
        new PropertyMetadata(Orientation.Horizontal, (d, _) => ((SplitPane)d).Rebuild()));
    public static readonly DependencyProperty FirstLengthProperty = DependencyProperty.Register(
        nameof(FirstLength), typeof(GridLength), typeof(SplitPane),
        new PropertyMetadata(new GridLength(1, GridUnitType.Star), (d, _) => ((SplitPane)d).Rebuild()));
    public static readonly DependencyProperty MinFirstProperty = DependencyProperty.Register(
        nameof(MinFirst), typeof(double), typeof(SplitPane), new PropertyMetadata(120.0, (d, _) => ((SplitPane)d).Rebuild()));
    public static readonly DependencyProperty MinSecondProperty = DependencyProperty.Register(
        nameof(MinSecond), typeof(double), typeof(SplitPane), new PropertyMetadata(120.0, (d, _) => ((SplitPane)d).Rebuild()));

    public UIElement? First { get => (UIElement?)GetValue(FirstProperty); set => SetValue(FirstProperty, value); }
    public UIElement? Second { get => (UIElement?)GetValue(SecondProperty); set => SetValue(SecondProperty, value); }
    public Orientation Orientation { get => (Orientation)GetValue(OrientationProperty); set => SetValue(OrientationProperty, value); }
    public GridLength FirstLength { get => (GridLength)GetValue(FirstLengthProperty); set => SetValue(FirstLengthProperty, value); }
    public double MinFirst { get => (double)GetValue(MinFirstProperty); set => SetValue(MinFirstProperty, value); }
    public double MinSecond { get => (double)GetValue(MinSecondProperty); set => SetValue(MinSecondProperty, value); }

    private readonly GridSplitter _splitter = new()
    {
        Focusable = false,
        ShowsPreview = false,
        ResizeBehavior = GridResizeBehavior.PreviousAndNext,
    };

    public SplitPane()
    {
        // ช่องจับโปร่งใส 10px + ตัวจับแคปซูลกว้าง 4px (ดู Style SplitPaneSplitter) · hover = เคอร์เซอร์ resize (Grid ทำให้เอง)
        _splitter.SetResourceReference(StyleProperty, "SplitPaneSplitter");
        Rebuild();
    }

    private void Rebuild()
    {
        Children.Clear();
        RowDefinitions.Clear();
        ColumnDefinitions.Clear();
        var horizontal = Orientation == Orientation.Horizontal;

        if (horizontal)
        {
            ColumnDefinitions.Add(new ColumnDefinition { Width = FirstLength, MinWidth = MinFirst });
            ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star), MinWidth = MinSecond });
            _splitter.Width = 10;
            _splitter.MaxWidth = 10;
            _splitter.MaxHeight = double.PositiveInfinity;
            _splitter.Height = double.NaN;
            _splitter.HorizontalAlignment = HorizontalAlignment.Center;
            _splitter.VerticalAlignment = VerticalAlignment.Stretch;
            _splitter.ResizeDirection = GridResizeDirection.Columns;
            SetRow(_splitter, 0);
            SetColumn(_splitter, 1);
        }
        else
        {
            RowDefinitions.Add(new RowDefinition { Height = FirstLength, MinHeight = MinFirst });
            RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star), MinHeight = MinSecond });
            _splitter.Height = 10;
            _splitter.MaxHeight = 10;
            _splitter.MaxWidth = double.PositiveInfinity;
            _splitter.Width = double.NaN;
            _splitter.HorizontalAlignment = HorizontalAlignment.Stretch;
            _splitter.VerticalAlignment = VerticalAlignment.Center;
            _splitter.ResizeDirection = GridResizeDirection.Rows;
            SetColumn(_splitter, 0);
            SetRow(_splitter, 1);
        }

        if (First is { } first)
        {
            SetRow(first, 0);
            SetColumn(first, 0);
            Children.Add(first);
        }

        Children.Add(_splitter);

        if (Second is { } second)
        {
            SetRow(second, horizontal ? 0 : 2);
            SetColumn(second, horizontal ? 2 : 0);
            Children.Add(second);
        }
    }
}
