using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

namespace NeoBoard;

/// <summary>색 · 테마 · 자주 쓰는 위젯. 웹 클라이언트와 같은 색을 쓴다.</summary>
public static class Ui
{
    public static readonly Color Felt = new("173f35");
    public static readonly Color FeltLight = new("23604f");
    public static readonly Color Paper = new("fbf6ea");
    public static readonly Color Ink = new("2b2a26");
    public static readonly Color Accent = new("c8553d");
    public static readonly Color Gold = new("f0b92f");
    public static readonly Color Soft = new("cfe0d8");

    private static readonly Color[] Seats = { new("d64545"), new("2f7ed8"), new("e0a100"), new("2e9e5b"), new("8e55c9"), new("e06b1f") };
    private static readonly Dictionary<string, Texture2D> Textures = new();

    public static Color Seat(int seat) => Seats[seat % Seats.Length];

    public static StyleBoxFlat Box(Color color, int radius = 18, int pad = 20, Color? border = null, int width = 0) => new()
    {
        BgColor = color,
        CornerRadiusTopLeft = radius,
        CornerRadiusTopRight = radius,
        CornerRadiusBottomLeft = radius,
        CornerRadiusBottomRight = radius,
        ContentMarginLeft = pad,
        ContentMarginRight = pad,
        ContentMarginTop = pad * 0.7f,
        ContentMarginBottom = pad * 0.7f,
        BorderColor = border ?? color,
        BorderWidthLeft = width,
        BorderWidthRight = width,
        BorderWidthTop = width,
        BorderWidthBottom = width,
    };

    public static Theme MakeTheme()
    {
        var theme = new Theme { DefaultFontSize = 28 };
        theme.SetColor("font_color", "Label", Paper);
        theme.SetStylebox("normal", "LineEdit", Box(Colors.White, 14, 20, new Color("b9b09a"), 2));
        theme.SetStylebox("focus", "LineEdit", Box(Colors.Transparent, 14, 20, Accent, 3));
        theme.SetColor("font_color", "LineEdit", Ink);
        theme.SetColor("caret_color", "LineEdit", Ink);
        theme.SetColor("font_placeholder_color", "LineEdit", new Color("8b8574"));
        theme.SetConstant("separation", "VBoxContainer", 16);
        theme.SetConstant("separation", "HBoxContainer", 14);
        return theme;
    }

    public static Label Text(string text, int size = 28, Color? color = null, bool center = false, bool wrap = true)
    {
        var label = new Label
        {
            Text = text,
            AutowrapMode = wrap ? TextServer.AutowrapMode.WordSmart : TextServer.AutowrapMode.Off,
            HorizontalAlignment = center ? HorizontalAlignment.Center : HorizontalAlignment.Left,
            SizeFlagsHorizontal = wrap ? Control.SizeFlags.ExpandFill : Control.SizeFlags.Fill,
            VerticalAlignment = VerticalAlignment.Center,
        };
        label.AddThemeFontSizeOverride("font_size", size);
        if (color is { } c) label.AddThemeColorOverride("font_color", c);
        return label;
    }

    public static Button Button(string text, Action pressed, bool plain = false, int size = 28)
    {
        var button = new Button { Text = text, FocusMode = Control.FocusModeEnum.None, CustomMinimumSize = new Vector2(0, 76) };
        Paint(button, plain ? FeltLight : Accent, Paper);
        button.AddThemeFontSizeOverride("font_size", size);
        button.Pressed += pressed;
        return button;
    }

    public static Button Button(string text, Func<Task> pressed, bool plain = false, int size = 28)
    {
        Button button = null!;
        button = Button(text, () => Run(async () =>
        {
            button.Disabled = true; // 두 번 누르기 방지
            try
            {
                await pressed();
            }
            finally
            {
                if (GodotObject.IsInstanceValid(button)) button.Disabled = false;
            }
        }), plain, size);
        return button;
    }

    public static void Paint(Button button, Color color, Color text)
    {
        button.AddThemeStyleboxOverride("normal", Box(color));
        button.AddThemeStyleboxOverride("hover", Box(color.Lightened(0.08f)));
        button.AddThemeStyleboxOverride("pressed", Box(color.Darkened(0.2f)));
        button.AddThemeStyleboxOverride("disabled", Box(new Color(color.Lerp(new Color("7d8a83"), 0.7f), 0.6f)));
        foreach (var name in new[] { "font_color", "font_hover_color", "font_pressed_color" }) button.AddThemeColorOverride(name, text);
        button.AddThemeColorOverride("font_disabled_color", new Color(text, 0.55f));
    }

