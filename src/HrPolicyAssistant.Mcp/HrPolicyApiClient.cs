using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace HrPolicyAssistant.Mcp;

public sealed record PolicyHit(
    string ChunkId,
    Guid DocumentId,
    string Title,
    string FileName,
    int PageStart,
    int PageEnd,
    string? Section,
    double Score,
    double? RerankerScore,
    string Snippet);

public sealed record PolicyCitation(
    int Number,
    Guid DocumentId,
    string Title,
    string FileName,
    int PageStart,
    int PageEnd,
    string? Section,
    string Snippet);

public sealed record PolicyAnswer(
    Guid AnswerId,
    string Answer,
    IReadOnlyList<PolicyCitation> Citations,
    bool Found,
    bool Grounded);

public sealed class HrApiException(int statusCode, string detail)
    : Exception($"HR Policy API returned {statusCode}: {detail}")
{
    public int StatusCode { get; } = statusCode;
}

/// <summary>Typed HttpClient for the two API endpoints the MCP tools use.</summary>
public sealed class HrPolicyApiClient(HttpClient http, IOptions<HrApiOptions> options)
{
    private static readonly JsonSerializerOptions Json = JsonSerializerOptions.Web;

    public Task<IReadOnlyList<PolicyHit>> SearchAsync(string tenant, string query, int top, CancellationToken ct) =>
        PostAsync<IReadOnlyList<PolicyHit>>(tenant, "api/search", new { query, top }, ct);

    public Task<PolicyAnswer> AskAsync(string tenant, string question, CancellationToken ct) =>
        PostAsync<PolicyAnswer>(tenant, "api/chat/ask", new { question }, ct);

    private async Task<T> PostAsync<T>(string tenant, string path, object body, CancellationToken ct)
    {
        var settings = options.Value;
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body, options: Json) };

        if (!string.IsNullOrWhiteSpace(settings.BearerToken))
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", settings.BearerToken);
        }
        else
        {
            request.Headers.Add("X-Dev-Tenant", tenant);
            request.Headers.Add("X-Dev-User", settings.User);
        }

        using var response = await http.SendAsync(request, ct);
        if (!response.IsSuccessStatusCode)
        {
            var detail = await response.Content.ReadAsStringAsync(ct);
            throw new HrApiException((int)response.StatusCode, detail.Length <= 500 ? detail : detail[..500]);
        }

        return await response.Content.ReadFromJsonAsync<T>(Json, ct)
               ?? throw new HrApiException((int)response.StatusCode, "empty response body");
    }
}
