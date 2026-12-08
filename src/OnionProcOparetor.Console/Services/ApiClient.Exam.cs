using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using OnionProcOparetor.Console.Models;

namespace OnionProcOparetor.Console.Services;

/// <summary>
/// ส่วนของ ApiClient สำหรับระบบสอบ (M1-4, 2026-11-11) · สัญญา API ดู docs/architecture.md "โมดูล Exam ฝั่ง Server (M1-1)"
/// ทุก method ที่เปลี่ยนข้อมูลคืน (สำเร็จ?, ข้อความ, ข้อมูล) - ข้อความผิดพลาดมาจาก Server (message) ใช้แสดงครูตรงๆ
/// เส้นทาง /api/exam/... อยู่ใต้ประตูโมดูล (โมดูลปิด = 503) · จบรอบ/เอาเครื่องออกใช้ /api/exam-control/... ผ่านเสมอ
/// </summary>
public partial class ApiClient
{
    private async Task<(bool Ok, string Message, T? Data)> ExamCallAsync<T>(HttpMethod method, string url, object? body = null, string failText = "ทำรายการไม่สำเร็จ")
    {
        try
        {
            using var req = new HttpRequestMessage(method, url);
            if (body is not null) req.Content = JsonContent.Create(body);
            using var response = await _httpClient.SendAsync(req);
            if (!response.IsSuccessStatusCode)
            {
                return (false, await ReadServerMessageAsync(response, $"{failText} ({(int)response.StatusCode})"), default);
            }

            if (typeof(T) == typeof(object)) return (true, "", default);
            return (true, "", await response.Content.ReadFromJsonAsync<T>());
        }
        catch (Exception ex)
        {
            return (false, $"{failText}: {ex.Message}", default);
        }
    }

    private async Task<T?> ExamGetAsync<T>(string url) where T : class
    {
        try
        {
            return await _httpClient.GetFromJsonAsync<T>(url);
        }
        catch (Exception)
        {
            return null;
        }
    }

    // ==================== คลังโจทย์ ====================

    public Task<List<ExamBankDto>?> GetExamBanksAsync() => ExamGetAsync<List<ExamBankDto>>("/api/exam/banks");

    public Task<(bool Ok, string Message, ExamBankDto? Data)> SaveExamBankAsync(int? id, string name, string? description) =>
        id is null
            ? ExamCallAsync<ExamBankDto>(HttpMethod.Post, "/api/exam/banks", new { name, description }, "สร้างคลังไม่สำเร็จ")
            : ExamCallAsync<ExamBankDto>(HttpMethod.Put, $"/api/exam/banks/{id}", new { name, description }, "แก้คลังไม่สำเร็จ");

    public async Task<(bool Ok, string Message)> DeleteExamBankAsync(int id)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Delete, $"/api/exam/banks/{id}", null, "ลบคลังไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public Task<List<ExamQuestionDto>?> GetExamQuestionsAsync(int bankId) =>
        ExamGetAsync<List<ExamQuestionDto>>($"/api/exam/banks/{bankId}/questions");

    private static object QuestionBody(ExamQuestionDto q) => new
    {
        type = q.Type,
        category = q.Category,
        text = q.Text,
        image = q.Image,
        points = q.Points,
        multiSelect = q.MultiSelect,
        options = q.Options.Select(o => new { id = o.Id, text = o.Text, image = o.Image }).ToList(),
        correctOptionIds = q.CorrectOptionIds,
        trueFalseAnswer = q.TrueFalseAnswer,
        acceptedAnswers = q.AcceptedAnswers,
        explanation = q.Explanation
    };

    /// <summary>q.Id = 0 สร้างใหม่ในคลัง bankId · ไม่ใช่ = แก้ข้อเดิม</summary>
    public Task<(bool Ok, string Message, ExamQuestionDto? Data)> SaveExamQuestionAsync(int bankId, ExamQuestionDto q) =>
        q.Id == 0
            ? ExamCallAsync<ExamQuestionDto>(HttpMethod.Post, $"/api/exam/banks/{bankId}/questions", QuestionBody(q), "บันทึกโจทย์ไม่สำเร็จ")
            : ExamCallAsync<ExamQuestionDto>(HttpMethod.Put, $"/api/exam/questions/{q.Id}", QuestionBody(q), "บันทึกโจทย์ไม่สำเร็จ");

