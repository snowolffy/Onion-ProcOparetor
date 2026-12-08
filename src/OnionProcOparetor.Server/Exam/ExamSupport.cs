using System.Text;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.SignalR;
using Microsoft.Extensions.Options;
using OnionProcOparetor.Server.Hubs;
using OnionProcOparetor.Server.Models;
using OnionProcOparetor.Server.Services;

namespace OnionProcOparetor.Server.Exam;

/// <summary>
/// ที่เก็บรูปประกอบโจทย์/ตัวเลือก: {storage root เดียวกับแจก/เก็บไฟล์}\exam-assets\{guid}.{ext}
/// ชื่อไฟล์ที่ Server สร้างเองเสมอ (ไม่ใช้ชื่อจากผู้ใช้) · จำกัดชนิดด้วยการตรวจ magic bytes ไม่เชื่อ Content-Type
/// </summary>
public class ExamAssetStore
{
    public const long MaxBytes = 5 * 1024 * 1024;

    private static readonly Regex NamePattern = new("^[0-9a-f]{32}\\.(png|jpg|gif|webp)$", RegexOptions.Compiled);

    private readonly IOptions<FileTransferOptions> _options;

    public ExamAssetStore(IOptions<FileTransferOptions> options) => _options = options;

    public string Directory =>
        Path.Combine(FileTransferPaths.ResolveStorageRoot(_options.Value), "exam-assets");

    /// <summary>ตรวจชนิดจากไฟล์จริง คืนนามสกุล (png/jpg/gif/webp) หรือ null ถ้าไม่ใช่รูปที่รองรับ</summary>
    public static string? DetectExtension(ReadOnlySpan<byte> h)
    {
        if (h.Length >= 8 && h[0] == 0x89 && h[1] == 0x50 && h[2] == 0x4E && h[3] == 0x47) return "png";
        if (h.Length >= 3 && h[0] == 0xFF && h[1] == 0xD8 && h[2] == 0xFF) return "jpg";
        if (h.Length >= 6 && h[0] == 'G' && h[1] == 'I' && h[2] == 'F' && h[3] == '8') return "gif";
        if (h.Length >= 12 && h[0] == 'R' && h[1] == 'I' && h[2] == 'F' && h[3] == 'F'
            && h[8] == 'W' && h[9] == 'E' && h[10] == 'B' && h[11] == 'P') return "webp";
        return null;
    }

    public static bool IsValidName(string? name) => name is not null && NamePattern.IsMatch(name);

    /// <summary>บันทึกรูป คืนชื่อไฟล์ หรือ (null, เหตุผล)</summary>
    public async Task<(string? Name, string? Error)> SaveAsync(Stream input)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[81920];
        int read;
        while ((read = await input.ReadAsync(buffer)) > 0)
        {
            ms.Write(buffer, 0, read);
            if (ms.Length > MaxBytes) return (null, $"ไฟล์ใหญ่เกิน {MaxBytes / 1024 / 1024} MB");
        }
        if (ms.Length == 0) return (null, "ไฟล์ว่าง");

        var bytes = ms.ToArray();
        var ext = DetectExtension(bytes);
        if (ext is null) return (null, "รองรับเฉพาะรูป PNG, JPG, GIF, WEBP");

        System.IO.Directory.CreateDirectory(Directory);
        var name = Guid.NewGuid().ToString("N") + "." + ext;
        await File.WriteAllBytesAsync(Path.Combine(Directory, name), bytes);
        return (name, null);
    }

    /// <summary>path ของรูป (null ถ้าชื่อไม่ถูกต้อง/ไม่มีไฟล์) - ตรวจชื่อด้วย regex กัน path traversal</summary>
    public string? Resolve(string? name)
    {
        if (!IsValidName(name)) return null;
        var full = Path.Combine(Directory, name!);
        return File.Exists(full) ? full : null;
    }

    public static string ContentTypeOf(string name) => Path.GetExtension(name).ToLowerInvariant() switch
    {
        ".png" => "image/png",
        ".jpg" => "image/jpeg",
        ".gif" => "image/gif",
        ".webp" => "image/webp",
        _ => "application/octet-stream"
    };
}

