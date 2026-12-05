// Retrieval evaluation: "is the right document in the top-k chunks?"
//
//   dotnet run --project eval/HrPolicyAssistant.Eval -- \
//       --api http://localhost:5080 --tenant northwind \
//       --modes keyword,vector,hybrid,hybridSemantic --k 5 --include-feedback --fail-under 0.85
//
// It calls POST /api/search (retrieval only — no LLM cost) for every question and every search mode,
// then writes a Markdown + JSON report to eval/results/. With --fail-under it can gate CI.

using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using HrPolicyAssistant.Core.Evaluation;

Console.OutputEncoding = Encoding.UTF8;
var options = EvalOptions.Parse(args);
var json = new JsonSerializerOptions(JsonSerializerDefaults.Web)
{
    Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    WriteIndented = true,
};

using var http = new HttpClient { BaseAddress = new Uri(options.Api), Timeout = TimeSpan.FromSeconds(60) };
if (options.BearerToken is not null)
{
    http.DefaultRequestHeaders.Authorization = new("Bearer", options.BearerToken);
}
else
{
    // Development auth (Auth:Mode=Dev): the eval bot is an HR admin of the given tenant.
    http.DefaultRequestHeaders.Add("X-Dev-Tenant", options.Tenant);
    http.DefaultRequestHeaders.Add("X-Dev-User", "eval-bot");
    http.DefaultRequestHeaders.Add("X-Dev-Roles", "HrAdmin");
}

var questions = await LoadQuestionsAsync(options, http, json);
Console.WriteLine($"Loaded {questions.Count} questions ({questions.Count(q => q.Origin == "seed")} seed). k={options.K}");

var runs = new List<ModeRun>();
foreach (var mode in options.Modes)
{
    Console.WriteLine($"\n▶ mode={mode}");
    var results = new List<QuestionResult>();

    foreach (var q in questions)
    {
        var stopwatch = Stopwatch.StartNew();
        var hits = await SearchAsync(http, json, q.Question, options.K, mode);
        stopwatch.Stop();

        var ranked = hits.Select(h => new RankedSource(h.DocumentId.ToString(), h.FileName)).ToList();
        var result = new QuestionResult(
            q,
            HitAt1: RetrievalMetrics.HitAtK(ranked, q.ExpectedSources.ToList(), 1),
            HitAt3: RetrievalMetrics.HitAtK(ranked, q.ExpectedSources.ToList(), 3),
            HitAtK: RetrievalMetrics.HitAtK(ranked, q.ExpectedSources.ToList(), options.K),
            ReciprocalRank: RetrievalMetrics.ReciprocalRank(ranked, q.ExpectedSources.ToList(), options.K),
            RecallAtK: RetrievalMetrics.RecallAtK(ranked, q.ExpectedSources.ToList(), options.K),
            TopFiles: hits.Select(h => h.FileName).ToList(),
            LatencyMs: stopwatch.ElapsedMilliseconds);

        results.Add(result);
        Console.WriteLine($"  {(result.HitAtK ? "✓" : "✗")} {q.Id,-12} rr={result.ReciprocalRank:0.00}  {Shorten(q.Question, 70)}");
    }

    runs.Add(new ModeRun(mode, results));
}

var report = Report.Markdown(options, questions, runs);
Directory.CreateDirectory(options.OutputDirectory);
var stamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
var mdPath = Path.Combine(options.OutputDirectory, $"eval-{stamp}.md");
var jsonPath = Path.Combine(options.OutputDirectory, $"eval-{stamp}.json");
await File.WriteAllTextAsync(mdPath, report);
await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(runs, json));

Console.WriteLine();
Console.WriteLine(Report.SummaryTable(runs, options.K));
Console.WriteLine($"Report: {mdPath}");

var primary = runs.FirstOrDefault(r => r.Mode == options.PrimaryMode) ?? runs[^1];
if (options.FailUnder is { } threshold && primary.HitAtK < threshold)
{
    Console.Error.WriteLine($"FAIL: hit@{options.K} for {primary.Mode} = {primary.HitAtK:P1} < {threshold:P1}");
    return 2;
}

