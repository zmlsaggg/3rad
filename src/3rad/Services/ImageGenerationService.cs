using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;

namespace ThreeRad.Services;

internal sealed record GeneratedImage(byte[] Bytes, string ContentType)
{
    public string ToDataUrl() => $"data:{ContentType};base64,{Convert.ToBase64String(Bytes)}";
}

/// <summary>
/// Image backends used by the built-in start page. Public providers are called from the native
/// layer so WebView2 does not depend on third-party CORS headers.
/// </summary>
internal sealed class ImageGenerationService
{
    private const string PollinationsBase = "https://image.pollinations.ai/prompt/";
    private const string FluxSpaceBase = "https://black-forest-labs-flux-1-schnell.hf.space";
    private const long MaxImageBytes = 20 * 1024 * 1024;

    private static readonly HttpClient Http = new(new SocketsHttpHandler
    {
        AutomaticDecompression = DecompressionMethods.All,
        PooledConnectionLifetime = TimeSpan.FromMinutes(10)
    })
    {
        Timeout = Timeout.InfiniteTimeSpan
    };

    public async Task<GeneratedImage> GenerateAsync(
        string variant,
        string prompt,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Введите описание изображения.", nameof(prompt));
        if (prompt.Length > 1200)
            throw new ArgumentException("Описание слишком длинное. Максимум — 1200 символов.", nameof(prompt));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromMinutes(3));