/// <summary>
/// push ไป Console/OnlineConsole ผ่าน LabHub (group "console") - ใช้ method ฝั่ง client ใหม่ ไม่แตะของเดิม
///   ExamRoundChanged { roundId, state }       - สถานะรอบเปลี่ยน (เริ่ม/จบ/ต่อเวลา/ย้ายเครื่อง/ประกาศคะแนน)
///   ExamLiveChanged  { roundId, reason }      - มีอะไรเปลี่ยนในหน้าคุมสอบ ให้ดึง GET /api/exam/rounds/{id}/live ใหม่
/// ความคืบหน้าการตอบ (reason = "progress") ส่งไม่ถี่กว่า 1 ครั้ง/3 วินาที/รอบ กัน 40 เครื่องกดตอบพร้อมกันท่วม hub
/// </summary>
public class ExamNotifier
{
    private readonly IHubContext<LabHub> _hub;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, DateTime> _lastProgress = new();

    public ExamNotifier(IHubContext<LabHub> hub) => _hub = hub;

    public Task RoundChangedAsync(int roundId, ExamRoundState state) =>
        _hub.Clients.Group(LabHub.ConsoleGroupName)
            .SendAsync("ExamRoundChanged", new { roundId, state = state.ToString() });

    public Task LiveChangedAsync(int roundId, string reason)
    {
        if (reason == "progress")
        {
            var now = DateTime.UtcNow;
            var last = _lastProgress.GetOrAdd(roundId, DateTime.MinValue);
            if (now - last < TimeSpan.FromSeconds(3)) return Task.CompletedTask;
            _lastProgress[roundId] = now;
        }
        return _hub.Clients.Group(LabHub.ConsoleGroupName)
            .SendAsync("ExamLiveChanged", new { roundId, reason });
    }
}

/// <summary>CSV ตัวช่วย (RFC 4180 แบบย่อ) ใช้ทั้งนำเข้าโจทย์และส่งออกผลสอบ</summary>
public static class ExamCsv
{
    /// <summary>แยก CSV เป็นแถว/ช่อง รองรับ "..." ที่มี comma, ขึ้นบรรทัดใหม่, "" · ตัด BOM · ข้ามแถวว่างทั้งแถว</summary>
    public static List<List<string>> Parse(string text)
    {
        var rows = new List<List<string>>();
        if (text.Length > 0 && text[0] == '﻿') text = text[1..];
        var row = new List<string>();
        var sb = new StringBuilder();
        var inQuotes = false;
        var i = 0;
        while (i < text.Length)
        {
            var c = text[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < text.Length && text[i + 1] == '"') { sb.Append('"'); i += 2; continue; }
                    inQuotes = false; i++; continue;
                }
                sb.Append(c); i++;
            }
            else if (c == '"' && sb.Length == 0) { inQuotes = true; i++; }
            else if (c == ',') { row.Add(sb.ToString()); sb.Clear(); i++; }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < text.Length && text[i + 1] == '\n') i++;
                i++;
                row.Add(sb.ToString()); sb.Clear();
                if (row.Any(x => x.Length > 0)) rows.Add(row);
                row = new List<string>();
            }
            else { sb.Append(c); i++; }
        }
        row.Add(sb.ToString());
        if (row.Any(x => x.Length > 0)) rows.Add(row);
        return rows;
    }

    /// <summary>escape ช่อง CSV + กัน CSV/Excel formula injection (ขึ้นต้นด้วย = + - @ ใส่ ' นำหน้า)</summary>
    public static string Cell(object? value)
    {
        var s = value switch
        {
            null => string.Empty,
            DateTime d => d.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture),
            double d => d.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture),
            _ => Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) ?? string.Empty
        };
        if (s.Length > 0 && (s[0] == '=' || s[0] == '+' || s[0] == '-' || s[0] == '@' || s[0] == '\t' || s[0] == '\r'))
            s = "'" + s;
        return s.IndexOfAny(new[] { ',', '"', '\r', '\n' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }
}

