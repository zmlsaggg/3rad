using System.Windows.Media;

namespace ThreeRad.Themes;

internal static class ThemeCatalog
{
    private static Color C(string value) =>
        (Color)ColorConverter.ConvertFromString(value)!;

    public static IReadOnlyList<BrowserTheme> All { get; } = new[]
    {
        new BrowserTheme(
            "chrome", "Classic", "Сдержанный светлый интерфейс с мягким стеклом.",
            C("#FFF1F3F5"), C("#C8E1E5EA"), C("#C9F0F2F4"), C("#BFE6EAF0"),
            C("#FF25303A"), C("#FF687580"), C("#FF8295A8"), C("#68FFFFFF"),
            C("#50FFFFFF"), C("#70C9D0D8"), C("#A8D9DEE4"),
            C("#FFDDE3E8"), C("#FFF2F4F6")),

        new BrowserTheme(
            "aurora", "Aurora", "Холодный сланец с приглушённым шалфейным акцентом.",
            C("#FF1E2832"), C("#C51F2B35"), C("#CB26333D"), C("#B832414B"),
            C("#FFF0F3F5"), C("#FFAAB5BD"), C("#FF9DB8B0"), C("#55FFFFFF"),
            C("#24FFFFFF"), C("#4699A9A7"), C("#A0273540"),
            C("#FF34434D"), C("#FF1F3038")),

        new BrowserTheme(
            "cyberpunk", "Cyberpunk", "Пыльная слива и графит вместо неонового свечения.",
            C("#FF29242C"), C("#C52E2832"), C("#CB342E38"), C("#B8443C48"),
            C("#FFF4EFF3"), C("#FFB9AEB9"), C("#FFB28FA4"), C("#55FFFFFF"),
            C("#24FFFFFF"), C("#46B28FA4"), C("#A03A3440"),
            C("#FF554A57"), C("#FF302B35")),

        new BrowserTheme(
            "ocean", "Deep Ocean", "Спокойный сине-серый с холодным стеклянным тоном.",
            C("#FF1D2B35"), C("#C5223340"), C("#CB293C49"), C("#B83B4F5D"),
            C("#FFF0F5F7"), C("#FFACBBC3"), C("#FF8EADB6"), C("#55FFFFFF"),
            C("#24FFFFFF"), C("#468EADB6"), C("#A02B3E4A"),
            C("#FF3B5561"), C("#FF263B46")),

        new BrowserTheme(
            "sakura", "Sakura", "Пудровый розовый и спокойная розово-серая палитра.",
            C("#FFF3ECEF"), C("#CBE6DCE2"), C("#D0F7EFF2"), C("#C8E9DDE4"),
            C("#FF3B3037"), C("#FF887983"), C("#FFB4879A"), C("#78FFFFFF"),
            C("#58FFFFFF"), C("#70D5BFC9"), C("#B8E8DCE2"),
            C("#FFE8D8E0"), C("#FFF4EDEF")),

        new BrowserTheme(
            "mint", "Mint Condition", "Тёмный хвойный оттенок с мягким шалфейным акцентом.",
            C("#FF202B28"), C("#C524312D"), C("#CB2A3833"), C("#B83A4943"),
            C("#FFEEF4F0"), C("#FFA9B9B0"), C("#FF91B2A2"), C("#55FFFFFF"),
            C("#24FFFFFF"), C("#4691B2A2"), C("#A02D3C36"),
            C("#FF3D5149"), C("#FF25342F")),

        new BrowserTheme(
            "sunset", "Sunset Drive", "Тёплый дымчатый коричневый и выцветшая терракота.",
            C("#FF302822"), C("#C5372D26"), C("#CB40352D"), C("#B8504339"),
            C("#FFF5EFE9"), C("#FFC4B5A8"), C("#FFBD927B"), C("#55FFFFFF"),
            C("#24FFFFFF"), C("#46BD927B"), C("#A0443830"),
            C("#FF59483C"), C("#FF382E27")),

        new BrowserTheme(
            "lavender", "Lavender Dream", "Светлый лавандово-серый без ярких фиолетовых вспышек.",
            C("#FFF0EFF4"), C("#CBE3E0E9"), C("#D0F2F0F5"), C("#C8E4E1EA"),
            C("#FF302D39"), C("#FF7E798B"), C("#FF9990B0"), C("#78FFFFFF"),
            C("#58FFFFFF"), C("#709B93B1"), C("#B8E2DFE8"),
            C("#FFE1DDE9"), C("#FFF1EFF5")),

        new BrowserTheme(
            "matrix", "Terminal Green", "Глубокий графит с естественным оливково-зелёным.",
            C("#FF242B25"), C("#C52B342C"), C("#CB333D34"), C("#B8434D43"),
            C("#FFF0F3EC"), C("#FFABB5A7"), C("#FF9EAD91"), C("#55FFFFFF"),
            C("#24FFFFFF"), C("#469EAD91"), C("#A0343F35"),
            C("#FF485345"), C("#FF29332B"))
    };

    public static BrowserTheme Get(string? id) =>
        All.FirstOrDefault(theme => string.Equals(theme.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? All[0];
}