        return variant switch
        {
            "v1" => await GeneratePollinationsAsync(prompt.Trim(), timeout.Token),
            "v2" => await GenerateFluxAsync(prompt.Trim(), timeout.Token),
            _ => throw new ArgumentException("Неизвестный вариант генерации.", nameof(variant))
        };
    }

    private static async Task<GeneratedImage> GeneratePollinationsAsync(string prompt, CancellationToken token)
    {
        var seed = Random.Shared.NextInt64(1, int.MaxValue);
        var url = PollinationsBase + Uri.EscapeDataString(prompt) + $"?width=768&height=768&seed={seed}";
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.UserAgent.ParseAdd("3rad/1.0");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/avif"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/webp"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/png"));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("image/jpeg"));

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
        if (response.StatusCode is HttpStatusCode.PaymentRequired or HttpStatusCode.TooManyRequests)
        {
            var retrySeconds = response.Headers.RetryAfter?.Delta?.TotalSeconds;
            var wait = retrySeconds is > 0
                ? $" Повторите примерно через {Math.Ceiling(retrySeconds.Value)} сек."
                : " Повторите позднее.";
            throw new InvalidOperationException("Variant 1 временно исчерпал общий бесплатный лимит." + wait);
        }
        if (!response.IsSuccessStatusCode)
        {
            var detail = await ReadErrorAsync(response, token);
            throw new InvalidOperationException($"Variant 1 ответил ошибкой {(int)response.StatusCode}. {detail}".Trim());
        }
        return await ReadImageAsync(response, token);
    }

    private static async Task<GeneratedImage> GenerateFluxAsync(string prompt, CancellationToken token)
    {
        var payload = JsonSerializer.Serialize(new
        {
            data = new object[] { prompt, Random.Shared.Next(1, int.MaxValue), true, 1024, 1024, 4 }
        });
        using var submit = new HttpRequestMessage(HttpMethod.Post, FluxSpaceBase + "/gradio_api/call/infer")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json")
        };
        submit.Headers.UserAgent.ParseAdd("3rad/1.0");

        using var submitResponse = await Http.SendAsync(submit, HttpCompletionOption.ResponseHeadersRead, token);
        if (!submitResponse.IsSuccessStatusCode)
        {
            var detail = await ReadErrorAsync(submitResponse, token);
            throw new InvalidOperationException($"Variant 2 не принял запрос ({(int)submitResponse.StatusCode}). {detail}".Trim());
        }

        using var submitJson = await JsonDocument.ParseAsync(
            await submitResponse.Content.ReadAsStreamAsync(token), cancellationToken: token);
        if (!submitJson.RootElement.TryGetProperty("event_id", out var eventIdElement) ||
            eventIdElement.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(eventIdElement.GetString()))
            throw new InvalidOperationException("Variant 2 не вернул идентификатор задачи.");

        var eventId = Uri.EscapeDataString(eventIdElement.GetString()!);
        using var streamRequest = new HttpRequestMessage(HttpMethod.Get, FluxSpaceBase + "/gradio_api/call/infer/" + eventId);
        streamRequest.Headers.UserAgent.ParseAdd("3rad/1.0");
        streamRequest.Headers.Accept.ParseAdd("text/event-stream");

        using var streamResponse = await Http.SendAsync(streamRequest, HttpCompletionOption.ResponseHeadersRead, token);
        if (!streamResponse.IsSuccessStatusCode)
        {
            var detail = await ReadErrorAsync(streamResponse, token);
            throw new InvalidOperationException($"Variant 2 не смог получить результат ({(int)streamResponse.StatusCode}). {detail}".Trim());
        }

        await using var responseStream = await streamResponse.Content.ReadAsStreamAsync(token);
        using var reader = new StreamReader(responseStream);
        string? eventName = null;
        while (await reader.ReadLineAsync(token) is { } line)
        {
            if (line.StartsWith("event:", StringComparison.OrdinalIgnoreCase))
            {
                eventName = line["event:".Length..].Trim();
                continue;
            }
            if (!line.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                continue;

            var data = line["data:".Length..].Trim();
            if (eventName == "error")
                throw new InvalidOperationException("Variant 2 не смог обработать запрос. Попробуйте позже.");
            if (eventName != "complete")
                continue;

            var imageUrl = ExtractFluxImageUrl(data);
            using var imageRequest = new HttpRequestMessage(HttpMethod.Get, imageUrl);
            imageRequest.Headers.UserAgent.ParseAdd("3rad/1.0");
            using var imageResponse = await Http.SendAsync(imageRequest, HttpCompletionOption.ResponseHeadersRead, token);
            if (!imageResponse.IsSuccessStatusCode)
            {
                var detail = await ReadErrorAsync(imageResponse, token);
                throw new InvalidOperationException($"Variant 2 не смог скачать изображение ({(int)imageResponse.StatusCode}). {detail}".Trim());
            }
            return await ReadImageAsync(imageResponse, token);
        }

        throw new InvalidOperationException("Variant 2 завершил соединение без результата. Возможна очередь или временная недоступность.");
    }

    private static Uri ExtractFluxImageUrl(string data)
    {
        using var json = JsonDocument.Parse(data);
        var root = json.RootElement;
        if (root.ValueKind != JsonValueKind.Array || root.GetArrayLength() == 0)
            throw new InvalidOperationException("Variant 2 вернул ответ без изображения.");

        var first = root[0];
        string? value = null;
        if (first.ValueKind == JsonValueKind.String)
            value = first.GetString();
        else if (first.ValueKind == JsonValueKind.Object)
        {
            if (first.TryGetProperty("url", out var urlElement) && urlElement.ValueKind == JsonValueKind.String)
                value = urlElement.GetString();
            else if (first.TryGetProperty("path", out var pathElement) && pathElement.ValueKind == JsonValueKind.String)
                value = pathElement.GetString();
        }

        if (string.IsNullOrWhiteSpace(value))
            throw new InvalidOperationException("Variant 2 вернул неизвестный формат изображения.");

        if (Uri.TryCreate(value, UriKind.Absolute, out var absolute))
        {
            if (absolute.Scheme != Uri.UriSchemeHttps ||
                !absolute.Host.Equals("black-forest-labs-flux-1-schnell.hf.space", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Variant 2 вернул небезопасный адрес изображения.");
            return absolute;
        }

        var path = value.StartsWith('/') ? value : "/" + value;
        return new Uri(FluxSpaceBase + "/file=" + path);
    }

    private static async Task<GeneratedImage> ReadImageAsync(HttpResponseMessage response, CancellationToken token)
    {
        var contentType = response.Content.Headers.ContentType?.MediaType;
        if (contentType is null || !contentType.StartsWith("image/", StringComparison.OrdinalIgnoreCase))
        {
            var detail = await ReadErrorAsync(response, token);
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(detail) ? "Сервис вернул не изображение." : detail);
        }
        if (response.Content.Headers.ContentLength is > MaxImageBytes)
            throw new InvalidOperationException("Изображение слишком большое — максимум 20 МБ.");

        await using var source = await response.Content.ReadAsStreamAsync(token);
        using var output = new MemoryStream();
        var buffer = new byte[32 * 1024];
        while (true)
        {
            var read = await source.ReadAsync(buffer, token);
            if (read == 0) break;
            if (output.Length + read > MaxImageBytes)
                throw new InvalidOperationException("Изображение слишком большое — максимум 20 МБ.");
            output.Write(buffer, 0, read);
        }
        if (output.Length == 0)
            throw new InvalidOperationException("Сервис вернул пустое изображение.");
        return new GeneratedImage(output.ToArray(), contentType);
    }

    private static async Task<string> ReadErrorAsync(HttpResponseMessage response, CancellationToken token)
    {
        try
        {
            var body = (await response.Content.ReadAsStringAsync(token)).Replace('\r', ' ').Replace('\n', ' ').Trim();
            return body.Length > 240 ? body[..240] : body;
        }
        catch
        {
            return string.Empty;
        }
    }
}
