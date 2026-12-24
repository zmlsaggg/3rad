using System.Windows.Media;
namespace ThreeRad.Themes;
internal static class ThemeCatalog
{
    private static Color C(string value)=>(Color)ColorConverter.ConvertFromString(value)!;
    public static IReadOnlyList<BrowserTheme> All {get;}=new[]{
        new BrowserTheme("chrome","Classic",C("#F1F3F5"),C("#E4E8EC"),C("#F0F2F4"),C("#E9ECF1"),C("#25303A"),C("#687580"),C("#8295A8")),
        new BrowserTheme("aurora","Aurora",C("#1E2832"),C("#1F2A34"),C("#24313B"),C("#2E3D47"),C("#F0F3F5"),C("#AAB5BD"),C("#9DB8B0")),
        new BrowserTheme("cyberpunk","Cyberpunk",C("#29242C"),C("#2D2731"),C("#322C36"),C("#3F3843"),C("#F4EFF3"),C("#B9AEB9"),C("#B28FA4")),
        new BrowserTheme("ocean","Deep Ocean",C("#1D2B35"),C("#21313D"),C("#273945"),C("#354956"),C("#F0F5F7"),C("#ACBBC3"),C("#8EADB6")),
        new BrowserTheme("sakura","Sakura",C("#F3ECEF"),C("#E9DFE5"),C("#F6EEF1"),C("#ECE1E7"),C("#3B3037"),C("#887983"),C("#B4879A")),
        new BrowserTheme("mint","Mint Condition",C("#202B28"),C("#23302C"),C("#283531"),C("#35433E"),C("#EEF4F0"),C("#A9B9B0"),C("#91B2A2")),
        new BrowserTheme("sunset","Sunset Drive",C("#302822"),C("#352C25"),C("#3D322B"),C("#4B3E35"),C("#F5EFE9"),C("#C4B5A8"),C("#BD927B")),
        new BrowserTheme("lavender","Lavender Dream",C("#F0EFF4"),C("#E6E3EB"),C("#F2F0F5"),C("#E7E4EC"),C("#302D39"),C("#7E798B"),C("#9990B0")),
        new BrowserTheme("matrix","Terminal Green",C("#242B25"),C("#29322A"),C("#303931"),C("#3E473E"),C("#F0F3EC"),C("#ABB5A7"),C("#9EAD91"))
    };
    public static IReadOnlyList<BrowserTheme> GetAll(IEnumerable<ImportedBrowserTheme>? imported)=>All.Concat((imported??[]).Select(ToBrowserTheme)).ToArray();
    public static BrowserTheme Get(string? id,IEnumerable<ImportedBrowserTheme>? imported=null)
    {
        var builtIn=All.FirstOrDefault(x=>string.Equals(x.Id,id,StringComparison.OrdinalIgnoreCase));
        if(builtIn is not null)return builtIn;
        var saved=(imported??[]).FirstOrDefault(x=>string.Equals(x.Id,id,StringComparison.OrdinalIgnoreCase));
        return saved is null?All[0]:ToBrowserTheme(saved);
    }
    private static BrowserTheme ToBrowserTheme(ImportedBrowserTheme t)=>new(t.Id,t.Name,Parse(t.Page,All[0].Page),Parse(t.TabStrip,All[0].TabStrip),Parse(t.Toolbar,All[0].Toolbar),Parse(t.Address,All[0].Address),Parse(t.Text,All[0].Text),Parse(t.MutedText,All[0].MutedText),Parse(t.Accent,All[0].Accent));
    private static Color Parse(string? s,Color fallback){try{return s is null?fallback:(Color)ColorConverter.ConvertFromString(s)!;}catch{return fallback;}}
}
