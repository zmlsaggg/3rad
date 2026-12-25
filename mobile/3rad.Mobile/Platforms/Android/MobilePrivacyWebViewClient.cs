using System.IO;
using System.Text;
using System.Text.Encodings.Web;
using Android.Webkit;
using Microsoft.Maui.Platform;
using Microsoft.Maui.Handlers;

namespace ThreeRad.Mobile;

/// <summary>
/// Extends MAUI's WebView client instead of replacing its navigation callbacks.
/// That keeps MAUI's Navigating/Navigated events working while blocking known trackers.
/// </summary>
internal sealed class MobilePrivacyWebViewClient(WebViewHandler handler) : MauiWebViewClient(handler)
{
    public override WebResourceResponse? ShouldInterceptRequest(Android.Webkit.WebView? view, IWebResourceRequest? request)
    {
        try
        {
            var requestUrl = request?.Url?.ToString();
            var pageUrl = view?.Url;
            var settings = MobilePrivacyPlatform.CurrentSettings;
            var decision = MobileFilterListService.CheckRequest(
                requestUrl,
                pageUrl,
                request?.IsForMainFrame == true,
                settings);
            if (decision.Blocked)
            {
                MobileFilterListService.RecordBlocked(
                    request?.IsForMainFrame == true ? requestUrl : pageUrl ?? requestUrl,
                    decision.Source);
                if (decision.IsMalware && request?.IsForMainFrame == true &&
                    Uri.TryCreate(requestUrl, UriKind.Absolute, out var blockedUri))
                {
                    var host = HtmlEncoder.Default.Encode(blockedUri.Host);
                    var html = "<!doctype html><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'>" +
                               "<title>3rad · опасный сайт заблокирован</title>" +
                               "<body style='margin:0;padding:32px;background:#101116;color:#f4f2fa;font:16px sans-serif'>" +
                               "<h2>Сайт заблокирован</h2><p>Домен <b>" + host +
                               "</b> присутствует в списке URLhaus как источник вредоносного содержимого.</p>" +
                               "<p>Если считаешь это ошибкой, проверь адрес и список URLhaus в настройках защиты.</p></body>";
                    return new WebResourceResponse(
                        "text/html",
                        "utf-8",
                        new MemoryStream(Encoding.UTF8.GetBytes(html)));
                }

                return new WebResourceResponse("text/plain", "utf-8", new MemoryStream());
            }
        }
        catch
        {
            // Privacy filtering is best-effort; never let a tracker-rule exception crash Chromium.
        }

        return base.ShouldInterceptRequest(view, request);
    }
}
