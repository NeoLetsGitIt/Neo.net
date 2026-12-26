using System.Reflection;
using System.Text.Json;
using Neo.Core.Theming;

namespace Neo.Maui;

/// <summary>
/// 앱 화면 테마. 앱 프로젝트의 appsettings.json(EmbeddedResource) 에서 서버와 같은 키로 고른다: "Neo": { "Theme": { "Name": "gallery" } }.
/// XAML 은 {StaticResource Primary} 처럼 이름만 쓴다: Primary · OnPrimary · Danger · OnDanger · Text · Muted · Border · Surface · Background · Success · Warning.
/// </summary>
public static class NeoMauiTheme
{
    /// <summary>App 생성자에서 InitializeComponent() 바로 뒤에 부른다 (화면이 만들어지기 전).</summary>
    public static Application UseNeoTheme(this Application app)
    {
        var theme = NeoThemeCatalog.BuiltIn.GetOrDefault(ReadThemeName(app.GetType().Assembly));
        app.UserAppTheme = theme.IsDark ? AppTheme.Dark : AppTheme.Light;   // 키보드 · 기본 컨트롤도 같은 밝기로

        var resources = app.Resources;
        Color Use(string key, string token) => (Color)(resources[key] = Color.FromArgb(theme.Colors[token]));
        var primary = Use("Primary", "primary");
        var onPrimary = Use("OnPrimary", "on-primary");
        var danger = Use("Danger", "danger");
        Use("OnDanger", "on-danger");
        var text = Use("Text", "text");
        var muted = Use("Muted", "muted");
        var border = Use("Border", "border");
        var surface = Use("Surface", "surface");
        var background = Use("Background", "background");
        Use("Success", "success");
        Use("Warning", "warning");

        resources.Add(StyleOf<Page>(derived: true, (VisualElement.BackgroundColorProperty, background)));
        resources.Add(StyleOf<Shell>(derived: true,
            (Shell.BackgroundColorProperty, surface), (Shell.ForegroundColorProperty, text), (Shell.TitleColorProperty, text)));
        resources.Add(StyleOf<Label>(derived: false, (Label.TextColorProperty, text)));
        resources.Add(StyleOf<Button>(derived: false,
            (VisualElement.BackgroundColorProperty, primary), (Button.TextColorProperty, onPrimary),
            (Button.CornerRadiusProperty, Math.Min(theme.Radius["button"], 24)), (Button.PaddingProperty, new Thickness(14, 10))));
        resources.Add(StyleOf<Entry>(derived: false, (Entry.FontSizeProperty, 16d), (Entry.TextColorProperty, text), (Entry.PlaceholderColorProperty, muted)));
        resources.Add(StyleOf<Editor>(derived: false, (Editor.TextColorProperty, text), (Editor.PlaceholderColorProperty, muted)));
        resources.Add(StyleOf<Picker>(derived: false, (Picker.TextColorProperty, text), (Picker.TitleColorProperty, muted)));
        resources.Add(StyleOf<SearchBar>(derived: false, (SearchBar.TextColorProperty, text), (SearchBar.PlaceholderColorProperty, muted)));
        resources.Add(StyleOf<Border>(derived: false,
            (Microsoft.Maui.Controls.Border.StrokeProperty, new SolidColorBrush(border)), (VisualElement.BackgroundColorProperty, surface)));
        resources["Error"] = StyleOf<Label>(derived: false, (Label.TextColorProperty, danger));
        return app;
    }

    private static Style StyleOf<T>(bool derived, params (BindableProperty Property, object Value)[] setters)
    {
        var style = new Style(typeof(T)) { ApplyToDerivedTypes = derived };
        foreach (var (property, value) in setters) style.Setters.Add(new Setter { Property = property, Value = value });
        return style;
    }

    private static string? ReadThemeName(Assembly assembly)
    {
        using var stream = assembly.GetManifestResourceStream("appsettings.json");
        if (stream is null) return null;
        using var document = JsonDocument.Parse(stream, new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        return document.RootElement.TryGetProperty("Neo", out var neo) && neo.TryGetProperty("Theme", out var theme) && theme.TryGetProperty("Name", out var name)
            ? name.GetString()
            : null;
    }
}
