using Microsoft.Maui.Controls;
using Microsoft.Maui.Graphics;

namespace ThreeRad.Mobile;

internal sealed class MobileStorePage : ContentPage
{
    private sealed record Provider(string Category, string Name, string Description, Func<string, string> Url);
    private readonly Action<string> _openUrl;
    private readonly SearchBar _search;
    private readonly VerticalStackLayout _items;
    private readonly List<Provider> _providers =
    [
        new("apps","Microsoft Store","Каталог приложений Windows.",q=>"https://apps.microsoft.com/search?query="+Uri.EscapeDataString(q)),
        new("apps","Uptodown Desktop","Каталог программ для компьютера.",q=>"https://www.uptodown.com/"),
        new("apps","WinGet Packages","Репозиторий манифестов Windows Package Manager.",q=>"https://github.com/microsoft/winget-pkgs/search?q="+Uri.EscapeDataString(q)+"&type=code"),
        new("apps","Chocolatey","Каталог пакетов Windows.",q=>"https://community.chocolatey.org/packages?q="+Uri.EscapeDataString(q)),
        new("games","Steam","Игры, демо и бесплатные проекты.",q=>"https://store.steampowered.com/search/?term="+Uri.EscapeDataString(q)),
        new("games","Epic Games Store","Каталог игр и бесплатные раздачи.",q=>"https://store.epicgames.com/en-US/browse?q="+Uri.EscapeDataString(q)),
        new("games","GOG","Игры без DRM и классика ПК.",q=>"https://www.gog.com/en/games?query="+Uri.EscapeDataString(q)),
        new("games","itch.io","Инди-игры и игровые джемы.",q=>"https://itch.io/search?q="+Uri.EscapeDataString(q)),
        new("android","Google Play","Официальный Android-магазин.",q=>"https://play.google.com/store/search?q="+Uri.EscapeDataString(q)+"&c=apps"),
        new("android","F-Droid","Каталог свободных Android-приложений.",q=>"https://search.f-droid.org/?q="+Uri.EscapeDataString(q)+"&type=apps"),
        new("android","Aurora Store","Открытый клиент Google Play; страница установки F-Droid.",q=>"https://f-droid.org/packages/com.aurora.store/"),
        new("android","Samsung Galaxy Store","Магазин Samsung.",q=>"https://galaxystore.samsung.com/"),
        new("android","Huawei AppGallery","Магазин Huawei.",q=>"https://appgallery.huawei.com/"),
        new("android","APKMirror","Сторонний каталог APK; сверяйте подпись.",q=>"https://www.apkmirror.com/?post_type=app_release&searchtype=apk&s="+Uri.EscapeDataString(q)),
        new("android","APKPure","Сторонний каталог APK; сверяйте подпись.",q=>"https://apkpure.com/search?q="+Uri.EscapeDataString(q)),
        new("android","Uptodown Android","Каталог Android-приложений.",q=>"https://en.uptodown.com/android"),
        new("themes","Chrome Web Store Themes","Темы Chrome и Edge (CRX).",q=>"https://chromewebstore.google.com/category/themes"),
        new("themes","Firefox Themes","Темы Firefox (XPI).",q=>"https://addons.mozilla.org/firefox/themes/"),
        new("themes","Microsoft Edge Add-ons","Каталог оформления Microsoft Edge.",q=>"https://microsoftedge.microsoft.com/addons/Microsoft-Edge-Extensions-Home?category=Appearance"),
        new("themes","Vivaldi Themes","Темы Vivaldi.",q=>"https://themes.vivaldi.net/")
    ];
    private string _category = "all";

    public MobileStorePage(Action<string> openUrl)
    {
        _openUrl=openUrl;
        Title="Магазин";
        BackgroundColor=Color.FromArgb("#111216");
        _search=new SearchBar{Placeholder="Найти приложение, игру или тему…",TextColor=Colors.White,PlaceholderColor=Color.FromArgb("#9296a2"),BackgroundColor=Color.FromArgb("#252830")};
        _search.TextChanged+=(_,_)=>RenderItems();
        var title=new Label{Text="Магазин 3rad",FontSize=25,FontAttributes=FontAttributes.Bold,TextColor=Colors.White,Margin=new Thickness(0,8,0,4)};
        var subtitle=new Label{Text="Каталоги приложений, игр и оформления.",FontSize=13,TextColor=Color.FromArgb("#a5a9b5")};
        var categories=new HorizontalStackLayout{Spacing=7};
        foreach(var item in new[]{("all","Все"),("apps","ПК"),("games","Игры"),("android","Android"),("themes","Темы")})
        {
            var button=new Button{Text=item.Item2,FontSize=12,Padding=new Thickness(12,8),CornerRadius=16,BackgroundColor=Color.FromArgb("#292e39"),TextColor=Colors.White};
            button.Clicked+=(_,_)=>{_category=item.Item1;RenderItems();};
            categories.Children.Add(button);
        }
        _items=new VerticalStackLayout{Spacing=10,Padding=new Thickness(0,8)};
        var note=new Label{Text="Сторонние APK-каталоги не проверяются 3rad. Предпочитайте Play/F-Droid/Aurora и проверяйте подпись приложения перед установкой.",TextColor=Color.FromArgb("#a5a9b5"),FontSize=12,LineHeight=1.35};
        Content=new ScrollView{Content=new VerticalStackLayout{Spacing=12,Padding=new Thickness(16,12,16,24),Children={title,subtitle,_search,categories,_items,note}}};
        RenderItems();
    }

    private void RenderItems()
    {
        _items.Children.Clear();
        var query=_search.Text?.Trim()??string.Empty;
        var found=_providers.Where(item=>(_category=="all"||item.Category==_category)&&(query.Length==0||(item.Name+" "+item.Description).Contains(query,StringComparison.OrdinalIgnoreCase))).ToArray();
        foreach(var provider in found)
        {
            var name=new Label{Text=provider.Name,FontSize=15,FontAttributes=FontAttributes.Bold,TextColor=Colors.White};
            var description=new Label{Text=provider.Description,FontSize=12,TextColor=Color.FromArgb("#a5a9b5")};
            var open=new Button{Text="Открыть",FontSize=12,Padding=new Thickness(16,7),CornerRadius=14,BackgroundColor=Color.FromArgb("#343b49"),TextColor=Colors.White,HorizontalOptions=LayoutOptions.End};
            open.Clicked+=(_,_)=>_openUrl(provider.Url(query));
            var card=new Border{Padding=new Thickness(14),Stroke=Color.FromArgb("#343a46"),StrokeThickness=1,StrokeShape=new Microsoft.Maui.Controls.Shapes.RoundRectangle{CornerRadius=16},BackgroundColor=Color.FromArgb("#1a1d24"),Content=new VerticalStackLayout{Spacing=8,Children={name,description,open}}};
            _items.Children.Add(card);
        }
        if(found.Length==0)_items.Children.Add(new Label{Text="Источники не найдены.",TextColor=Color.FromArgb("#a5a9b5")});
    }
}
