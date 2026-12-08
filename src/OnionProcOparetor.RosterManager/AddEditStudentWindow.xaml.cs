using System.Windows;
using System.Windows.Controls;
using OnionProcOparetor.RosterManager.Models;
using OnionProcOparetor.RosterManager.Services;

namespace OnionProcOparetor.RosterManager;

public partial class AddEditStudentWindow : Window
{
    private const string NewRoomLabel = "ห้องใหม่…";

    private readonly ApiClient _api;
    private readonly StudentDto? _editing;
    private readonly IReadOnlyList<StudentDto> _existing;
    private bool _ready;

    /// <summary>มีค่าเฉพาะตอนเพิ่มนักเรียนใหม่สำเร็จ (ไม่มีตอนแก้ไข - แก้ไขไม่แตะรหัสผ่าน) - ผู้เรียกเอาไปแสดงหน้ารหัสใหม่ (r4) + พิมพ์ต่อ</summary>
    public PasswordSlipDto? CreatedSlip { get; private set; }

    /// <param name="existing">นักเรียนทั้งหมดที่โหลดไว้ - ใช้เช็ครหัสซ้ำทันทีและเติมรายการห้อง</param>
    /// <param name="defaultRoom">ห้องที่เลือกไว้ล่วงหน้าตอนเพิ่ม (เช่นห้องที่เปิดดูอยู่)</param>
    public AddEditStudentWindow(ApiClient api, StudentDto? editing, IReadOnlyList<StudentDto>? existing = null, string? defaultRoom = null)
    {
        InitializeComponent();
        _api = api;
        _editing = editing;
        _existing = existing ?? new List<StudentDto>();

        var rooms = _existing.Select(s => s.ClassName).Distinct().OrderBy(c => c, Natural.Comparer).ToList();
        foreach (var room in rooms) RoomBox.Items.Add(room);
        RoomBox.Items.Add(NewRoomLabel);

        if (editing is null)
        {
            Title = "เพิ่มนักเรียน";
            Shell.Title = "เพิ่มนักเรียน";
            RoomBox.SelectedItem = defaultRoom is not null && rooms.Contains(defaultRoom) ? defaultRoom : rooms.Count > 0 ? rooms[0] : NewRoomLabel;
        }
        else
        {
            Title = "แก้ข้อมูลนักเรียน";
            Shell.Title = "แก้ข้อมูลนักเรียน";
            Shell.Subtitle = $"{editing.StudentCode} · {editing.FullName}";
            StudentCodeBox.Text = editing.StudentCode;
            FullNameBox.Text = editing.FullName;
            EmailBox.Text = editing.SchoolEmail ?? string.Empty;
            RoomBox.SelectedItem = editing.ClassName;
            // แก้ไขไม่แตะรหัสผ่านเลย (รีเซ็ตเป็นปุ่มแยก) - ตรงกับ PUT /api/students/{id} ที่ไม่มี field รหัสผ่าน
            PasswordPanel.Visibility = Visibility.Collapsed;
            SaveButton.Content = "บันทึกการแก้ไข";
        }

        _ready = true;
        Validate();
        StudentCodeBox.Focus();
    }

    private string SelectedRoom =>
        RoomBox.SelectedItem as string == NewRoomLabel ? NewRoomBox.Text.Trim() : RoomBox.SelectedItem as string ?? string.Empty;

    private void RoomBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var isNew = RoomBox.SelectedItem as string == NewRoomLabel;
        NewRoomBox.Visibility = isNew ? Visibility.Visible : Visibility.Collapsed;
        if (isNew && _ready) NewRoomBox.Focus();
        Validate();
    }

    private void Password_ModeChanged(object sender, RoutedEventArgs e)
    {
        if (PasswordBox is null) return;
        PasswordBox.IsEnabled = CustomRadio.IsChecked == true;
        if (CustomRadio.IsChecked == true) PasswordBox.Focus();
    }

    private void Field_Changed(object sender, TextChangedEventArgs e) => Validate();

    /// <summary>ตรวจรหัสซ้ำทันที (กับรายชื่อที่โหลดไว้) + ช่องบังคับ · Server ยังตรวจซ้ำอีกชั้นตอนบันทึก (409)</summary>
    private void Validate()
    {
        if (!_ready) return;

        var code = StudentCodeBox.Text.Trim();
        var clash = code.Length == 0 ? null : _existing.FirstOrDefault(s => s.StudentCode == code && s.Id != _editing?.Id);
        if (clash is not null)
        {
            CodeError.Text = $"รหัส {code} มีอยู่แล้ว ({clash.FullName} · {clash.ClassName})";
            CodeError.Visibility = Visibility.Visible;
        }
        else
        {
            CodeError.Visibility = Visibility.Collapsed;
        }

        SaveButton.IsEnabled = clash is null && code.Length > 0 && FullNameBox.Text.Trim().Length > 0 && SelectedRoom.Length > 0;
    }

    private async void SaveButton_Click(object sender, RoutedEventArgs e)
    {
        var code = StudentCodeBox.Text.Trim();
        var name = FullNameBox.Text.Trim();
        var email = string.IsNullOrWhiteSpace(EmailBox.Text) ? null : EmailBox.Text.Trim();
        var className = SelectedRoom;

        if (code.Length == 0 || name.Length == 0 || className.Length == 0)
        {
            StatusText.Text = "กรุณากรอกรหัสนักเรียน ชื่อ-สกุล และห้อง";
            return;
        }

        SaveButton.IsEnabled = false;
        StatusText.Text = string.Empty;

        if (_editing is null)
        {
            string? password = null;
            if (CustomRadio.IsChecked == true)
            {
                password = PasswordBox.Text.Trim();
                if (password.Length == 0)
                {
                    StatusText.Text = "พิมพ์รหัสผ่านที่ต้องการ หรือเลือกแบบสุ่ม";
                    SaveButton.IsEnabled = true;
                    return;
                }
            }

            var (success, message, student, generatedPassword) = await _api.CreateStudentAsync(
                code, name, email, className, password, ForceChangeCheckBox.IsChecked == true);

            if (success && student is not null && generatedPassword is not null)
            {
                CreatedSlip = new PasswordSlipDto
                {
                    StudentCode = student.StudentCode,
                    FullName = student.FullName,
                    ClassName = student.ClassName,
                    SchoolEmail = student.SchoolEmail,
                    Password = generatedPassword
                };
                DialogResult = true;
                Close();
            }
            else
            {
                StatusText.Text = message;
                SaveButton.IsEnabled = true;
            }
        }
        else
        {
            var (success, message) = await _api.UpdateStudentAsync(_editing.Id, code, name, email, className);
            if (success)
            {
                DialogResult = true;
                Close();
            }
            else
            {
                StatusText.Text = message;
                SaveButton.IsEnabled = true;
            }
        }
    }

    private void CancelButton_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
