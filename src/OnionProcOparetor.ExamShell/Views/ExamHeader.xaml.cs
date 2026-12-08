using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OnionProcOparetor.ExamShell.Views;

/// <summary>หัวจอก่อน/หลังสอบ (Lobby, End) - host เรียก Set... ให้ทั้งสองจอเหมือนกัน</summary>
public partial class ExamHeader : UserControl
{
    public ExamHeader() => InitializeComponent();

    public void SetTitle(string title, int minutes)
    {
        TitleRun.Text = title;
        MetaRun.Text = minutes > 0 ? $" · {minutes} นาที" : "";
    }

    public void SetRight(string text) => RightText.Text = text;

    public void SetLogo(ImageSource? logo)
    {
        LogoImage.Source = logo;
        LogoImage.Visibility = logo is null ? Visibility.Collapsed : Visibility.Visible;
    }
}
