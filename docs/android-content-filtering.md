# Android content filtering

3rad Android uses the system Android WebView. The built-in filter is a lightweight **network-domain** matcher; it is not a full uBlock Origin or Adblock Plus engine.

## Sources

| List | Purpose | Source |
|---|---|---|
| EasyList | Advertising domains | https://easylist.to/easylist/easylist.txt |
| EasyPrivacy | Tracking and analytics domains | https://easylist.to/easylist/easyprivacy.txt |
| URLhaus | Domains and IPv4 hosts associated with malware distribution | https://malware-filter.gitlab.io/malware-filter/urlhaus-filter-agh-online.txt |

The lists are public subscriptions maintained outside 3rad. Their maintainers control the rule content and update schedule.

## Supported rule subset

The parser accepts:
- ABP domain anchors such as `||ads.example^`.
- ABP third-party-only domain rules `||tracker.example^$third-party`.
- Domain exceptions `@@||example.com^` and document exceptions `@@||example.com^$document`.
- Hosts-file entries such as `0.0.0.0 ads.example` and plain domain entries.

Unsupported rules are counted and skipped. This includes path-specific URL patterns, resource-type combinations, regular expressions, generic wildcards, cosmetic selectors (`##` / `#@#`), scriptlets and procedural cosmetic rules. The parser never widens a path-specific or resource-specific rule into a host-wide block.

Balanced mode applies EasyList/EasyPrivacy domain rules to third-party requests. Strict mode also applies general domain rules to first-party subresources. Third-party-only rules stay third-party-only. Main-frame requests are not blocked by advertising lists, but URLhaus malware-domain entries and explicit user block rules can block a top-level navigation.

The existing small offline tracker list remains available if downloaded lists are unavailable. User allowlist and custom block entries accept one domain per line. A user allowlist bypasses ad/tracker matching for that site; URLhaus threat-domain matches remain blocking.

## Updates and local storage

- Cached text lists are stored in the application's private data directory.
- A successful automatic refresh is scheduled weekly. If a source fails, the last saved copy remains active and the app can retry after six hours.
- Manual update is available on the Protection page.
- Downloads are HTTPS-only, limited to 16 MiB per list, and rejected if the response looks like an HTML error page or contains no supported rules.
- New content is written to a temporary file and replaces the previous copy only after validation.
- Request matching uses an in-memory snapshot; it does not parse filter text or read files for every network request.

The dashboard reports loaded supported rules, skipped rules, list update status, blocked request counts, top blocked sources and top affected sites. Statistics are in-memory and reset when the app process restarts.

## Engine limitations

Android WebView exposes a request interception callback but does not provide a complete uBlock/ABP-compatible engine. This implementation therefore does not remove ad elements from a page, apply cosmetic CSS, execute scriptlets, or evaluate every ABP option. It also cannot guarantee the same coverage as desktop uBlock Origin Lite.

URLhaus uses domain-level threat entries in this feed. A listed host can be blocked even if a particular path on that host is benign. This is a deliberate security trade-off; the URLhaus filter can be disabled in Protection settings if a host is incorrectly classified.