/// <summary>
/// นำเข้าโจทย์จากตาราง (CSV UTF-8 หรือ Excel .xlsx · แถวแรกเป็นหัวคอลัมน์ ชื่อไม่สนตัวพิมพ์ ลำดับคอลัมน์อิสระ)
/// หัวคอลัมน์รับทั้งอังกฤษและไทย (ไฟล์ตัวอย่าง/ไฟล์ส่งออกใช้หัวไทย):
///   type | ประเภท   choice/ปรนัย · multi/ปรนัยหลายคำตอบ · truefalse/ถูก-ผิด · short/เติมคำ · essay/อัตนัย (ว่าง = ปรนัย)
///   category | หมวด · question | โจทย์ (บังคับ) · image | รูป (ชื่อไฟล์ที่อัปโหลดไว้แล้ว) · points | คะแนน (ว่าง = 1)
///   option1..option8 หรือ a..h หรือ ก ข ค ง จ ฉ ช ซ  ข้อความตัวเลือก (ปรนัยต้องมี ≥ 2)
///   answer | เฉลย   ปรนัย: A,B,C / ก,ข,ค / 1,2,3 คั่นหลายตัวด้วย ; หรือ | · ถูกผิด: true/false/ถูก/ผิด · เติมคำ: คำตอบที่ยอมรับคั่นด้วย |
///   explanation | คำอธิบาย
/// แถวที่ผิดถูกข้ามพร้อมเหตุผลภาษาไทยรายแถว (ไม่ทำให้ทั้งไฟล์ล้ม) · เลขแถวตรงกับแถวใน Excel จริง
/// </summary>
public static class ExamCsvImporter
{
    public sealed record RowError(int Row, string Message);
    /// <summary>แถวในพรีวิว (ค่าดิบตามไฟล์ + เหตุผลถ้ามีปัญหา) - ตรงกับตารางใน wireframe p2-excel-import</summary>
    public sealed record PreviewRow(int Row, string Type, string Category, string Text, List<string> Options, string Answer, string Points, string? Issue);
    public sealed record Result(List<Question> Questions, List<RowError> Errors, int TotalRows, List<PreviewRow> Preview);

    private static readonly string[] Letters = { "a", "b", "c", "d", "e", "f", "g", "h" };
    private const string ThaiLetters = "กขคงจฉชซ";

    public static Result Parse(string csvText, int bankId, string? defaultCategory = null) =>
        ParseRows(ExamCsv.Parse(csvText), bankId, defaultCategory);

    public static Result ParseRows(List<List<string>> rows, int bankId, string? defaultCategory = null)
    {
        var errors = new List<RowError>();
        var questions = new List<Question>();
        var preview = new List<PreviewRow>();
        var headerIdx = rows.FindIndex(r => r.Any(x => x.Trim().Length > 0));
        if (headerIdx < 0) return new Result(questions, new List<RowError> { new(0, "ไฟล์ว่าง") }, 0, preview);

        var header = rows[headerIdx].Select(h => h.Trim().ToLowerInvariant()).ToList();
        int Col(params string[] names) => header.FindIndex(h => names.Contains(h));
        var cType = Col("type", "ประเภท", "แบบ", "ชนิด");
        var cCat = Col("category", "หมวด", "หมวดหมู่");
        var cQ = Col("question", "โจทย์", "คำถาม");
        var cImg = Col("image", "รูป", "รูปภาพ");
        var cPts = Col("points", "คะแนน");
        var cAns = Col("answer", "เฉลย", "คำตอบ");
        var cExp = Col("explanation", "คำอธิบาย", "คำอธิบายเฉลย");
        var optCols = Enumerable.Range(0, 8)
            .Select(i => Col($"option{i + 1}", Letters[i], ThaiLetters[i].ToString(), $"ตัวเลือก{i + 1}")).ToList();

        if (cQ < 0) return new Result(questions, new List<RowError> { new(headerIdx + 1, "ไม่พบคอลัมน์ \"โจทย์\" (question) ในแถวหัวคอลัมน์") }, 0, preview);

        string Get(List<string> r, int c) => c >= 0 && c < r.Count ? r[c].Trim() : string.Empty;

        var total = 0;
        for (var i = headerIdx + 1; i < rows.Count; i++)
        {
            var r = rows[i];
            if (!r.Any(x => x.Trim().Length > 0)) continue; // แถวว่าง (xlsx คงไว้เพื่อให้เลขแถวตรง)
            total++;
            var rowNo = i + 1;
            var typeRaw = Get(r, cType);
            var error = ParseOne(r, rowNo, bankId, i, defaultCategory, typeRaw, Get, cQ, cCat, cImg, cPts, cAns, cExp, optCols, out var q);

            preview.Add(new PreviewRow(rowNo, typeRaw.Length == 0 ? "ปรนัย" : typeRaw, Get(r, cCat), Get(r, cQ),
                optCols.Select(c => Get(r, c)).Take(4).ToList(), Get(r, cAns), Get(r, cPts), error));
            if (error is not null) errors.Add(new RowError(rowNo, error));
            else questions.Add(q!);
        }

        return new Result(questions, errors, total, preview);
    }

