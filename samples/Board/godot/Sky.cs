using System;
using System.Collections.Generic;
using Godot;

namespace NeoBoard;

/// <summary>화면 뒤의 하늘: 로비는 구름과 언덕, 게임 안에서는 그 게임 색과 물방울무늬.</summary>
public partial class Sky : Control
{
    private readonly Vector2[] _corners = new Vector2[4];
    private readonly Color[] _colors = new Color[4];
    private string? _game;
    private double _time;
    private double _drawn;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        TextureRepeat = TextureRepeatEnum.Enabled;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Paint(null);
    }

    public void Paint(string? game)
    {
        _game = game;
        var (top, bottom) = GameArt.Backdrop(game ?? "lobby");
        (_colors[0], _colors[1], _colors[2], _colors[3]) = (top, top, bottom, bottom);
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        // 구름은 아주 느리니 초당 열두 번이면 된다. 게임 안의 배경은 멈춰 있어 판이 바뀔 때만 그린다
        _time += delta;
        if (_game is not null || _time - _drawn < 0.08) return;
        _drawn = _time;
        QueueRedraw();
    }

    public override void _Draw()
    {
        (_corners[1], _corners[2], _corners[3]) = (new Vector2(Size.X, 0), Size, new Vector2(0, Size.Y));
        DrawPolygon(_corners, _colors);
        if (_game is not null)
        {
            DrawTextureRect(GameArt.Get("dots", pixels: 128), new Rect2(Vector2.Zero, Size), true);
            return;
        }

        foreach (var (y, width, speed, start) in new[] { (0.06f, 260f, 9f, 0f), (0.3f, 340f, 6f, 500f), (0.55f, 210f, 12f, 250f) })
        {
            var x = (float)((start + _time * speed) % (Size.X + width)) - width;
            DrawTextureRect(GameArt.Get("cloud"), new Rect2(x, Size.Y * y, width, width / 2), false);
        }

        var wide = Math.Max(Size.X, 1000);
        DrawTextureRect(GameArt.Get("hills", pixels: 1024), new Rect2((Size.X - wide) / 2, Size.Y - wide / 4, wide, wide / 4), false);
    }
}

/// <summary>이겼을 때 떨어지는 색종이.</summary>
public partial class Confetti : Control
{
    private static readonly Color[] Papers = { new("ff5d7d"), new("ffc02e"), new("46bf72"), new("4a94f7"), new("b58cf2") };
    private readonly List<(float X, float Delay, float Speed, float Spin)> _pieces = new();
    private double _time;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        for (var i = 0; i < 70; i++) _pieces.Add((Random.Shared.NextSingle(), Random.Shared.NextSingle() * 1.6f, 0.35f + Random.Shared.NextSingle() * 0.3f, 3 + Random.Shared.NextSingle() * 6));
    }

    public override void _Process(double delta)
    {
        _time += delta;
        if (_time > 6) QueueFree();
        QueueRedraw();
    }

    public override void _Draw()
    {
        for (var i = 0; i < _pieces.Count; i++)
        {
            var (x, delay, speed, spin) = _pieces[i];
            var t = (float)_time - delay;
            if (t < 0) continue;
            var at = new Vector2(x * Size.X + MathF.Sin(t * 3 + i) * 26, t * speed * Size.Y - 30);
            DrawSetTransform(at, t * spin, new Vector2(1, MathF.Cos(t * spin * 1.3f)));
            DrawRect(new Rect2(-9, -13, 18, 26), Papers[i % Papers.Length]);
        }
    }
}