return 0;

static async Task<List<EvalQuestion>> LoadQuestionsAsync(EvalOptions options, HttpClient http, JsonSerializerOptions json)
{
    var questions = new List<EvalQuestion>();
    foreach (var line in await File.ReadAllLinesAsync(options.Dataset))
    {
        if (!string.IsNullOrWhiteSpace(line))
        {
            questions.Add(JsonSerializer.Deserialize<EvalQuestion>(line, json)!);
        }
    }

    if (options.IncludeFeedback)
    {
        // Reviewer-approved cases that came from 👍/👎 feedback.
        var export = await http.GetStringAsync("/api/eval/cases/export");
        foreach (var line in export.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            questions.Add(JsonSerializer.Deserialize<EvalQuestion>(line, json)!);
        }
    }

    return questions.Where(q => q.ExpectedSources.Count > 0).ToList();
}

static async Task<List<SearchHit>> SearchAsync(HttpClient http, JsonSerializerOptions json, string query, int k, string mode)
{
    for (var attempt = 1; ; attempt++)
    {
        using var response = await http.PostAsJsonAsync("/api/search", new { query, top = k, mode }, json);
        if (response.StatusCode == HttpStatusCode.TooManyRequests && attempt < 5)
        {
            var wait = response.Headers.RetryAfter?.Delta ?? TimeSpan.FromSeconds(5);
            await Task.Delay(wait);
            continue;
        }

        response.EnsureSuccessStatusCode();
        return await response.Content.ReadFromJsonAsync<List<SearchHit>>(json) ?? [];
    }
}

static string Shorten(string s, int max) => s.Length <= max ? s : s[..(max - 1)] + "…";

internal sealed record SearchHit(Guid DocumentId, string FileName, string Title, int PageStart, double Score, double? RerankerScore);

internal sealed record QuestionResult(
    EvalQuestion Question,
    bool HitAt1,
    bool HitAt3,
    bool HitAtK,
    double ReciprocalRank,
    double RecallAtK,
    IReadOnlyList<string> TopFiles,
    long LatencyMs);

internal sealed record ModeRun(string Mode, IReadOnlyList<QuestionResult> Results)
{
    public double HitAt1 => Results.Average(r => r.HitAt1 ? 1.0 : 0.0);
    public double HitAt3 => Results.Average(r => r.HitAt3 ? 1.0 : 0.0);
    public double HitAtK => Results.Average(r => r.HitAtK ? 1.0 : 0.0);
    public double Mrr => Results.Average(r => r.ReciprocalRank);
    public double P50LatencyMs => Results.Select(r => (double)r.LatencyMs).OrderBy(x => x).ElementAt(Results.Count / 2);
}

internal sealed record EvalOptions(
    string Api,
    string Tenant,
    string? BearerToken,
    string Dataset,
    IReadOnlyList<string> Modes,
    string PrimaryMode,
    int K,
    bool IncludeFeedback,
    double? FailUnder,
    string OutputDirectory)
{
    public static EvalOptions Parse(string[] args)
    {
        string Get(string name, string fallback)
        {
            var i = Array.IndexOf(args, name);
            return i >= 0 && i + 1 < args.Length ? args[i + 1] : fallback;
        }

        var modes = Get("--modes", "keyword,vector,hybrid,hybridSemantic")
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var failUnder = Get("--fail-under", string.Empty);

        return new EvalOptions(
            Api: Get("--api", "http://localhost:5080"),
            Tenant: Get("--tenant", "northwind"),
            BearerToken: Environment.GetEnvironmentVariable("EVAL_BEARER_TOKEN"),
            Dataset: Get("--dataset", Path.Combine("eval", "dataset", "questions.jsonl")),
            Modes: modes,
            PrimaryMode: Get("--primary", modes[^1]),
            K: int.Parse(Get("--k", "5"), CultureInfo.InvariantCulture),
            IncludeFeedback: args.Contains("--include-feedback"),
            FailUnder: failUnder.Length == 0 ? null : double.Parse(failUnder, CultureInfo.InvariantCulture),
            OutputDirectory: Get("--out", Path.Combine("eval", "results")));
    }
}

