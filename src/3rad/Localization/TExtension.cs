using System.Windows.Markup;

namespace ThreeRad;

/// <summary>XAML markup: <c>Content="{local:T ui.back}"</c> shows the translated string for the key.</summary>
[MarkupExtensionReturnType(typeof(string))]
internal sealed class TExtension : MarkupExtension
{
    private readonly string _key;

    public TExtension(string key) => _key = key;

    public override object ProvideValue(IServiceProvider serviceProvider) => Loc.T(_key);
}
