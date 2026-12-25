using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

namespace NeoBoard;

/// <summary>색 · 테마 · 자주 쓰는 위젯. 웹 클라이언트와 같은 색을 쓴다.</summary>
public static class Ui
{
    public static readonly Color Paper = new("fffaf3");
    public static readonly Color Lilac = new("f3e9fb");
    public static readonly Color Sun = new("fff1c2");
    public static readonly Color Ink = new("4a3350");
    public static readonly Color Soft = new("7d6486");
    public static readonly Color Edge = new("d5c0e0");
    public static readonly Color Gold = new("ffb92e");
    public static readonly Color Accent = new("f2486b");
    public static readonly Color Go = new("33ad60");
    public static readonly Color Good = new("1f8a4c");
    public static readonly Color Bad = new("c4254a");

    private static readonly Color[] Seats =
    {
        new("f2495c"), new("3d87f0"), new("f0a000"), new("2fa862"), new("9a62e6"), new("f57a28"), new("1ea3a8"), new("e34f91"), new("8a9a26"), new("6f7a96"),
    };

    private static readonly string[] Animals = { "cat", "penguin", "chick", "frog", "rabbit", "fox", "koala", "pig", "bear", "panda" };

    /// <summary>어느 단추든 눌렀을 때 (효과음).</summary>
    public static event Action? Clicked;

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

    /// <summary>두툼해 보이게 아래쪽에 단단한 면을 붙인다.</summary>
    public static StyleBoxFlat Lift(StyleBoxFlat box, Color edge, int height = 6)
    {
        box.ShadowColor = edge;
        box.ShadowSize = 1;
        box.ShadowOffset = new Vector2(0, height);
        box.CornerDetail = 10;
        return box;
    }

    /// <summary>종이 판: 흰 테두리와 아래쪽 면.</summary>
    public static StyleBoxFlat Sheet(int radius = 30, int pad = 18) => Lift(Box(Paper, radius, pad, Colors.White, 5), Edge, 8);

    /// <summary>둥근 글꼴 주아 (OFL, fonts/OFL-Jua.txt). 없는 글자는 기본 글꼴로.</summary>
    public static readonly Font Font = LoadFont();

    private static Font LoadFont()
    {
        var latin = GD.Load<FontFile>("res://fonts/Jua-latin.woff2");
        latin.Fallbacks = new Godot.Collections.Array<Font> { GD.Load<FontFile>("res://fonts/Jua-korean.woff2"), ThemeDB.FallbackFont };
        return latin;
    }

    public static Theme MakeTheme()
    {
        var theme = new Theme { DefaultFontSize = 28, DefaultFont = Font };
        theme.SetColor("font_color", "Label", Ink);
        theme.SetStylebox("normal", "LineEdit", Box(Colors.White, 20, 20, new Color("ecdff0"), 3));
        theme.SetStylebox("focus", "LineEdit", Box(Colors.Transparent, 20, 20, Accent, 4));
        theme.SetColor("font_color", "LineEdit", Ink);
        theme.SetColor("caret_color", "LineEdit", Ink);
        theme.SetColor("font_placeholder_color", "LineEdit", new Color("9d88a5"));
        theme.SetStylebox("scroll", "VScrollBar", Box(new Color(Colors.White, 0.35f), 5, 5));
        foreach (var name in new[] { "grabber", "grabber_highlight", "grabber_pressed" }) theme.SetStylebox(name, "VScrollBar", Box(new Color(Edge.Darkened(0.12f), 0.9f), 5, 5));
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
        Paint(button, plain ? Colors.White : Go, plain ? Ink : Colors.White);
        button.AddThemeFontSizeOverride("font_size", size);
        button.Pressed += () => Clicked?.Invoke();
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
        Style(button, color, 22, 20);
        foreach (var name in new[] { "font_color", "font_hover_color", "font_pressed_color" }) button.AddThemeColorOverride(name, text);
        button.AddThemeColorOverride("font_disabled_color", new Color("8d7a95"));
    }

    /// <summary>두툼한 단추 모양: 누르면 내려앉는다.</summary>
    public static void Style(Button button, Color color, int radius, int pad, Color? border = null, int width = 0, bool gray = true)
    {
        // 흰 단추는 색이 어두워지는 대신 연보라 면을 붙인다
        var face = border ?? color;
        var edge = face.Luminance > 0.8f ? Edge : face.Darkened(0.3f);
        button.AddThemeStyleboxOverride("normal", Lift(Box(color, radius, pad, border, width), edge));
        button.AddThemeStyleboxOverride("hover", Lift(Box(color.Lightened(0.08f), radius, pad, border, width), edge));
        button.AddThemeStyleboxOverride("disabled", gray ? Lift(Box(new Color("e6dcea"), radius, pad), new Color("cfc0d6")) : Lift(Box(color, radius, pad, border, width), edge));
        var pressed = Box(color.Darkened(0.06f), radius, pad, border, width);
        (pressed.ExpandMarginTop, pressed.ExpandMarginBottom) = (-5, 5);
        button.AddThemeStyleboxOverride("pressed", pressed);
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

    public static Label Rules(string gameId) => Text("• " + string.Join("\n• ", GameArt.Rules[gameId]), 25, Ink);

    public static Texture2D GameIcon(string id) => GameArt.Get("icon-" + id);

    /// <summary>자리마다 정해진 동물 얼굴. 기분: idle · happy · sad · sleep.</summary>
    public static Texture2D Animal(int seat, string mood = "idle") => GameArt.Get($"{Animals[seat % Animals.Length]}-{mood}");

    public static PanelContainer Avatar(int seat, string mood = "idle", int size = 52)
    {
        var frame = new PanelContainer { CustomMinimumSize = new Vector2(size, size), SizeFlagsVertical = Control.SizeFlags.ShrinkCenter, MouseFilter = Control.MouseFilterEnum.Ignore };
        frame.AddThemeStyleboxOverride("panel", Box(Seat(seat).Lerp(Colors.White, 0.7f), size / 2, 3, Seat(seat), 4));
        frame.AddChild(Picture(Animal(seat, mood), 0, 0));
        return frame;
    }

    public static TextureRect Picture(Texture2D texture, float width, float height) => new()
    {
        Texture = texture,
        TextureFilter = CanvasItem.TextureFilterEnum.LinearWithMipmaps, // 그림에만: 화면 전체에 쓰면 느리다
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
