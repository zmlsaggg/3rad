using System.Windows.Media;

namespace ThreeRad.Themes;

internal static class ThemeCatalog
{
    private static Color C(string value) =>
        (Color)ColorConverter.ConvertFromString(value)!;

    public static IReadOnlyList<BrowserTheme> All { get; } = new[]
    {
        new BrowserTheme(
            "chrome", "Classic", "Чистый светлый интерфейс в стиле Chrome.",
            C("#FFFFFFFF"), C("#DEE3EA"), C("#F8F9FA"), C("#E9EDF2"),
            C("#202124"), C("#68717D"), C("#4285F4"), C("#D9E0E9"),
            C("#E3E7ED"), C("#D4D9E1"), C("#D5DBE4"),
            C("#EAF2FF"), C("#DDE8FF")),

        new BrowserTheme(
            "aurora", "Aurora", "Северное сияние: фиолетовый и бирюзовый.",
            C("#111526"), C("#171D34"), C("#1B2340"), C("#252D4B"),
            C("#F2F5FF"), C("#A7B2D3"), C("#72E6D1"), C("#354162"),
            C("#303B60"), C("#3A4770"), C("#252E4C"),
            C("#6E66C9"), C("#35B8B1")),

        new BrowserTheme(
            "cyberpunk", "Cyberpunk", "Неоновые розовые акценты на тёмном фоне.",
            C("#15111F"), C("#21182D"), C("#261B34"), C("#33213F"),
            C("#FFF2FB"), C("#C0A7C9"), C("#FF4FA3"), C("#4E3158"),
            C("#432445"), C("#573052"), C("#33233F"),
            C("#FF3C9C"), C("#6D4BFF")),

        new BrowserTheme(
            "ocean", "Deep Ocean", "Глубокий синий, холодный голубой и спокойствие.",
            C("#0D1B2A"), C("#13263A"), C("#18314A"), C("#203D59"),
            C("#ECF7FF"), C("#A6C0D6"), C("#53C7F5"), C("#2D4D68"),
            C("#294D6B"), C("#355D7D"), C("#203B55"),
            C("#146B9A"), C("#49C5E8")),

        new BrowserTheme(
            "sakura", "Sakura", "Мягкий розовый с ярким малиновым акцентом.",
            C("#FFF7FA"), C("#F8E7EF"), C("#FFF0F5"), C("#F8E2EC"),
            C("#382331"), C("#8F6F81"), C("#E84D91"), C("#EBCAD8"),
            C("#F5DCE7"), C("#EED0DE"), C("#F1DCE6"),
            C("#F8B5D0"), C("#E8A4C8")),

        new BrowserTheme(
            "mint", "Mint Condition", "Мятный акцент и графитовый интерфейс.",
            C("#111A19"), C("#1B2926"), C("#20312D"), C("#2A3D38"),
            C("#F0FFF9"), C("#A5C6B9"), C("#63E6BE"), C("#38554C"),
            C("#304A42"), C("#3D5D51"), C("#263A34"),
            C("#176A56"), C("#74E6B9")),

        new BrowserTheme(
            "sunset", "Sunset Drive", "Тёплый оранжевый и коралловый градиент.",
            C("#201612"), C("#2D201A"), C("#38251D"), C("#493026"),
            C("#FFF4EA"), C("#D2B6A1"), C("#FF9A5C"), C("#614235"),
            C("#563B2E"), C("#694A38"), C("#422B22"),
            C("#FF774D"), C("#E9B15C")),

        new BrowserTheme(
            "lavender", "Lavender Dream", "Светлая сирень с прохладным фиолетовым.",
            C("#FAF8FF"), C("#EAE5F7"), C("#F4F0FC"), C("#EDE7F7"),
            C("#2C2540"), C("#7D7396"), C("#916BDF"), C("#D7CEE9"),
            C("#E6DDF5"), C("#DCD1EF"), C("#E5DDF1"),
            C("#BBA4EE"), C("#E6BDEB")),

        new BrowserTheme(
            "matrix", "Terminal Green", "Тёмный терминал с кислотно-зелёной подсветкой.",
            C("#0D120E"), C("#131D15"), C("#19251B"), C("#202F23"),
            C("#E8FFE9"), C("#9EB7A1"), C("#9CFF57"), C("#314B35"),
            C("#293E2C"), C("#36503A"), C("#1F3022"),
            C("#1D6A32"), C("#91E84B"))
    };

    public static BrowserTheme Get(string? id) =>
        All.FirstOrDefault(theme => string.Equals(theme.Id, id, StringComparison.OrdinalIgnoreCase))
        ?? All[0];
}
