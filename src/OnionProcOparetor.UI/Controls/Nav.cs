using System.Windows;

namespace OnionProcOparetor.UI.Controls;

/// <summary>
/// Attached property เล็ก ๆ สำหรับ sidebar ของ DashboardWindow
///
/// ทำไมต้องเป็น attached property ไม่ใช่ควบคุมจาก code-behind: sidebar สร้างจาก
/// <c>TabControl</c> เดิมทั้งดุ้น (panel ที่ <c>IsItemsHost="True"</c> ย้ายไปอยู่คอลัมน์ซ้าย
/// แล้วเปลี่ยน ItemContainerStyle เป็นแถวเมนู) ข้อดีคือ **ไม่ต้องแตะ event wiring หรือโค้ดเดิมเลย**
/// - <c>MainTabControl_SelectionChanged</c>, <c>ScreenViewTabItem</c>, <c>AuditLogTabItem</c>
/// ทุกอย่างทำงานเหมือนเดิมทุกประการ แต่แลกมาด้วยข้อจำกัดว่า TabItem แต่ละตัวเป็นแค่ "ItemContainer"
/// ที่เราส่งข้อมูลเพิ่มเข้าไปทาง property ปกติไม่ได้ (มีแค่ Header กับ Tag) - attached property
/// จึงเป็นช่องทางที่ถูกต้องสำหรับ "ไอคอน" กับ "หัวข้อกลุ่ม" ของแต่ละแถว
/// </summary>
public static class Nav
{
    /// <summary>
    /// ชื่อไอคอนแบบเดียวกับ Icon.razor (kebab-case) ที่จะโชว์หน้าข้อความในแถวเมนู
    /// ส่งต่อให้ <see cref="IconPresenter.Icon"/> ตรง ๆ
    /// </summary>
    public static readonly DependencyProperty IconProperty = DependencyProperty.RegisterAttached(
        "Icon", typeof(string), typeof(Nav), new FrameworkPropertyMetadata(string.Empty));

    public static string GetIcon(DependencyObject d) => (string)d.GetValue(IconProperty);
    public static void SetIcon(DependencyObject d, string value) => d.SetValue(IconProperty, value);

    /// <summary>
    /// หัวข้อกลุ่มที่จะแสดง "เหนือ" แถวนี้ - ตั้งเฉพาะแถวแรกของแต่ละกลุ่ม ที่เหลือปล่อยว่าง
    ///
    /// วิธีนี้แทนการทำ 3 panel แยกกัน เพราะ TabControl มี items host ได้ panel เดียวเท่านั้น
    /// (<c>IsItemsHost</c>) จะแทรก TextBlock หัวข้อคั่นกลางระหว่าง item ไม่ได้ - ให้แต่ละแถววาด
    /// หัวข้อของตัวเองแทน แล้วซ่อนเมื่อค่าว่าง ผลลัพธ์บนจอเหมือนกันทุกประการ
    /// </summary>
    public static readonly DependencyProperty GroupProperty = DependencyProperty.RegisterAttached(
        "Group", typeof(string), typeof(Nav), new FrameworkPropertyMetadata(string.Empty));

    public static string GetGroup(DependencyObject d) => (string)d.GetValue(GroupProperty);
    public static void SetGroup(DependencyObject d, string value) => d.SetValue(GroupProperty, value);

    /// <summary>M0-3: กลุ่มของแถวนี้กางอยู่ไหม (ใช้กับแถวแรกของกลุ่มที่วาดหัวกลุ่ม) - false = ลูกศร ▸</summary>
    public static readonly DependencyProperty GroupOpenProperty = DependencyProperty.RegisterAttached(
        "GroupOpen", typeof(bool), typeof(Nav), new FrameworkPropertyMetadata(true));

    public static bool GetGroupOpen(DependencyObject d) => (bool)d.GetValue(GroupOpenProperty);
    public static void SetGroupOpen(DependencyObject d, bool value) => d.SetValue(GroupOpenProperty, value);

    /// <summary>M0-3: ซ่อนตัวแถวเมนูแต่คงหัวกลุ่มไว้ (แถวแรกของกลุ่มที่พับ - แถวอื่นของกลุ่มใช้ Visibility.Collapsed ตรงๆ)</summary>
    public static readonly DependencyProperty RowHiddenProperty = DependencyProperty.RegisterAttached(
        "RowHidden", typeof(bool), typeof(Nav), new FrameworkPropertyMetadata(false));

