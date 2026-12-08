using System.Windows;
using System.Windows.Controls;

namespace OnionProcOparetor.RosterManager;

public partial class TextInputWindow : Window
{
    private const string NewRoomLabel = "ห้องใหม่…";
    private bool _useChoices;

    public TextInputWindow()
    {
        InitializeComponent();
    }

    public static string? Ask(Window? owner, string title, string message, string defaultValue = "")
    {
        var window = new TextInputWindow { Owner = owner, Title = title };
        window.Shell.Title = title;
        window.MessageText.Text = message;
        window.InputBox.Text = defaultValue;
        window.InputBox.Focus();
        window.InputBox.SelectAll();

        return window.ShowDialog() == true ? window.InputBox.Text.Trim() : null;
    }

    /// <summary>เลือกจากรายการที่มี + "ห้องใหม่…" (พิมพ์ชื่อเอง) - ใช้กับย้ายห้อง</summary>
    public static string? AskChoice(Window? owner, string title, string message, IEnumerable<string> options)
    {
        var window = Build(owner, title, message, options);
        if (window.ShowDialog() != true) return null;
        return window.ChoiceBox.SelectedItem as string == NewRoomLabel
            ? window.InputBox.Text.Trim()
            : window.ChoiceBox.SelectedItem as string;
    }

    private static TextInputWindow Build(Window? owner, string title, string message, IEnumerable<string> options)
    {
        var window = new TextInputWindow { Owner = owner, Title = title, _useChoices = true };
        window.Shell.Title = title;
        window.MessageText.Text = message;
        foreach (var o in options) window.ChoiceBox.Items.Add(o);
        window.ChoiceBox.Items.Add(NewRoomLabel);
        window.ChoiceBox.Visibility = Visibility.Visible;
        window.InputBox.Visibility = Visibility.Collapsed;
        window.ChoiceBox.SelectedIndex = 0;
        return window;
    }

#if DEBUG
    /// <summary>ตัวอย่างไม่แสดง modal - ไว้จับภาพตรวจ UI เท่านั้น</summary>
    internal static TextInputWindow CreateForPreview(IEnumerable<string> options) =>
        Build(null, "ย้ายห้อง", "ย้าย 5 คนที่เลือกไปห้อง", options);
#endif

    private void ChoiceBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_useChoices) return;
        var isNew = ChoiceBox.SelectedItem as string == NewRoomLabel;
        InputBox.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;
        if (isNew) InputBox.Focus();
        UpdateOk();
    }

    private void InputBox_TextChanged(object sender, TextChangedEventArgs e) => UpdateOk();

    /// <summary>"ห้องใหม่…" ต้องพิมพ์ชื่อก่อนถึงกดตกลงได้</summary>
    private void UpdateOk()
    {
        if (OkButton is null) return;
        OkButton.IsEnabled = !_useChoices || ChoiceBox.SelectedItem as string != NewRoomLabel || InputBox.Text.Trim().Length > 0;
    }

    private void OkButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = true;
        Close();
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