    public async Task<(bool Ok, string Message)> DeleteExamQuestionAsync(int id)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Delete, $"/api/exam/questions/{id}", null, "ลบโจทย์ไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    /// <summary>
    /// นำเข้าโจทย์จากไฟล์ .xlsx (xlsx) หรือ .csv (csv) · dryRun = แค่ตรวจแล้วคืนพรีวิวทุกแถว (แถวที่ผิดมีเหตุผลไทย) ·
    /// ไม่ dryRun = นำเข้าเฉพาะแถวที่ถูก (skipInvalid) · defaultCategory ใส่หมวดให้ข้อที่ยังไม่มีหมวด
    /// </summary>
    public async Task<ExamImportResultDto> ImportExamFileAsync(int bankId, byte[]? xlsx, string? csv, string? sheet, bool dryRun, string? defaultCategory)
    {
        try
        {
            var payload = new
            {
                csv,
                fileBase64 = xlsx is null ? null : Convert.ToBase64String(xlsx),
                sheet,
                dryRun,
                skipInvalid = true,
                defaultCategory
            };
            using var response = await _httpClient.PostAsJsonAsync($"/api/exam/banks/{bankId}/import", payload);
            var body = await response.Content.ReadFromJsonAsync<ExamImportResultDto>();
            body ??= new ExamImportResultDto();
            if (!response.IsSuccessStatusCode && string.IsNullOrEmpty(body.Message) && string.IsNullOrEmpty(body.Error))
            {
                body.Message = $"นำเข้าไม่สำเร็จ ({(int)response.StatusCode})";
            }
            return body;
        }
        catch (Exception ex)
        {
            return new ExamImportResultDto { Error = "exception", Message = $"นำเข้าไม่สำเร็จ: {ex.Message}" };
        }
    }

    /// <summary>ดาวน์โหลดไฟล์ตัวอย่าง/ส่งออก .xlsx ของระบบสอบ (url เต็ม เช่น /api/exam/import-sample.xlsx)</summary>
    public async Task<(byte[]? Bytes, string? Error)> DownloadExamFileAsync(string url)
    {
        try
        {
            return (await _httpClient.GetByteArrayAsync(url), null);
        }
        catch (Exception ex)
        {
            return (null, $"ดาวน์โหลดไม่สำเร็จ: {ex.Message}");
        }
    }

