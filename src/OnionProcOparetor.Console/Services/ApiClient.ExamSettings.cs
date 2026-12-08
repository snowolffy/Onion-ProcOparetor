using System.Net.Http;

namespace OnionProcOparetor.Console.Services;

/// <summary>P2-E6: รายการโปรแกรมต้องห้ามระหว่างสอบ (Admin เท่านั้น)</summary>
public class ExamForbiddenListDto
{
    public List<string> Names { get; set; } = new();
    public List<string> Defaults { get; set; } = new();
}

public partial class ApiClient
{
    public async Task<ExamForbiddenListDto?> GetExamForbiddenListAsync() =>
        await ExamGetAsync<ExamForbiddenListDto>("/api/exam/settings/forbidden-processes");

    public async Task<(bool Ok, string Message)> SaveExamForbiddenListAsync(List<string> names)
    {
        var r = await ExamCallAsync<object>(HttpMethod.Put, "/api/exam/settings/forbidden-processes", new { names }, "บันทึกรายการไม่สำเร็จ");
        return (r.Ok, r.Message);
    }
}
