using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Services;
using ThreeRad.Shared;

namespace ThreeRad;

public partial class MainWindow
{
    // A question typed in the start page search box, handed to the AI mode page once it has loaded.
    private string? _pendingAssistantQuery;

    private Task OpenAssistantAsync(string? query = null)
    {
        var trimmed = query?.Trim();
        _pendingAssistantQuery = string.IsNullOrEmpty(trimmed) || trimmed.Length > 500 ? null : trimmed;
        return CreateTabAsync(InternalPages.AssistantUrl);
    }

    // Runs AI search inside the start page and returns the answer/source list to its floating result card.
    private async Task HandleAssistantSearchMessageAsync(CoreWebView2 core, string query, string requestId)
    {
        query = query.Trim();
        if (query.Length is 0 or > 500 || requestId.Length is 0 or > 64)
            return;

        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "assistantProgress", requestId }));
        var engine = SharedSearchEngineCatalog.All.FirstOrDefault(e => e.Id == _settings.SearchEngine && !e.RequiresTor)
                     ?? SharedSearchEngineCatalog.All.First(e => e.Id == "duckduckgo");
        try
        {
            var answer = await AssistantService.AnswerAsync(query, engine.UrlTemplate, CancellationToken.None);
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                type = "assistantResult",
                requestId,
                text = answer.Text,
                notice = answer.Notice,
                engine = engine.Name,
                sources = answer.Sources.Select(s => new { title = s.Title, url = s.Url })
            }));
        }
        catch (Exception ex)
        {
            CrashLog.Write("assistant search", ex);
            core.PostWebMessageAsJson(JsonSerializer.Serialize(new
            {
                type = "assistantError",
                requestId,
                message = "Не удалось выполнить ИИ-поиск. Попробуй ещё раз."
            }));
        }
    }

    // Messages from the AI mode page: {type:"ready"} when loaded, {type:"ask", query}. Answers go back as {type:"answer", ...}.
    private async Task HandleAssistantMessageAsync(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        if (!root.TryGetProperty("type", out var typeElement))
            return;
        if (typeElement.GetString() == "ready")
        {
            if (_pendingAssistantQuery is { } pending)
            {
                _pendingAssistantQuery = null;
                core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "prefill", query = pending }));
            }
            return;
        }
        if (typeElement.GetString() != "ask")
            return;

        var query = root.TryGetProperty("query", out var queryElement) ? (queryElement.GetString() ?? string.Empty).Trim() : string.Empty;
        if (query.Length is 0 or > 500)
            return;

        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "busy" }));

        // Engines that need Tor are not used here; the chosen engine is used otherwise.
        var engine = SharedSearchEngineCatalog.All.FirstOrDefault(e => e.Id == _settings.SearchEngine && !e.RequiresTor)
                     ?? SharedSearchEngineCatalog.All.First(e => e.Id == "duckduckgo");

        // Earlier exchanges of this chat are context for the model only; the search uses the new question.
        var history = root.TryGetProperty("history", out var historyElement) && historyElement.ValueKind == JsonValueKind.String
            ? historyElement.GetString() ?? string.Empty
            : string.Empty;
        if (history.Length > 1500)
            history = history[^1500..];

        var answer = await AssistantService.AnswerAsync(query, engine.UrlTemplate, CancellationToken.None, history);
        core.PostWebMessageAsJson(JsonSerializer.Serialize(new
        {
            type = "answer",
            text = answer.Text,
            notice = answer.Notice,
            engine = engine.Name,
            sources = answer.Sources.Select(s => new { title = s.Title, url = s.Url })
        }));
    }
}