    public static bool GetRowHidden(DependencyObject d) => (bool)d.GetValue(RowHiddenProperty);
    public static void SetRowHidden(DependencyObject d, bool value) => d.SetValue(RowHiddenProperty, value);

    /// <summary>ส่งผ่านชื่อกลุ่มที่ถูกกดหัว - bubble ขึ้นไปหาเจ้าของ TabControl (ดู <see cref="GroupHeaderClickEvent"/>)</summary>
    public sealed class GroupHeaderClickEventArgs : RoutedEventArgs
    {
        public GroupHeaderClickEventArgs(RoutedEvent routedEvent, object source, string group) : base(routedEvent, source)
        {
            Group = group;
        }

        /// <summary>ค่า <see cref="GroupProperty"/> ของแถวที่วาดหัวกลุ่มนี้ (= ชื่อที่แสดงของกลุ่ม)</summary>
        public string Group { get; }
    }

    public delegate void GroupHeaderClickEventHandler(object sender, GroupHeaderClickEventArgs e);

    /// <summary>
    /// M0-3: ผู้ใช้กดหัวกลุ่มใน sidebar · เป็น routed event (bubble) แทน static event เพื่อไม่ให้ DashboardWindow
    /// หลายรอบ (ล็อกอินใหม่) subscribe ค้างกันเอง - ฟังด้วย AddHandler ที่ DashboardWindow/TabControl
    /// </summary>
    public static readonly RoutedEvent GroupHeaderClickEvent = EventManager.RegisterRoutedEvent(
        "GroupHeaderClick", RoutingStrategy.Bubble, typeof(GroupHeaderClickEventHandler), typeof(Nav));

    public static void AddGroupHeaderClickHandler(DependencyObject d, GroupHeaderClickEventHandler handler) =>
        (d as UIElement)?.AddHandler(GroupHeaderClickEvent, handler);

    public static void RemoveGroupHeaderClickHandler(DependencyObject d, GroupHeaderClickEventHandler handler) =>
        (d as UIElement)?.RemoveHandler(GroupHeaderClickEvent, handler);

    /// <summary>ตั้งใน template ที่ element หัวกลุ่ม - ผูก MouseLeftButtonUp แล้วยิง <see cref="GroupHeaderClickEvent"/></summary>
    public static readonly DependencyProperty IsGroupHeaderProperty = DependencyProperty.RegisterAttached(
        "IsGroupHeader", typeof(bool), typeof(Nav), new PropertyMetadata(false, OnIsGroupHeaderChanged));

    public static bool GetIsGroupHeader(DependencyObject d) => (bool)d.GetValue(IsGroupHeaderProperty);
    public static void SetIsGroupHeader(DependencyObject d, bool value) => d.SetValue(IsGroupHeaderProperty, value);

