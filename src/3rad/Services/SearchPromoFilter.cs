using System.Text.Json;
using ThreeRad.Shared;

namespace ThreeRad.Services;

/// <summary>
/// Hides promotions of other browsers (for example "Выбирайте Chrome… Скачать Chrome") on the result pages
/// of the search engines in the catalog. The script does nothing on any other site.
/// It only hides a block when the block has a browser name and a download call to action, and
/// the block does not contain a search result title link, so ordinary results stay visible.
/// </summary>
internal static class SearchPromoFilter
{
    private static readonly string[] SecondLevelSuffixes = ["co", "com", "org", "net", "ne", "or", "gov"];

    /// <summary>Script for every new document. <paramref name="enabled"/> is read when the page is created.</summary>
    public static string Script(bool enabled)
    {
        var names = SharedSearchEngineCatalog.All
            .Where(engine => !engine.RequiresTor)
            .Select(engine => Uri.TryCreate(engine.UrlTemplate.Replace("%s", "x", StringComparison.Ordinal), UriKind.Absolute, out var uri)
                ? RegistrableLabel(uri.Host)
                : null)
            .Where(name => !string.IsNullOrEmpty(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

        return Template
            .Replace("__ENABLED__", enabled ? "true" : "false", StringComparison.Ordinal)
            .Replace("__NAMES__", JsonSerializer.Serialize(names), StringComparison.Ordinal);
    }

    /// <summary>"www.google.co.uk" → "google"; "search.yahoo.co.jp" → "yahoo".</summary>
    private static string RegistrableLabel(string host)
    {
        var parts = host.ToLowerInvariant().Split('.');
        var index = parts.Length - 2;
        if (index > 0 && SecondLevelSuffixes.Contains(parts[index]))
            index--;
        return index >= 0 ? parts[index] : host;
    }

    private const string Template = """
        (() => {
          const enabled = __ENABLED__;
          if (!enabled || window.top !== window || window.__3radPromoFilter) return;
          const names = __NAMES__;
          // Only the result hosts of an engine: www, search, nova, go and similar. Other products of the same
          // company (mail, docs, drive, maps, translate, …) are left alone.
          const RESULT_LABELS = ['', 'www', 'm', 'search', 'nova', 'go', 'ru', 'en', 'de'];
          const host = location.hostname.toLowerCase();
          const parts = host.split('.');
          let regIndex = parts.length - 2;
          if (regIndex > 0 && ['co','com','org','net','ne','or','gov'].includes(parts[regIndex])) regIndex--;
          if (regIndex < 0 || !names.includes(parts[regIndex])) return;
          const subdomain = parts.slice(0, regIndex).join('.');
          if (!RESULT_LABELS.includes(subdomain)) return;
          window.__3radPromoFilter = true;

          const BROWSER = /(chrome|firefox|opera|microsoft edge|brave|vivaldi|yandex browser|яндекс\s*браузер|tor browser)/i;
          const CTA = /(скачать|download|установить|install|отказаться|no thanks|выбирайте|switch to|get chrome|попробовать)/i;
          const HEADING = 'h1,h2,h3,h4,[role=heading]';
          const isPromoText = text => text.length > 0 && text.length <= 700 && BROWSER.test(text) && CTA.test(text);

          // A result title is a link around a heading. Such a block is an ordinary result, never a promotion.
          const hasResultTitle = node => node.querySelector('h2 a, h3 a, h4 a, a h2, a h3, a h4') !== null;

          function containerFor(el) {
            let best = null;
            for (let node = el, depth = 0; node && node !== document.body && depth < 10; node = node.parentElement, depth++) {
              const text = (node.innerText || node.textContent || '').trim();
              if (text.length > 700) break;
              if (hasResultTitle(node) || node.querySelectorAll('a[href]').length > 6) break;
              best = node;
            }
            return best && isPromoText((best.innerText || best.textContent || '').trim()) ? best : null;
          }

          function scan() {
            const candidates = document.querySelectorAll('a[href], button, [role=button], input[type=submit]');
            for (const el of candidates) {
              if (el.closest('[data-3rad-promo]')) continue;
              const text = ((el.innerText || el.value || el.textContent) || '').trim();
              if (text.length === 0 || text.length > 60 || !BROWSER.test(text) || !CTA.test(text)) continue;
              const block = containerFor(el);
              if (block) {
                block.setAttribute('data-3rad-promo', '1');
                block.style.setProperty('display', 'none', 'important');
              }
            }
          }

          let queued = false;
          const schedule = () => {
            if (queued) return;
            queued = true;
            setTimeout(() => { queued = false; scan(); }, 250);
          };
          new MutationObserver(schedule).observe(document.documentElement, { childList: true, subtree: true });
          scan();
        })();
        """;
}
