using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using OnionProcOparetor.Console.Services;

namespace OnionProcOparetor.Console.Controls;

/// <summary>
/// ตัวแสดง toast ของ <see cref="ToastService"/> - วางไว้ชั้นบนสุดของหน้าต่างหลักจุดเดียว
/// (DashboardWindow) ผูกกับ <see cref="ToastService.Items"/> ตรง ๆ จึงไม่ต้องมี code ส่งต่ออะไรเลย
///
/// P2-C3: ทับแผงข้างได้ ไม่ขยับหลบ · กดที่ไหนก็ได้บน toast = ปิด · มีแถบนับถอยหลังที่หยุดตอนชี้ค้าง
/// (ตัวนับเวลาจริงอยู่ที่ ToastService แถบนี้แค่แสดงผลตามเหตุการณ์ Restarted/Held/Resumed)
/// </summary>
public partial class ToastHost : UserControl
{
    public ToastHost()
    {
        InitializeComponent();
        ToastList.ItemsSource = ToastService.Items;
    }

    private static ToastItem? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as ToastItem;

    private void ActionLink_Click(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item)
        {
            ToastService.InvokeAction(item);
        }
    }

    private void Toast_MouseLeftButtonUp(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        // ลิงก์ "ดูผล" จัดการเองผ่าน Click (Button กลืน MouseUp ไว้แล้ว จึงไม่มาถึงตรงนี้)
        if (ItemOf(sender) is { } item)
        {
            ToastService.Dismiss(item);
        }
    }

    private void Toast_MouseEnter(object sender, System.Windows.Input.MouseEventArgs e)
    {
        if (ItemOf(sender) is { } item)
        {
            ToastService.Hold(item);
        }
    }

    private void Toast_MouseLeave(object sender, System.Windows.Input.MouseEventArgs e)
    {
        // toast อาจถูกปิดไปแล้วระหว่างที่เมาส์ยังชี้อยู่ - Release จะตั้ง timer ให้ของที่ไม่อยู่ในรายการเปล่า ๆ
        if (ItemOf(sender) is { } item && ToastService.Items.Contains(item))
        {
            ToastService.Release(item);
        }
    }

    // ---- แถบนับถอยหลัง: ScaleX 1 -> 0 ----

    private static void RunBar(ScaleTransform scale, double from, TimeSpan duration) =>
        scale.BeginAnimation(ScaleTransform.ScaleXProperty, new DoubleAnimation(from, 0, duration));

    private void CountBar_Loaded(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item || sender is not FrameworkElement bar)
        {
            return;
        }

        // สร้าง transform ในโค้ด - อันที่ประกาศใน DataTemplate ถูก freeze (animate ไม่ได้)
        var scale = new ScaleTransform(1, 1);
        bar.RenderTransform = scale;

        RunBar(scale, 1, item.Duration);
        item.Restarted += () => RunBar(scale, 1, item.Duration);
        item.Held += () =>
        {
            var current = scale.ScaleX;
            scale.BeginAnimation(ScaleTransform.ScaleXProperty, null);
            scale.ScaleX = current;
        };
        item.Resumed += () => RunBar(scale, scale.ScaleX, item.Remaining);
    }

    private void CountBar_Unloaded(object sender, RoutedEventArgs e)
    {
        // item.Restarted/Held/Resumed ยังผูกค้างกับ closure - item ถูกปล่อยพร้อม toast จึงไม่รั่ว
    }
}
