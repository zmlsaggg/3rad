using System.Windows.Media;

namespace ThreeRad.Themes;

internal static class ThemeCatalog
{
    private static Color C(string value) => (Color)ColorConverter.ConvertFromString(value)!;

    public static IReadOnlyList<BrowserTheme> All { get; } = Tune(
    [
        new("chrome", "Classic", C("#F1F3F5"), C("#E4E8EC"), C("#F0F2F4"), C("#E9ECF1"), C("#25303A"), C("#687580"), C("#8295A8")),
        new("aurora", "Aurora", C("#1E2832"), C("#1F2A34"), C("#24313B"), C("#2E3D47"), C("#F0F3F5"), C("#AAB5BD"), C("#9DB8B0")),
        new("cyberpunk", "Cyberpunk", C("#29242C"), C("#2D2731"), C("#322C36"), C("#3F3843"), C("#F4EFF3"), C("#B9AEB9"), C("#B28FA4")),
        new("ocean", "Deep Ocean", C("#1D2B35"), C("#21313D"), C("#273945"), C("#354956"), C("#F0F5F7"), C("#ACBBC3"), C("#8EADB6")),
        new("sakura", "Sakura", C("#F3ECEF"), C("#E9DFE5"), C("#F6EEF1"), C("#ECE1E7"), C("#3B3037"), C("#887983"), C("#B4879A")),
        new("mint", "Mint Condition", C("#202B28"), C("#23302C"), C("#283531"), C("#35433E"), C("#EEF4F0"), C("#A9B9B0"), C("#91B2A2")),
        new("sunset", "Sunset Drive", C("#302822"), C("#352C25"), C("#3D322B"), C("#4B3E35"), C("#F5EFE9"), C("#C4B5A8"), C("#BD927B")),
        new("lavender", "Lavender Dream", C("#F0EFF4"), C("#E6E3EB"), C("#F2F0F5"), C("#E7E4EC"), C("#302D39"), C("#7E798B"), C("#9990B0")),
        new("matrix", "Terminal Green", C("#242B25"), C("#29322A"), C("#303931"), C("#3E473E"), C("#F0F3EC"), C("#ABB5A7"), C("#9EAD91")),
        new("nord", "Nord", C("#2E3440"), C("#3B4252"), C("#434C5E"), C("#4C566A"), C("#ECEFF4"), C("#B8C0CC"), C("#88C0D0")),
        new("dracula", "Dracula", C("#282A36"), C("#21222C"), C("#343746"), C("#44475A"), C("#F8F8F2"), C("#BDBDD0"), C("#BD93F9")),
        new("gruvbox", "Gruvbox Dark", C("#282828"), C("#1D2021"), C("#32302F"), C("#3C3836"), C("#EBDBB2"), C("#BDAE93"), C("#FABD2F")),
        new("solarized", "Solarized Night", C("#002B36"), C("#073642"), C("#0A3F4A"), C("#124B56"), C("#EEE8D5"), C("#93A1A1"), C("#2AA198")),
        new("tokyo", "Tokyo Night", C("#1A1B2B"), C("#171827"), C("#202238"), C("#292D46"), C("#C0CAF5"), C("#8F9BC8"), C("#7AA2F7")),
        new("catppuccin", "Catppuccin Mocha", C("#1E1E2E"), C("#181825"), C("#242438"), C("#313149"), C("#CDD6F4"), C("#A6ADC8"), C("#CBA6F7")),
        new("rosepine", "Rosé Pine", C("#191724"), C("#1F1D2E"), C("#26233A"), C("#312E46"), C("#E0DEF4"), C("#908CAA"), C("#EBBCBA")),
        new("monokai", "Monokai", C("#272822"), C("#1E1F1C"), C("#30312A"), C("#3B3C33"), C("#F8F8F2"), C("#B8B8A8"), C("#A6E22E")),
        new("everforest", "Everforest", C("#2D353B"), C("#272E33"), C("#343F44"), C("#3D484D"), C("#D3C6AA"), C("#9DAE9A"), C("#A7C080")),
        new("midnight", "Midnight Purple", C("#171526"), C("#1E1B35"), C("#272344"), C("#332B54"), C("#F0ECFF"), C("#B5A9D6"), C("#A88BFA")),
        new("graphite", "Graphite", C("#25282C"), C("#1E2023"), C("#2D3035"), C("#373B42"), C("#E8EAED"), C("#A4A9B0"), C("#A9B8C7")),
        new("arctic", "Arctic Glass", C("#EAF1F6"), C("#DCE7F0"), C("#F1F6FA"), C("#E2EBF3"), C("#273746"), C("#63788B"), C("#4F88B8")),
        new("peach", "Peach Soda", C("#FFF1E9"), C("#F7E2D9"), C("#FFF6F0"), C("#F9E6DF"), C("#4D3537"), C("#916F73"), C("#E58A83")),
        new("forest", "Forest Canopy", C("#1C2A25"), C("#21332A"), C("#293B31"), C("#35483B"), C("#E9F0E7"), C("#A4B5A2"), C("#93B77E")),
        new("amethyst", "Amethyst Glow", C("#241C32"), C("#2D2340"), C("#35294A"), C("#423456"), C("#F4EBFF"), C("#C0ADD6"), C("#C39BFF")),
        new("desert", "Desert Dusk", C("#332B27"), C("#3D322B"), C("#493A31"), C("#57453A"), C("#F5EBDD"), C("#C5B39E"), C("#D5A36C")),
        new("vaporwave", "Vaporwave", C("#251C35"), C("#302142"), C("#3A2850"), C("#48315D"), C("#F8ECFF"), C("#C5A9D6"), C("#F28BC7")),
        new("bloodmoon", "Blood Moon", C("#24191D"), C("#2F1E24"), C("#39252C"), C("#4A2D35"), C("#F7E9E9"), C("#C5A5AB"), C("#E36D7B")),
        new("skyline", "Pastel Skyline", C("#EEF2FF"), C("#E2E8FA"), C("#F3F5FF"), C("#E7EBFB"), C("#293653"), C("#6F7D9B"), C("#7896D4")),
        new("coffee", "Coffee & Cocoa", C("#2D241F"), C("#362A23"), C("#403128"), C("#4D3A2D"), C("#F2E6D8"), C("#BDAA96"), C("#D3A77B")),
        new("obsidian", "Obsidian", C("#17191D"), C("#111317"), C("#202329"), C("#2A2E35"), C("#ECEFF4"), C("#A0A7B3"), C("#7DD3C7")),
        new("citrus", "Citrus Pop", C("#20251D"), C("#282F23"), C("#303A28"), C("#3A452F"), C("#F2F8E8"), C("#B7C39F"), C("#C4E36D")),
        new("blueprint", "Blueprint", C("#122A43"), C("#183654"), C("#1C3F62"), C("#244B70"), C("#E8F2FF"), C("#A7C3E5"), C("#64B5E5")),
        new("rose", "Rose Quartz", C("#F5E8ED"), C("#EBD9E1"), C("#F9EEF2"), C("#EEDFE7"), C("#49313C"), C("#8E7380"), C("#C581A2")),
        new("neon", "Neon Night", C("#151B24"), C("#1B2430"), C("#222D3B"), C("#2A3A4B"), C("#F0F7FF"), C("#A9BDCF"), C("#61E7D7")),
        new("dots", "Dot Grid", C("#F4F5F7"), C("#E6E8EC"), C("#F7F8FA"), C("#EDEFF3"), C("#2A2F38"), C("#6B7280"), C("#4F7CFF"), Wallpapers.Dots),
        new("stripes", "Pinstripe Night", C("#1F2326"), C("#262B2F"), C("#2A3035"), C("#343B41"), C("#E6EAEE"), C("#9AA4AE"), C("#5FB3B3"), Wallpapers.Stripes),
        new("graph", "Graph Paper", C("#FBFAF5"), C("#EEEDE6"), C("#F7F6EF"), C("#F0EFE8"), C("#2F3437"), C("#7A7F84"), C("#D9822B"), Wallpapers.Grid),
        // Animated: the pattern glides; the switch in settings turns it off.
        new("checker", "Checkerboard Night", C("#1E2127"), C("#1A1D23"), C("#22262D"), C("#2B3038"), C("#E5E9F0"), C("#8D96A3"), C("#F7B267"), Wallpapers.Checker, false, true),
        new("chevron", "Zigzag Sunset", C("#FFF4EC"), C("#F6E6DA"), C("#FBEEE4"), C("#FFFAF6"), C("#3D2B2B"), C("#8A6F6A"), C("#E4572E"), Wallpapers.Chevron, false, true),
        new("plus", "Mint Crosses", C("#EAF6F1"), C("#DDEFE7"), C("#E6F4EC"), C("#F5FBF8"), C("#1F3B33"), C("#6A8A80"), C("#2BB673"), Wallpapers.Plus, false, true),
        // Still: the design is static, so there is no animation switch.
        new("ledger", "Ledger Paper", C("#F7F3EA"), C("#EFE9DC"), C("#F4EFE3"), C("#FBF8F1"), C("#2F2A24"), C("#7D7365"), C("#3E7CB1"), Wallpapers.Grid, false, false),
        new("drafting", "Drafting Table", C("#16283A"), C("#132233"), C("#1A3044"), C("#20394F"), C("#E3EEF8"), C("#8FA8BF"), C("#F2C15B"), Wallpapers.Grid, false, false),
        new("stitch", "Quiet Chevron", C("#20242A"), C("#1B1F24"), C("#262B32"), C("#2C323A"), C("#E4E8EE"), C("#98A2AF"), C("#7FC8A9"), Wallpapers.Chevron, false, false),
        new("sand", "Sand Dots", C("#F3EBDD"), C("#E9DFCD"), C("#F6EFE2"), C("#FBF7EF"), C("#3A3026"), C("#8A7A66"), C("#C0683E"), Wallpapers.Dots, false, false),
        // Animated patterns, still by default: the switch in settings starts them. Each has its own motion.
        new("waves", "Tidewater", C("#1B2A2E"), C("#213439"), C("#263D42"), C("#2F4A50"), C("#E4F1F1"), C("#93B0B2"), C("#4FD1C5"), Wallpapers.Waves, false, true),
        new("bricks", "Terracotta Wall", C("#F6EEE6"), C("#EEE3D7"), C("#F3EADF"), C("#FAF5EE"), C("#3B2A22"), C("#8C7364"), C("#C8553D"), Wallpapers.Bricks, false, true),
        new("rings", "Orbit Violet", C("#1E1A2E"), C("#251F3A"), C("#2B2445"), C("#352C55"), C("#EDE9FF"), C("#A49CC8"), C("#B794F4"), Wallpapers.Rings, false, true),
        new("dashes", "Dash Line", C("#EEF2F7"), C("#E2E8F1"), C("#EBF0F6"), C("#F7F9FC"), C("#1F2A3A"), C("#6F7F95"), C("#3B82F6"), Wallpapers.Dashes, false, true),
        new("crosshatch", "Crosshatch Ink", C("#15191F"), C("#111419"), C("#1B2029"), C("#232A35"), C("#E6EAF0"), C("#8C97A6"), C("#F2A65A"), Wallpapers.Crosshatch, false, true),
        new("diamonds", "Diamond Lattice", C("#F7F1E3"), C("#EFE6D2"), C("#F4EDDC"), C("#FBF7EC"), C("#2B2A26"), C("#857F70"), C("#2E8B7A"), Wallpapers.Diamonds, false, true),
        new("confetti", "Confetti Drift", C("#F4F0FA"), C("#ECE6F6"), C("#F0EBF8"), C("#FAF8FD"), C("#2D2540"), C("#8A80A0"), C("#E0457B"), Wallpapers.Confetti, false, true)
    ]);

