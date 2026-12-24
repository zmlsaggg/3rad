namespace ThreeRad.Services;

/// <summary>An AI chat opened as its own website, under the account the user signs in to there.</summary>
/// <param name="SessionCookies">
/// Name prefixes of the cookies the site sets after sign-in. Only the names are checked. Empty when
/// the site keeps its session elsewhere, so the state is unknown.
/// </param>
/// <param name="SignInUrls">Further sites that hold the same session.</param>
/// <param name="SharedAccount">Set when signing out also affects the owner's other services.</param>
internal sealed record AiService(
    string Id,
    string Name,
    string Url,
    string[] SessionCookies,
    string[] SignInUrls,
    string? SharedAccount = null);

internal static class AiServices
{
    public static IReadOnlyList<AiService> All { get; } = new[]
    {
        new AiService("claude", "Claude", "https://claude.ai/new", ["sessionKey"], []),
        new AiService("chatgpt", "ChatGPT", "https://chatgpt.com/",
            ["__Secure-next-auth.session-token"], ["https://auth.openai.com/"]),
        new AiService("gemini", "Gemini", "https://gemini.google.com/app",
            ["__Secure-1PSID"], ["https://accounts.google.com/"], "Google"),
        new AiService("grok", "Grok", "https://grok.com/", ["sso"], ["https://accounts.x.ai/"]),
        new AiService("deepseek", "DeepSeek", "https://chat.deepseek.com/", [], []),
        new AiService("perplexity", "Perplexity", "https://www.perplexity.ai/",
            ["__Secure-pplx.session", "__Secure-next-auth.session-token"], []),
        new AiService("copilot", "Copilot", "https://copilot.microsoft.com/", [], []),
        new AiService("qwen", "Qwen", "https://chat.qwen.ai/", [], []),
        new AiService("kimi", "Kimi", "https://www.kimi.com/", [], []),
        new AiService("mistral", "Mistral", "https://chat.mistral.ai/chat", [], []),
        new AiService("alice", "Алиса", "https://alice.yandex.ru/",
            ["Session_id"], ["https://passport.yandex.ru/"], "Яндекс")
    };
}