    private static void OnIsGroupHeaderChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement element || e.NewValue is not true)
        {
            return;
        }

        element.MouseLeftButtonUp += (_, args) =>
        {
            // TemplatedParent ของ element ใน template = TabItem แถวนั้น · Group ของแถวนี้ = ชื่อกลุ่มที่หัวนี้แทน
            if (element.TemplatedParent is DependencyObject row)
            {
                element.RaiseEvent(new GroupHeaderClickEventArgs(GroupHeaderClickEvent, element, GetGroup(row)));
                args.Handled = true;
            }
        };
    }

    /// <summary>M0-3: ป้ายบทบาทข้างชื่อผู้ใช้ท้าย sidebar (เช่น "Admin") - ว่าง = ไม่แสดงป้าย</summary>
    public static readonly DependencyProperty UserRoleProperty = DependencyProperty.RegisterAttached(
        "UserRole", typeof(string), typeof(Nav), new FrameworkPropertyMetadata(string.Empty));

    public static string GetUserRole(DependencyObject d) => (string)d.GetValue(UserRoleProperty);
    public static void SetUserRole(DependencyObject d, string value) => d.SetValue(UserRoleProperty, value);

    /// <summary>
    /// sidebar หดอยู่หรือไม่ - ตั้งไว้ที่ TabControl ตัวเดียว แล้ว **ไหลลงไปเองทั้งต้นไม้** ด้วย
    /// <see cref="FrameworkPropertyMetadataOptions.Inherits"/> ทำให้ทั้งแถวเมนูทุกแถว หัวข้อกลุ่ม
    /// แบรนด์ และปุ่มท้าย sidebar รู้สถานะพร้อมกันโดยไม่ต้องเดินหา element ทีละตัวจาก code-behind
    /// (ซึ่งจะเปราะมากเพราะทุกอย่างอยู่ใน ControlTemplate คนละ namescope กัน)
    /// </summary>
    public static readonly DependencyProperty IsCollapsedProperty = DependencyProperty.RegisterAttached(
        "IsCollapsed", typeof(bool), typeof(Nav),
        new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.Inherits));

    public static bool GetIsCollapsed(DependencyObject d) => (bool)d.GetValue(IsCollapsedProperty);
    public static void SetIsCollapsed(DependencyObject d, bool value) => d.SetValue(IsCollapsedProperty, value);

    /// <summary>
    /// แถบบน (โลโก้สถานะ / แบนเนอร์เตือน / ข้อความสถานะ / ปุ่ม refresh) ที่จะถูกวางในคอลัมน์ขวา
    /// เหนือเนื้อหาแท็บ และ <see cref="StatusBarProperty"/> คือแถบล่างสุด
    ///
    /// ทำไมต้องส่งเข้ามาทาง attached property แทนที่จะเขียนไว้ใน ControlTemplate ตรง ๆ:
    /// **element ที่ประกาศอยู่ใน ControlTemplate จะไม่มี field ให้ code-behind เรียกถึงด้วย x:Name**
    /// (คนละ namescope) แต่ DashboardWindow.xaml.cs อ้างถึง StatusText อย่างเดียว 22 จุด บวก
    /// ServerLabel / GlobalOffBanner / FooterServerText / FooterUserText อีก - ย้ายเข้า template
    /// ตรง ๆ = ต้องแก้ code-behind ทุกจุดนั้น
    ///
    /// พอส่งเป็น "ค่า" ของ attached property แทน UI ก้อนนั้นยังถูกประกาศอยู่ใน DashboardWindow.xaml
    /// เหมือนเดิม จึงยังอยู่ใน namescope ของหน้าต่างและยังมี field ครบทุกตัว ส่วน template แค่เอา
    /// ContentPresenter ไปวางให้ถูกที่ - โครงหน้าจอเปลี่ยนทั้งหมดโดยไม่แตะ code-behind แม้แต่บรรทัดเดียว
    /// </summary>
    public static readonly DependencyProperty TopBarProperty = DependencyProperty.RegisterAttached(
        "TopBar", typeof(object), typeof(Nav), new FrameworkPropertyMetadata(null));

    public static object? GetTopBar(DependencyObject d) => d.GetValue(TopBarProperty);
    public static void SetTopBar(DependencyObject d, object? value) => d.SetValue(TopBarProperty, value);

    /// <summary>แถบสถานะล่างสุดของหน้าต่าง - เหตุผลเดียวกับ <see cref="TopBarProperty"/></summary>
    public static readonly DependencyProperty StatusBarProperty = DependencyProperty.RegisterAttached(
        "StatusBar", typeof(object), typeof(Nav), new FrameworkPropertyMetadata(null));

    public static object? GetStatusBar(DependencyObject d) => d.GetValue(StatusBarProperty);
    public static void SetStatusBar(DependencyObject d, object? value) => d.SetValue(StatusBarProperty, value);

    /// <summary>
    /// UI-13: ชื่อผู้ใช้ที่แสดงในแถวผู้ใช้ท้าย sidebar - ตั้งจาก code-behind ที่ TabControl แล้ว template
    /// ผูกผ่าน TemplatedParent (element ใน template ไม่มี field ให้ code-behind เรียกตรง ๆ - เหตุผลเดียวกับ TopBar)
    /// </summary>
    public static readonly DependencyProperty UserNameProperty = DependencyProperty.RegisterAttached(
        "UserName", typeof(string), typeof(Nav), new FrameworkPropertyMetadata(string.Empty));

    public static string GetUserName(DependencyObject d) => (string)d.GetValue(UserNameProperty);
    public static void SetUserName(DependencyObject d, string value) => d.SetValue(UserNameProperty, value);
}