    /// <summary>
    /// Animation rules for built-in themes. A theme whose pattern moves animates by default; a theme with a
    /// still pattern gets no animation switch at all. Noise keeps its switch, because its shimmer is an animation.
    /// </summary>
    private static IReadOnlyList<BrowserTheme> Tune(IEnumerable<BrowserTheme> themes) => themes.Select(theme =>
    {
        var (dx, dy, _) = Wallpapers.MotionOf(theme.Wallpaper);
        var moves = dx != 0 || dy != 0;
        var noise = theme.Wallpaper == Wallpapers.Noise;
        return theme with { AnimatedByDefault = moves, Animatable = moves || noise };
    }).ToArray();

    public static IReadOnlyList<BrowserTheme> GetAll(IEnumerable<ImportedBrowserTheme>? imported) =>
        All.Concat((imported ?? []).Select(ToBrowserTheme)).ToArray();

    public static BrowserTheme Get(string? id, IEnumerable<ImportedBrowserTheme>? imported = null)
    {
        var builtIn = All.FirstOrDefault(theme => string.Equals(theme.Id, id, StringComparison.OrdinalIgnoreCase));
        if (builtIn is not null)
            return builtIn;
        var saved = (imported ?? []).FirstOrDefault(theme => string.Equals(theme.Id, id, StringComparison.OrdinalIgnoreCase));
        return saved is null ? All[0] : ToBrowserTheme(saved);
    }

    private static BrowserTheme ToBrowserTheme(ImportedBrowserTheme theme) => new(
        theme.Id, theme.Name,
        Parse(theme.Page, All[0].Page), Parse(theme.TabStrip, All[0].TabStrip),
        Parse(theme.Toolbar, All[0].Toolbar), Parse(theme.Address, All[0].Address),
        Parse(theme.Text, All[0].Text), Parse(theme.MutedText, All[0].MutedText), Parse(theme.Accent, All[0].Accent),
        Wallpapers.Known(theme.Wallpaper), theme.AnimatedByDefault);

    private static Color Parse(string? value, Color fallback)
    {
        try { return value is null ? fallback : (Color)ColorConverter.ConvertFromString(value)!; }
        catch { return fallback; }
    }
}
