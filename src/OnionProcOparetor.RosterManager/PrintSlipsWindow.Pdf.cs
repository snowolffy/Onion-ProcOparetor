using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using OnionProcOparetor.RosterManager.Services;

namespace OnionProcOparetor.RosterManager;

/// <summary>P2-R2b: ปุ่ม "บันทึก PDF" เขียนไฟล์ PDF เอง (หน้า A4 = ภาพ JPEG ความละเอียด ~192 DPI ฝังใน PDF 1.4)
/// ไม่พึ่ง "Microsoft Print to PDF" (ที่จะถามที่เก็บไฟล์เองและทดสอบอัตโนมัติไม่ได้) · ใบรหัสเป็นภาพ = เลือก/คัดลอกข้อความไม่ได้</summary>
public partial class PrintSlipsWindow
{
    private const double PdfScale = 2.0; // 96 DPI x 2 = 192 DPI

    /// <summary>เรนเดอร์ทุกหน้าแล้วเขียนเป็น PDF · แจ้งผลที่ StatusText · ตั้ง _delivered เมื่อสำเร็จ</summary>
    private bool SavePdf(string path)
    {
        try
        {
            var pages = BuildPages();
            var jpegs = new List<byte[]>();
            for (var i = 0; i < pages.Count; i++)
            {
                jpegs.Add(RenderPageJpeg(BuildPageVisual(pages[i], i + 1, pages.Count)));
            }

            File.WriteAllBytes(path, BuildPdf(jpegs));
            _delivered = true;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Status.Online");
            StatusText.Text = $"บันทึก PDF แล้ว ({pages.Count} หน้า): {Path.GetFileName(path)}";
            ToastService.Success($"บันทึก PDF แล้ว ({pages.Count} หน้า)");
            return true;
        }
        catch (Exception ex)
        {
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Brush.Danger.Default");
            StatusText.Text = $"บันทึก PDF ไม่สำเร็จ: {ex.Message}";
            return false;
        }
    }

    private static byte[] RenderPageJpeg(FrameworkElement page)
    {
        page.Measure(new Size(PageWidth, PageHeight));
        page.Arrange(new Rect(0, 0, PageWidth, PageHeight));
        page.UpdateLayout();

        var bitmap = new RenderTargetBitmap((int)Math.Round(PageWidth * PdfScale), (int)Math.Round(PageHeight * PdfScale),
            96 * PdfScale, 96 * PdfScale, PixelFormats.Pbgra32);
        bitmap.Render(page);

        var encoder = new JpegBitmapEncoder { QualityLevel = 92 };
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    /// <summary>PDF ขั้นต่ำ: Catalog → Pages → (Page + Image(DCTDecode) + Content) ต่อหน้า · A4 = 595.28 x 841.89 pt</summary>
    internal static byte[] BuildPdf(IReadOnlyList<byte[]> jpegs)
    {
        const double w = 595.28, h = 841.89;
        using var ms = new MemoryStream();
        var offsets = new List<long>();

        void Write(string s) => ms.Write(Encoding.ASCII.GetBytes(s));
        void BeginObj(int id) { offsets.Add(ms.Position); Write($"{id} 0 obj\n"); }

        Write("%PDF-1.4\n");
        // object 1 = catalog, 2 = pages, หน้า i: page = 3+3i, image = 4+3i, content = 5+3i
        BeginObj(1);
        Write("<< /Type /Catalog /Pages 2 0 R >>\nendobj\n");
        BeginObj(2);
        Write($"<< /Type /Pages /Count {jpegs.Count} /Kids [{string.Join(" ", Enumerable.Range(0, jpegs.Count).Select(i => $"{3 + 3 * i} 0 R"))}] >>\nendobj\n");

        for (var i = 0; i < jpegs.Count; i++)
        {
            var pageId = 3 + 3 * i;
            var imgId = pageId + 1;
            var contentId = pageId + 2;

            BeginObj(pageId);
            Write($"<< /Type /Page /Parent 2 0 R /MediaBox [0 0 {w:0.##} {h:0.##}] /Resources << /XObject << /Im0 {imgId} 0 R >> >> /Contents {contentId} 0 R >>\nendobj\n");

            BeginObj(imgId);
            var pixelW = (int)Math.Round(PageWidth * PdfScale);
            var pixelH = (int)Math.Round(PageHeight * PdfScale);
            Write($"<< /Type /XObject /Subtype /Image /Width {pixelW} /Height {pixelH} /ColorSpace /DeviceRGB /BitsPerComponent 8 /Filter /DCTDecode /Length {jpegs[i].Length} >>\nstream\n");
            ms.Write(jpegs[i]);
            Write("\nendstream\nendobj\n");

            BeginObj(contentId);
            var content = $"q {w:0.##} 0 0 {h:0.##} 0 0 cm /Im0 Do Q";
            Write($"<< /Length {content.Length} >>\nstream\n{content}\nendstream\nendobj\n");
        }

        var xrefPos = ms.Position;
        Write($"xref\n0 {offsets.Count + 1}\n0000000000 65535 f \n");
        foreach (var o in offsets) Write($"{o:D10} 00000 n \n");
        Write($"trailer\n<< /Size {offsets.Count + 1} /Root 1 0 R >>\nstartxref\n{xrefPos}\n%%EOF\n");
        return ms.ToArray();
    }
}
