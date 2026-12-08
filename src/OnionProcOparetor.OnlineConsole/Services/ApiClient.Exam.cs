using System.Net.Http.Json;
using OnionProcOparetor.OnlineConsole.Models;

namespace OnionProcOparetor.OnlineConsole.Services;

/// <summary>
/// M1-5 (2026-11-11): exam system calls (proctor page + results page). Server rules live in Endpoints/ExamRoundEndpoints.cs:
/// a Proctor only sees rounds in their ProctorScope (anything else = 404), /api/exam/* answers 503 module_disabled when the
/// module is off, and ending a round / removing a machine live under /api/exam-control/* so they still work then.
/// </summary>
public partial class ApiClient
{
    private async Task<ExamResult<T>> ExamGetAsync<T>(string url)
    {
        try
        {
            var response = await _httpClient.GetAsync(url);
            if (!response.IsSuccessStatusCode)
            {
                return new ExamResult<T>(default, (int)response.StatusCode, await ReadServerMessageAsync(response, response.StatusCode.ToString()));
            }
            return new ExamResult<T>(await response.Content.ReadFromJsonAsync<T>(), (int)response.StatusCode, null);
        }
        catch (Exception ex)
        {
            return new ExamResult<T>(default, 0, $"ต่อ Server ไม่ได้: {ex.Message}");
        }
    }

    private async Task<ExamResult<bool>> ExamPostAsync(string url, object? body)
    {
        try
        {
            var response = await _httpClient.PostAsJsonAsync(url, body ?? new { });
            return response.IsSuccessStatusCode
                ? new ExamResult<bool>(true, (int)response.StatusCode, null)
                : new ExamResult<bool>(false, (int)response.StatusCode, await ReadServerMessageAsync(response, $"ไม่สำเร็จ: {(int)response.StatusCode}"));
        }
        catch (Exception ex)
        {
            return new ExamResult<bool>(false, 0, $"ต่อ Server ไม่ได้: {ex.Message}");
        }
    }

    public Task<ExamResult<List<ExamRoundDto>>> GetExamRoundsAsync() => ExamGetAsync<List<ExamRoundDto>>("/api/exam/rounds");

    /// <summary>M1-8: machines in another round that has not ended (move dialog hides them). Empty list on failure.</summary>
    public async Task<ExamResult<List<ExamBusyClientDto>>> GetExamBusyClientsAsync(int exceptRoundId) =>
        await ExamGetAsync<List<ExamBusyClientDto>>($"/api/exam/busy-clients?exceptRoundId={exceptRoundId}");

    public Task<ExamResult<ExamLiveDto>> GetExamLiveAsync(int roundId) => ExamGetAsync<ExamLiveDto>($"/api/exam/rounds/{roundId}/live");

    public Task<ExamResult<List<ExamEventDto>>> GetExamEventsAsync(int roundId, int take = 40) =>
        ExamGetAsync<List<ExamEventDto>>($"/api/exam/rounds/{roundId}/events?take={take}");

    /// <summary>Admin/Teacher only - a Proctor gets 403 (RolePolicy) and callers show a friendly message.</summary>
    public Task<ExamResult<List<ExamAttemptSummaryDto>>> GetExamAttemptsAsync(int roundId) =>
        ExamGetAsync<List<ExamAttemptSummaryDto>>($"/api/exam/rounds/{roundId}/attempts");

    public Task<ExamResult<bool>> StartExamRoundAsync(int roundId) => ExamPostAsync($"/api/exam/rounds/{roundId}/start", null);

    /// <summary>clientGuid = null extends the whole round</summary>
    public Task<ExamResult<bool>> ExtendExamRoundAsync(int roundId, int minutes, string? clientGuid) =>
        ExamPostAsync($"/api/exam/rounds/{roundId}/extend", new { minutes, clientGuid });

    public Task<ExamResult<bool>> MoveExamClientAsync(int roundId, string fromClientGuid, string toClientGuid) =>
        ExamPostAsync($"/api/exam/rounds/{roundId}/move", new { fromClientGuid, toClientGuid });

    public Task<ExamResult<bool>> AddExamClientAsync(int roundId, string clientGuid) =>
        ExamPostAsync($"/api/exam/rounds/{roundId}/add-client", new { clientGuid });

    public Task<ExamResult<bool>> EndExamRoundAsync(int roundId) => ExamPostAsync($"/api/exam-control/rounds/{roundId}/end", null);

    public Task<ExamResult<bool>> RemoveExamClientAsync(int roundId, string clientGuid) =>
        ExamPostAsync($"/api/exam-control/rounds/{roundId}/remove-client", new { clientGuid });
}