internal static class Report
{
    public static string SummaryTable(IReadOnlyList<ModeRun> runs, int k)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"| Mode | Hit@1 | Hit@3 | **Hit@{k}** | MRR@{k} | p50 latency |");
        sb.AppendLine("|---|---|---|---|---|---|");
        foreach (var run in runs)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"| {run.Mode} | {run.HitAt1:P0} | {run.HitAt3:P0} | **{run.HitAtK:P0}** | {run.Mrr:0.00} | {run.P50LatencyMs:0} ms |");
        }

        return sb.ToString();
    }

    public static string Markdown(EvalOptions options, IReadOnlyList<EvalQuestion> questions, IReadOnlyList<ModeRun> runs)
    {
        var primary = runs.FirstOrDefault(r => r.Mode == options.PrimaryMode) ?? runs[^1];
        var sb = new StringBuilder();
        sb.AppendLine(CultureInfo.InvariantCulture, $"# Retrieval eval — {DateTime.UtcNow:yyyy-MM-dd HH:mm} UTC");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture,
            $"API `{options.Api}` · tenant `{options.Tenant}` · k = {options.K} · {questions.Count} questions ({questions.Count(q => q.Origin == "seed")} seed, {questions.Count(q => q.Origin != "seed")} from feedback)");
        sb.AppendLine();
        sb.AppendLine(SummaryTable(runs, options.K));

        sb.AppendLine(CultureInfo.InvariantCulture, $"## By tag — {primary.Mode}");
        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"| Tag | n | Hit@{options.K} | MRR |");
        sb.AppendLine("|---|---|---|---|");
        var byTag = primary.Results
            .SelectMany(r => (r.Question.Tags ?? []).Select(t => (Tag: t, Result: r)))
            .GroupBy(x => x.Tag)
            .OrderBy(g => g.Key);
        foreach (var g in byTag)
        {
            sb.AppendLine(CultureInfo.InvariantCulture,
                $"| {g.Key} | {g.Count()} | {g.Average(x => x.Result.HitAtK ? 1.0 : 0.0):P0} | {g.Average(x => x.Result.ReciprocalRank):0.00} |");
        }

        sb.AppendLine();
        sb.AppendLine(CultureInfo.InvariantCulture, $"## Misses — {primary.Mode}");
        sb.AppendLine();
        var misses = primary.Results.Where(r => !r.HitAtK).ToList();
        if (misses.Count == 0)
        {
            sb.AppendLine("None 🎉");
        }
        else
        {
            sb.AppendLine("| id | question | expected | retrieved (top 3) |");
            sb.AppendLine("|---|---|---|---|");
            foreach (var m in misses)
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"| {m.Question.Id} | {m.Question.Question.Replace("|", "\\|")} | {string.Join(", ", m.Question.ExpectedSources)} | {string.Join(", ", m.TopFiles.Take(3))} |");
            }
        }

        sb.AppendLine();
        sb.AppendLine("## Disagreements between modes");
        sb.AppendLine();
        sb.AppendLine("Questions where at least one mode hit and another missed — the interesting ones for tuning:");
        sb.AppendLine();
        foreach (var q in questions)
        {
            var outcomes = runs.Select(r => (r.Mode, Hit: r.Results.First(x => x.Question.Id == q.Id).HitAtK)).ToList();
            if (outcomes.Any(o => o.Hit) && outcomes.Any(o => !o.Hit))
            {
                sb.AppendLine(CultureInfo.InvariantCulture,
                    $"- **{q.Id}** {q.Question} — {string.Join(", ", outcomes.Select(o => $"{o.Mode} {(o.Hit ? "✓" : "✗")}"))}");
            }
        }

        return sb.ToString();
    }
}
