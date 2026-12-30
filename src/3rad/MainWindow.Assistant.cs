using System.Linq;
using System.Text.Json;
using System.Threading;
using Microsoft.Web.WebView2.Core;
using ThreeRad.Services;
using ThreeRad.Shared;

namespace ThreeRad;

public partial class MainWindow
{
    private Task OpenAssistantAsync() => CreateTabAsync(InternalPages.AssistantUrl);

    // Messages from the AI mode page: {type:"ask", query}. The answer goes back as {type:"answer", ...}.
    private async Task HandleAssistantMessageAsync(CoreWebView2 core, string json)
    {
        using var message = JsonDocument.Parse(json);
        var root = message.RootElement;
        if (!root.TryGetProperty("type", out var typeElement) || typeElement.GetString() != "ask")
            return;

        var query = root.TryGetProperty("query", out var queryElement) ? (queryElement.GetString() ?? string.Empty).Trim() : string.Empty;
        if (query.Length is 0 or > 500)
            return;

        core.PostWebMessageAsJson(JsonSerializer.Serialize(new { type = "busy" }));

        // Engines that need Tor are not used here; the chosen engine is used otherwise.
        var engine = SharedSearchEngineCatalog.All.FirstOrDefault(e => e.Id == _settings.SearchEngine && !e.RequiresTor)
                     ?? SharedSearchEngineCatalog.All.First(e => e.Id == "duckduckgo");

        var answer = await AssistantService.AnswerAsync(query, engine.UrlTemplate, CancellationToken.None);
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