    private static string? ParseOne(List<string> r, int rowNo, int bankId, int sortOrder, string? defaultCategory, string typeRawIn,
        Func<List<string>, int, string> Get, int cQ, int cCat, int cImg, int cPts, int cAns, int cExp, List<int> optCols, out Question? result)
    {
        result = null;
        var text = Get(r, cQ);
        if (text.Length == 0) return "ไม่มีข้อความโจทย์";

        var typeRaw = typeRawIn.ToLowerInvariant().Replace(" ", "").Replace("/", "").Replace("-", "");
        QuestionType type;
        var multi = false;
        switch (typeRaw)
        {
            case "": case "choice": case "mc": case "ปรนัย": type = QuestionType.Choice; break;
            case "multi": case "multiple": case "ปรนัยหลายคำตอบ": case "หลายคำตอบ": case "เลือกหลายข้อ": type = QuestionType.Choice; multi = true; break;
            case "truefalse": case "tf": case "true_false": case "ถูกผิด": type = QuestionType.TrueFalse; break;
            case "short": case "shortanswer": case "fill": case "เติมคำ": type = QuestionType.ShortAnswer; break;
            case "essay": case "อัตนัย": type = QuestionType.Essay; break;
            default: return $"ชนิดโจทย์ไม่รู้จัก \"{typeRawIn}\" (ใช้ ปรนัย / ถูก-ผิด / เติมคำ / อัตนัย)";
        }

        var points = 1.0;
        var ptsRaw = Get(r, cPts);
        if (ptsRaw.Length > 0 && (!double.TryParse(ptsRaw, System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out points) || points < 0 || points > 1000))
            return $"คะแนนไม่ถูกต้อง \"{ptsRaw}\" (ต้องเป็นตัวเลข 0-1000)";

        var q = new Question
        {
            BankId = bankId,
            Type = type,
            Text = text,
            Category = Get(r, cCat) is { Length: > 0 } cat ? cat : (string.IsNullOrWhiteSpace(defaultCategory) ? null : defaultCategory.Trim()),
            Image = Get(r, cImg) is { Length: > 0 } img ? img : null,
            Points = points,
            MultiSelect = multi,
            Explanation = Get(r, cExp) is { Length: > 0 } ex ? ex : null,
            SortOrder = sortOrder
        };
        if (q.Image is not null && !ExamAssetStore.IsValidName(q.Image))
            return "ชื่อรูปไม่ถูกต้อง (ต้องเป็นชื่อไฟล์ที่อัปโหลดไว้แล้ว)";

        var answer = Get(r, cAns);
        switch (type)
        {
            case QuestionType.Choice:
            {
                var n = 0;
                foreach (var c in optCols)
                {
                    var t = Get(r, c);
                    if (t.Length == 0) continue;
                    q.Options.Add(new QuestionOption { Id = ++n, Text = t });
                }
                if (q.Options.Count < 2) return "ปรนัยต้องมีตัวเลือกอย่างน้อย 2 ข้อ";
                foreach (var tok in answer.Split(new[] { ';', '|', ' ', ',', '/' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var t = tok.Trim().ToLowerInvariant();
                    int idx;
                    if (t.Length == 1 && t[0] >= 'a' && t[0] <= 'h') idx = t[0] - 'a' + 1;
                    else if (t.Length == 1 && ThaiLetters.IndexOf(t[0]) >= 0) idx = ThaiLetters.IndexOf(t[0]) + 1;
                    else idx = int.TryParse(t, out var num) ? num : -1;
                    if (idx < 1 || idx > q.Options.Count) return $"เฉลย \"{tok}\" ไม่มีในตัวเลือก";
                    if (!q.CorrectOptionIds.Contains(idx)) q.CorrectOptionIds.Add(idx);
                }
                if (q.CorrectOptionIds.Count == 0) return "ไม่ได้ระบุเฉลย";
                if (q.CorrectOptionIds.Count > 1) q.MultiSelect = true;
                break;
            }
            case QuestionType.TrueFalse:
            {
                switch (answer.ToLowerInvariant())
                {
                    case "true": case "t": case "1": case "ถูก": q.TrueFalseAnswer = true; break;
                    case "false": case "f": case "0": case "ผิด": q.TrueFalseAnswer = false; break;
                    default: return $"เฉลยถูก-ผิดไม่ถูกต้อง \"{answer}\" (ใช้ ถูก หรือ ผิด)";
                }
                break;
            }
            case QuestionType.ShortAnswer:
            {
                q.AcceptedAnswers = answer.Split('|', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).ToList();
                if (q.AcceptedAnswers.Count == 0) return "เติมคำต้องมีคำตอบที่ยอมรับอย่างน้อย 1 คำ";
                break;
            }
        }
        result = q;
        return null;
    }
}
