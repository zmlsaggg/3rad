using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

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
    private const string AiHordeBase = "https://aihorde.net/api/v2";
    // Public shared anonymous ID from AI Horde. This is not a private user key.
    private const string AiHordeAnonymousKey = "0000000000";
    private const string AiHordeClientAgent = "3rad:0.1.128:https://github.com/zmlsaggg/3rad";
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
        IProgress<string>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(prompt))
            throw new ArgumentException("Введите описание изображения.", nameof(prompt));
        if (prompt.Length > 1200)
            throw new ArgumentException("Описание слишком длинное. Максимум — 1200 символов.", nameof(prompt));

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(variant == "v4" ? TimeSpan.FromMinutes(8) : TimeSpan.FromMinutes(3));

        return variant switch
        {
            "v1" => await GeneratePollinationsAsync(prompt.Trim(), timeout.Token),
            "v2" => await GenerateFluxAsync(prompt.Trim(), timeout.Token),
            "v4" => await GenerateAiHordeAsync(prompt.Trim(), progress, timeout.Token),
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

            // Gradio 5 moved file responses under /gradio_api/file=.
            var builder = new UriBuilder(absolute);
            if (builder.Path.StartsWith("/file=", StringComparison.Ordinal))
                builder.Path = "/gradio_api" + builder.Path;
            return builder.Uri;
        }

        var path = value.StartsWith('/') ? value : "/" + value;
        if (path.StartsWith("/gradio_api/file=", StringComparison.Ordinal))
            return new Uri(FluxSpaceBase + path);
        if (path.StartsWith("/file=", StringComparison.Ordinal))
            return new Uri(FluxSpaceBase + "/gradio_api" + path);
        return new Uri(FluxSpaceBase + "/gradio_api/file=" + path);
    }

    private static async Task<GeneratedImage> GenerateAiHordeAsync(
        string prompt,
        IProgress<string>? progress,
        CancellationToken token)
    {
        string? requestId = null;
        var completed = false;
        var impossibleChecks = 0;

        try
        {
            progress?.Report("Variant 4: отправляем запрос в общую очередь…");
            var requestBody = JsonSerializer.Serialize(new
            {
                prompt,
                @params = new
                {
                    width = 512,
                    height = 512,
                    steps = 20,
                    cfg_scale = 6,
                    n = 1,
                    karras = true
                },
                nsfw = false,
                censor_nsfw = true,
                slow_workers = false
            });

            using var submit = new HttpRequestMessage(HttpMethod.Post, AiHordeBase + "/generate/async")
            {
                Content = new StringContent(requestBody, Encoding.UTF8, "application/json")
            };
            AddAiHordeHeaders(submit);

            using var submitResponse = await Http.SendAsync(
                submit, HttpCompletionOption.ResponseHeadersRead, token);
            if (!submitResponse.IsSuccessStatusCode)
            {
                var detail = await ReadErrorAsync(submitResponse, token);
                throw new InvalidOperationException(
                    $"Variant 4 не принял запрос ({(int)submitResponse.StatusCode}). {detail}".Trim());
            }

            using var submitJson = await JsonDocument.ParseAsync(
                await submitResponse.Content.ReadAsStreamAsync(token), cancellationToken: token);
            if (!submitJson.RootElement.TryGetProperty("id", out var idElement) ||
                idElement.ValueKind != JsonValueKind.String ||
                string.IsNullOrWhiteSpace(idElement.GetString()))
                throw new InvalidOperationException("Variant 4 не вернул номер задачи.");

            requestId = idElement.GetString();
            progress?.Report("Variant 4: запрос в общей очереди. У анонимного режима низший приоритет…");

            while (true)
            {
                await Task.Delay(TimeSpan.FromSeconds(5), token);
                using var check = new HttpRequestMessage(
                    HttpMethod.Get, AiHordeBase + "/generate/check/" + Uri.EscapeDataString(requestId!));
                AddAiHordeHeaders(check);

                using var checkResponse = await Http.SendAsync(
                    check, HttpCompletionOption.ResponseHeadersRead, token);
                if (!checkResponse.IsSuccessStatusCode)
                {
                    var detail = await ReadErrorAsync(checkResponse, token);
                    throw new InvalidOperationException(
                        $"Variant 4 не смог проверить очередь ({(int)checkResponse.StatusCode}). {detail}".Trim());
                }

                using var checkJson = await JsonDocument.ParseAsync(
                    await checkResponse.Content.ReadAsStreamAsync(token), cancellationToken: token);
                var state = checkJson.RootElement;
                var finished = GetInt(state, "finished");
                var faulted = GetInt(state, "faulted");
                var waiting = GetInt(state, "waiting");
                var processing = GetInt(state, "processing");

                if (finished > 0 || (state.TryGetProperty("done", out var done) && done.ValueKind == JsonValueKind.True))
                {
                    progress?.Report("Variant 4: изображение готово, получаем файл…");
                    using var status = new HttpRequestMessage(
                        HttpMethod.Get, AiHordeBase + "/generate/status/" + Uri.EscapeDataString(requestId!));
                    AddAiHordeHeaders(status);

                    using var statusResponse = await Http.SendAsync(
                        status, HttpCompletionOption.ResponseHeadersRead, token);
                    if (!statusResponse.IsSuccessStatusCode)
                    {
                        var detail = await ReadErrorAsync(statusResponse, token);
                        throw new InvalidOperationException(
                            $"Variant 4 не смог получить результат ({(int)statusResponse.StatusCode}). {detail}".Trim());
                    }

                    using var statusJson = await JsonDocument.ParseAsync(
                        await statusResponse.Content.ReadAsStreamAsync(token), cancellationToken: token);
                    if (!statusJson.RootElement.TryGetProperty("generations", out var generations) ||
                        generations.ValueKind != JsonValueKind.Array ||
                        generations.GetArrayLength() == 0)
                        throw new InvalidOperationException("Variant 4 завершился без готового изображения.");

                    var generation = generations[0];
                    if (generation.TryGetProperty("censored", out var censored) &&
                        censored.ValueKind == JsonValueKind.True)
                        throw new InvalidOperationException("Variant 4 скрыл изображение по правилам сервиса.");

                    if (!generation.TryGetProperty("img", out var imageElement) ||
                        imageElement.ValueKind != JsonValueKind.String)
                        throw new InvalidOperationException("Variant 4 вернул неизвестный формат изображения.");

                    var encoded = imageElement.GetString()!;
                    if (encoded.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                    {
                        var separator = encoded.IndexOf(',');
                        if (separator < 0)
                            throw new InvalidOperationException("Variant 4 вернул повреждённое изображение.");
                        encoded = encoded[(separator + 1)..];
                    }

                    byte[] bytes;
                    try
                    {
                        bytes = Convert.FromBase64String(encoded);
                    }
                    catch (FormatException)
                    {
                        throw new InvalidOperationException("Variant 4 вернул повреждённые данные изображения.");
                    }

                    if (bytes.Length == 0 || bytes.Length > MaxImageBytes)
                        throw new InvalidOperationException("Размер изображения Variant 4 превышает предел 20 МБ.");

                    completed = true;
                    return new GeneratedImage(bytes, DetectImageContentType(bytes));
                }

                if (faulted > 0 && waiting == 0 && processing == 0)
                    throw new InvalidOperationException("Variant 4 не смог создать изображение. Попробуйте позже.");

                var possible = !state.TryGetProperty("is_possible", out var possibleElement) ||
                               possibleElement.ValueKind != JsonValueKind.False;
                impossibleChecks = possible ? 0 : impossibleChecks + 1;
                if (impossibleChecks >= 6)
                    throw new InvalidOperationException("Сейчас нет свободных исполнителей для Variant 4. Попробуйте позже.");

                var queuePosition = GetInt(state, "queue_position");
                var waitSeconds = GetDouble(state, "wait_time");
                var queueText = queuePosition > 0
                    ? $"место в очереди примерно {queuePosition}"
                    : waiting > 0 ? $"в очереди ожидают ещё {waiting} задач" : "ожидаем свободного исполнителя";
                var eta = waitSeconds > 0
                    ? $" · оценка около {Math.Ceiling(waitSeconds / 60)} мин."
                    : string.Empty;
                progress?.Report($"Variant 4: {queueText}{eta}");
            }
        }
        finally
        {
            if (!completed && requestId is not null)
                await CancelAiHordeRequestAsync(requestId);
        }
    }

    private static void AddAiHordeHeaders(HttpRequestMessage request)
    {
        request.Headers.TryAddWithoutValidation("apikey", AiHordeAnonymousKey);
        request.Headers.TryAddWithoutValidation("Client-Agent", AiHordeClientAgent);
    }

    private static async Task CancelAiHordeRequestAsync(string requestId)
    {
        try
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(4));
            using var request = new HttpRequestMessage(
                HttpMethod.Delete, AiHordeBase + "/generate/status/" + Uri.EscapeDataString(requestId));
            AddAiHordeHeaders(request);
            using var response = await Http.SendAsync(request, timeout.Token);
        }
        catch
        {
            // Best-effort cancellation; the anonymous queue may already have completed the task.
        }
    }

    private static int GetInt(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.TryGetInt32(out var result) ? result : 0;

    private static double GetDouble(JsonElement element, string property) =>
        element.TryGetProperty(property, out var value) && value.TryGetDouble(out var result) ? result : 0;

    private static string DetectImageContentType(byte[] bytes)
    {
        if (bytes.Length >= 8 &&
            bytes.AsSpan(0, 8).SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }))
            return "image/png";
        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "image/jpeg";
        if (bytes.Length >= 12 &&
            Encoding.ASCII.GetString(bytes, 0, 4) == "RIFF" &&
            Encoding.ASCII.GetString(bytes, 8, 4) == "WEBP")
            return "image/webp";
        throw new InvalidOperationException("Variant 4 вернул неподдерживаемый формат изображения.");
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
