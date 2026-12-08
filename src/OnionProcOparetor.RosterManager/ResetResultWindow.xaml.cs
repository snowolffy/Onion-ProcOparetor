using System.ComponentModel;
using System.Windows;
using OnionProcOparetor.RosterManager.Models;
using OnionProcOparetor.RosterManager.Services;

namespace OnionProcOparetor.RosterManager;

/// <summary>r4: แสดงรหัสผ่านใหม่ (ครั้งเดียว) หลังรีเซ็ต/เพิ่มนักเรียน · ใช้ได้ทั้ง 1 คนและหลายคน</summary>
public partial class ResetResultWindow : Window
{
    private readonly List<PasswordSlipDto> _slips;

    /// <summary>true = ผู้ใช้กด "พิมพ์ใบรหัส" - ผู้เรียกเปิด PrintSlipsWindow ต่อ</summary>
    public bool PrintRequested { get; private set; }

    private sealed record Row(string StudentCode, string FullName, string Display);

    public ResetResultWindow(string title, List<PasswordSlipDto> slips)
    {
        InitializeComponent();
        _slips = slips;
        Title = title;
        Shell.Title = title;
        NoteText.Text = "รหัสใหม่แสดงครั้งเดียว ปิดหน้านี้แล้วดูไม่ได้อีก · นักเรียนต้องเปลี่ยนรหัสตอนล็อกอินครั้งแรก";
        PrintButton.Content = $"พิมพ์ใบรหัส {slips.Count} ใบ";
        SlipList.ItemsSource = slips.Select(s => new Row(s.StudentCode, s.FullName, Spaced(s.Password))).ToList();
    }

    /// <summary>"482913" แสดงเป็น "482 913" อ่านง่ายตอนอ่านให้นักเรียนฟัง (ตัวที่คัดลอก/พิมพ์เป็นรหัสจริงไม่มีช่องว่าง)</summary>
    private static string Spaced(string password) =>
        password.Length == 6 && password.All(char.IsDigit) ? $"{password[..3]} {password[3..]}" : password;

    private void CopyButton_Click(object sender, RoutedEventArgs e)
    {
        var text = string.Join(Environment.NewLine,
            new[] { "รหัส\tชื่อ-สกุล\tรหัสผ่านใหม่" }.Concat(_slips.Select(s => $"{s.StudentCode}\t{s.FullName}\t{s.Password}")));
        try
        {
            Clipboard.SetText(text);
            ToastService.Success($"คัดลอกรหัสผ่าน {_slips.Count} คนแล้ว");
        }
        catch (Exception ex)
        {
            ToastService.Error($"คัดลอกไม่สำเร็จ: {ex.Message}");
        }
    }

    private void PrintButton_Click(object sender, RoutedEventArgs e)
    {
        PrintRequested = true;
        DialogResult = true;
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        // ปิดโดยยังไม่พิมพ์ = ถามก่อน (รหัสดูไม่ได้อีกหลังปิด) · ปุ่มพิมพ์ข้ามการถาม
        if (PrintRequested) return;
        if (!ConfirmWindow.Ask(this, "ปิดโดยไม่พิมพ์?", "รหัสผ่านใหม่จะดูไม่ได้อีก ถ้ายังไม่ได้พิมพ์หรือคัดลอกไว้ต้องออกรหัสใหม่", "ปิดโดยไม่พิมพ์", danger: true))
        {
            e.Cancel = true;
        }
    }
}