    public static LineEdit Input(string placeholder, string text = "", int max = 0) => new()
    {
        PlaceholderText = placeholder,
        Text = text,
        MaxLength = max,
        CustomMinimumSize = new Vector2(0, 80),
        SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
    };

    public static T Add<T>(this Node parent, T child) where T : Node
    {
        parent.AddChild(child);
        return child;
    }

    public static void Clear(this Node parent)
    {
        foreach (var child in parent.GetChildren())
        {
            parent.RemoveChild(child);
            child.QueueFree();
        }
    }

    public static Label Rules(string gameId) => Text("• " + string.Join("\n• ", gameId == "plane-spin"
        ? new[]
        {
            "비행기가 원을 돕니다. 내 채 앞에 왔을 때 화면을 눌러 튕기세요.",
            "정확히 가운데서 칠수록 높이 멀리 날아가 다른 사람들을 건너뜁니다.",
            "못 튕기면 비행기가 내 코인을 하나 떨어뜨립니다. 헛치면 잠깐 채를 쓸 수 없습니다.",
            "코인 3개를 모두 잃으면 탈락, 마지막까지 남으면 이깁니다.",
        }
        : new[]
        {
            "차례가 되면 내 더미에서 한 장을 뒤집습니다. 5초가 지나면 자동으로 뒤집힙니다.",
            "펼쳐진 맨 위 카드들에서 어느 과일이든 정확히 5개가 되면 종을 치세요.",
            "맞으면 펼쳐진 카드를 모두 가져오고, 틀리면 다른 사람에게 한 장씩 줍니다.",
            "뒤집을 카드가 없으면 탈락합니다. 셋 이상으로 시작했다면 둘만 남은 뒤의 첫 정답 종으로 끝나고, 카드가 많은 사람이 이깁니다.",
        }), 25, Ink);

    /// <summary>SVG 글 → 그림. 같은 것은 한 번만 만든다.</summary>
    public static Texture2D Svg(string viewBox, string body, float scale)
    {
        if (Textures.TryGetValue(body, out var made)) return made;
        var size = viewBox.Split(' ');
        var image = new Image();
        image.LoadSvgFromString($"<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"{viewBox}\" width=\"{size[2]}\" height=\"{size[3]}\">{body}</svg>", scale);
        return Textures[body] = ImageTexture.CreateFromImage(image);
    }

    public static Texture2D GameIcon(string id) => Svg("0 0 72 72", id == "plane-spin"
        ? "<rect width='72' height='72' rx='14' fill='#d5ecf7'/><circle cx='36' cy='38' r='22' fill='none' stroke='#8bb9cf' stroke-width='3' stroke-dasharray='5 5'/><g transform='rotate(-18 40 20)'><rect x='22' y='15' width='34' height='11' rx='5.5' fill='#d64545'/><rect x='35' y='6' width='9' height='29' rx='4' fill='#f08a5d'/><rect x='20' y='11' width='6' height='17' rx='3' fill='#f08a5d'/></g>"
        : "<rect width='72' height='72' rx='14' fill='#fde3cf'/><path d='M16 48 a20 20 0 0 1 40 0 z' fill='#e8b73a'/><rect x='11' y='48' width='50' height='7' rx='3.5' fill='#7a5a18'/><circle cx='36' cy='25' r='5' fill='#7a5a18'/><path d='M54 18 l7 -5 M58 27 l8 -1' stroke='#d64545' stroke-width='3'/>", 3);

    public static TextureRect Picture(Texture2D texture, float width, float height) => new()
    {
        Texture = texture,
        CustomMinimumSize = new Vector2(width, height),
        ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize,
        StretchMode = TextureRect.StretchModeEnum.KeepAspectCentered,
        MouseFilter = Control.MouseFilterEnum.Ignore,
    };

    /// <summary>기다리지 않는 비동기 동작: 예외를 삼키지 않고 알린다.</summary>
    public static async void Run(Func<Task> action)
    {
        try
        {
            await action();
        }
        catch (Exception e)
        {
            GD.PushError(e.ToString());
        }
    }
}