    /// <summary>อัปโหลดรูปโจทย์ (PNG/JPG/GIF/WEBP ≤ 5 MB) คืนชื่อไฟล์ที่ใส่ใน image ของโจทย์/ตัวเลือก</summary>
    public async Task<(string? Name, string? Error)> UploadExamImageAsync(string path)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            var file = new StreamContent(File.OpenRead(path));
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(file, "file", Path.GetFileName(path));
            using var response = await _httpClient.PostAsync("/api/exam/assets", content);
            if (!response.IsSuccessStatusCode) return (null, await ReadServerMessageAsync(response, $"อัปโหลดรูปไม่สำเร็จ ({(int)response.StatusCode})"));
            var r = await response.Content.ReadFromJsonAsync<UploadResult>();
            return (r?.Name, null);
        }
        catch (Exception ex)
        {
            return (null, $"อัปโหลดรูปไม่สำเร็จ: {ex.Message}");
        }
    }

    private sealed class UploadResult { public string? Name { get; set; } }

    public async Task<byte[]?> GetExamAssetAsync(string name)
    {
        try { return await _httpClient.GetByteArrayAsync($"/api/exam/assets/{Uri.EscapeDataString(name)}"); }
        catch (Exception) { return null; }
    }

    // ==================== ชุดสอบ ====================

    public Task<List<ExamSetSummaryDto>?> GetExamSetsAsync() => ExamGetAsync<List<ExamSetSummaryDto>>("/api/exam/sets");

    public Task<ExamSetDetailDto?> GetExamSetAsync(int id) => ExamGetAsync<ExamSetDetailDto>($"/api/exam/sets/{id}");

    private static object SetBody(ExamSetDto s, List<ExamSourceDto> sources) => new
    {
        title = s.Title,
        description = s.Description,
        durationMinutes = s.DurationMinutes,
        identityMode = s.IdentityMode,
        scoreVisibility = s.ScoreVisibility,
        shuffleQuestions = s.ShuffleQuestions,
        shuffleOptions = s.ShuffleOptions,
        noBacktrack = s.NoBacktrack,
        collectFilesOnEnd = s.CollectFilesOnEnd,
        collectFolder = s.CollectFolder,
        collectPattern = s.CollectPattern,
        proctorCanSeeResults = s.ProctorCanSeeResults,
        showLogo = s.ShowLogo,
        headerColor = s.HeaderColor ?? "",   // "" = กลับค่าเริ่มต้น (P2-E7)
        sources = sources.Select(x => new { kind = x.Kind, bankId = x.BankId, questionId = x.QuestionId, category = x.Category, pickCount = x.PickCount }).ToList()
    };

    /// <summary>s.Id = 0 สร้างใหม่ · คืน id ของชุด (ใช้เลือกในรายการต่อ)</summary>
    public async Task<(bool Ok, string Message, int Id)> SaveExamSetAsync(ExamSetDto s, List<ExamSourceDto> sources)
    {
        var r = s.Id == 0
            ? await ExamCallAsync<ExamSetSaveResult>(HttpMethod.Post, "/api/exam/sets", SetBody(s, sources), "บันทึกชุดสอบไม่สำเร็จ")
            : await ExamCallAsync<ExamSetSaveResult>(HttpMethod.Put, $"/api/exam/sets/{s.Id}", SetBody(s, sources), "บันทึกชุดสอบไม่สำเร็จ");
        return (r.Ok, r.Message, r.Data?.Set?.Id ?? s.Id);
    }

    /// <summary>P2-E3: อัปโหลดโลโก้ชุดสอบ (PNG/JPG ≤ 512 KB) - ชุดต้องบันทึกแล้ว (มี id)</summary>
    public async Task<(bool Ok, string Message)> UploadExamSetLogoAsync(int setId, string path)
    {
        try
        {
            using var content = new MultipartFormDataContent();
            var file = new StreamContent(File.OpenRead(path));
            file.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            content.Add(file, "file", Path.GetFileName(path));
            using var response = await _httpClient.PutAsync($"/api/exam/sets/{setId}/logo", content);
            if (!response.IsSuccessStatusCode) return (false, await ReadServerMessageAsync(response, $"อัปโหลดโลโก้ไม่สำเร็จ ({(int)response.StatusCode})"));
            return (true, "");
        }
        catch (Exception ex)
        {
            return (false, $"อัปโหลดโลโก้ไม่สำเร็จ: {ex.Message}");
        }
    }

    public async Task<(bool Ok, string Message)> DeleteExamSetLogoAsync(int setId)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Delete, $"/api/exam/sets/{setId}/logo", null, "เอาโลโก้ออกไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public async Task<byte[]?> GetExamSetLogoAsync(int setId)
    {
        try { return await _httpClient.GetByteArrayAsync($"/api/exam/sets/{setId}/logo"); }
        catch (Exception) { return null; }
    }

    private sealed class ExamSetSaveResult { public ExamSetDto? Set { get; set; } }

    public async Task<(bool Ok, string Message)> ShareExamSetAsync(int id, List<string> usernames)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Put, $"/api/exam/sets/{id}/share", new { usernames }, "แชร์ไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public async Task<(bool Ok, string Message)> DeleteExamSetAsync(int id)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Delete, $"/api/exam/sets/{id}", null, "ลบชุดสอบไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    // ==================== รอบสอบ / คุมสอบ ====================

    /// <summary>เครื่องที่อยู่ในรอบอื่นที่ยังไม่จบ (ไม่นับ exceptRoundId) - หน้าย้ายเครื่องกรองออก · null = ถามไม่ได้</summary>
    public Task<List<ExamBusyClientDto>?> GetExamBusyClientsAsync(int? exceptRoundId) =>
        ExamGetAsync<List<ExamBusyClientDto>>(exceptRoundId is null ? "/api/exam/busy-clients" : $"/api/exam/busy-clients?exceptRoundId={exceptRoundId}");

    public Task<List<ExamRoundDto>?> GetExamRoundsAsync(string? state = null) =>
        ExamGetAsync<List<ExamRoundDto>>(state is null ? "/api/exam/rounds" : $"/api/exam/rounds?state={state}");

    /// <param name="lockdownDryRun">รอบทดลอง: Agent บันทึกแทนการปิดโปรแกรม · Server ที่ยังไม่รู้ field นี้ (ก่อน M1-7) จะ ignore</param>
    public Task<(bool Ok, string Message, ExamRoundCreated? Data)> CreateExamRoundAsync(
        int setId, string? title, bool targetAll, List<string> clientGuids, int? durationMinutes, bool lockdownDryRun) =>
        ExamCallAsync<ExamRoundCreated>(HttpMethod.Post, "/api/exam/rounds",
            new { setId, title, targetAll, clientGuids, durationMinutes, lockdownDryRun }, "เปิดรอบสอบไม่สำเร็จ");

    public sealed class ExamRoundCreated { public ExamRoundDto Round { get; set; } = new(); }

    public async Task<(bool Ok, string Message)> DeleteExamRoundAsync(int id)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Delete, $"/api/exam/rounds/{id}", null, "ลบรอบไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public async Task<(bool Ok, string Message)> StartExamRoundAsync(int id)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Post, $"/api/exam/rounds/{id}/start", null, "เริ่มสอบไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    /// <summary>clientGuid = null → ต่อเวลาทั้งรอบ</summary>
    public async Task<(bool Ok, string Message)> ExtendExamRoundAsync(int id, int minutes, string? clientGuid)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Post, $"/api/exam/rounds/{id}/extend", new { minutes, clientGuid }, "ต่อเวลาไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public async Task<(bool Ok, string Message)> MoveExamClientAsync(int id, string fromGuid, string toGuid)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Post, $"/api/exam/rounds/{id}/move",
            new { fromClientGuid = fromGuid, toClientGuid = toGuid }, "ย้ายเครื่องไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public async Task<(bool Ok, string Message)> AddExamClientAsync(int id, string guid)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Post, $"/api/exam/rounds/{id}/add-client", new { clientGuid = guid }, "เพิ่มเครื่องไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public async Task<(bool Ok, string Message)> RemoveExamClientAsync(int id, string guid)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Post, $"/api/exam-control/rounds/{id}/remove-client", new { clientGuid = guid }, "เอาเครื่องออกไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public async Task<(bool Ok, string Message)> EndExamRoundAsync(int id)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Post, $"/api/exam-control/rounds/{id}/end", null, "จบรอบไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public Task<ExamLiveDto?> GetExamLiveAsync(int id) => ExamGetAsync<ExamLiveDto>($"/api/exam/rounds/{id}/live");

    public Task<List<ExamEventDto>?> GetExamEventsAsync(int id, int take = 100) =>
        ExamGetAsync<List<ExamEventDto>>($"/api/exam/rounds/{id}/events?take={take}");

    // ==================== ผลสอบ / ตรวจ ====================

    public Task<List<ExamAttemptSummaryDto>?> GetExamAttemptsAsync(int roundId) =>
        ExamGetAsync<List<ExamAttemptSummaryDto>>($"/api/exam/rounds/{roundId}/attempts");

    public Task<ExamAttemptDetailDto?> GetExamAttemptAsync(int attemptId) =>
        ExamGetAsync<ExamAttemptDetailDto>($"/api/exam/attempts/{attemptId}");

    /// <summary>points = null → ล้างคะแนนที่ครูให้ (กลับไปใช้ตรวจอัตโนมัติ)</summary>
    public async Task<(bool Ok, string Message)> GradeExamAnswerAsync(int attemptId, int questionId, double? points, string? comment)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Put, $"/api/exam/attempts/{attemptId}/answers/{questionId}/grade",
            new { points, comment }, "บันทึกคะแนนไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public async Task<(bool Ok, string Message)> RegradeExamRoundAsync(int roundId)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Post, $"/api/exam/rounds/{roundId}/regrade", null, "คิดคะแนนใหม่ไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public async Task<(bool Ok, string Message)> ReleaseExamScoresAsync(int roundId)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Post, $"/api/exam/rounds/{roundId}/release-scores", null, "ประกาศคะแนนไม่สำเร็จ");
        return (r.Ok, r.Message);
    }

    public async Task<(byte[]? Bytes, string? Error)> DownloadExamResultsCsvAsync(int roundId)
    {
        try
        {
            return (await _httpClient.GetByteArrayAsync($"/api/exam/rounds/{roundId}/results.csv"), null);
        }
        catch (Exception ex)
        {
            return (null, $"ส่งออกไม่สำเร็จ: {ex.Message}");
        }
    }
}
