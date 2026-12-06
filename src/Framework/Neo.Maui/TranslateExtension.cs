using Neo.Core.Localization;

namespace Neo.Maui;

/// <summary>
/// XAML 다국어 문구: Text="{neo:T neo.login.submit}". 기기 언어(CurrentUICulture)의 NeoText 카탈로그를 쓴다.
/// </summary>
[ContentProperty(nameof(Key))]
[AcceptEmptyServiceProvider]
public sealed class T : IMarkupExtension<string>
{
    public string Key { get; set; } = string.Empty;

    public string ProvideValue(IServiceProvider serviceProvider) => NeoText.Get(Key);

    object IMarkupExtension.ProvideValue(IServiceProvider serviceProvider) => ProvideValue(serviceProvider);
}
