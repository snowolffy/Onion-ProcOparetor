using System.Text;

namespace OnionProcOparetor.MathText;

/// <summary>ชนิดของชิ้นส่วนในข้อความที่มีสูตร</summary>
public enum MathSegmentKind { Text, Inline, Display }

public readonly record struct MathSegment(MathSegmentKind Kind, string Value);

/// <summary>
/// แยกข้อความโจทย์เป็นส่วนข้อความธรรมดา / สูตรแทรกบรรทัด ($...$) / สูตรบรรทัดเดี่ยว ($$...$$)
/// `\$` = เครื่องหมาย $ จริง · ตัวคั่นที่ไม่มีคู่ปิด = ถือเป็นข้อความธรรมดา (ไม่ throw)
/// </summary>
public static class MathSegmenter
{
    public static bool ContainsMath(string? text) => !string.IsNullOrEmpty(text) && text.Contains('$');

    public static List<MathSegment> Split(string? text)
    {
        var result = new List<MathSegment>();
        if (string.IsNullOrEmpty(text)) return result;
        var buf = new StringBuilder();
        void FlushText()
        {
            if (buf.Length > 0) { result.Add(new MathSegment(MathSegmentKind.Text, buf.ToString())); buf.Clear(); }
        }

        int i = 0, n = text.Length;
        while (i < n)
        {
            char c = text[i];
            if (c == '\\' && i + 1 < n && text[i + 1] == '$') { buf.Append('$'); i += 2; continue; }
            if (c != '$') { buf.Append(c); i++; continue; }

            bool display = i + 1 < n && text[i + 1] == '$';
            int open = display ? 2 : 1;
            int end = FindClose(text, i + open, display);
            if (end < 0 || end == i + open)
            {
                // ไม่มีคู่ปิด หรือว่างเปล่า: เก็บตัวคั่นเป็นข้อความตรงๆ
                buf.Append(text, i, open); i += open; continue;
            }
            FlushText();
            result.Add(new MathSegment(display ? MathSegmentKind.Display : MathSegmentKind.Inline, text.Substring(i + open, end - (i + open)).Trim()));
            i = end + open;
        }
        FlushText();
        return result;
    }

    private static int FindClose(string s, int from, bool display)
    {
        for (int j = from; j < s.Length; j++)
        {
            if (s[j] == '\\') { j++; continue; }
            if (s[j] != '$') continue;
            if (!display) return j;
            if (j + 1 < s.Length && s[j + 1] == '$') return j;
        }
        return -1;
    }
}
