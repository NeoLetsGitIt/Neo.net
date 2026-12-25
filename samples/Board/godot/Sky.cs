using System;
using System.Collections.Generic;
using Godot;

namespace NeoBoard;

/// <summary>화면 뒤의 하늘: 로비는 구름과 언덕, 게임 안에서는 그 게임 색과 흐르는 물방울무늬.</summary>
public partial class Sky : Control
{
    private readonly GradientTexture2D _gradient = new() { Gradient = new Gradient(), FillFrom = Vector2.Zero, FillTo = Vector2.Down, Width = 8, Height = 256 };
    private string? _game;
    private double _time;

    public override void _Ready()
    {
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        Paint(null);
    }

    public void Paint(string? game)
    {
        _game = game;
        var (top, bottom) = GameArt.Backdrop(game ?? "lobby");
        _gradient.Gradient.SetColor(0, top);
        _gradient.Gradient.SetColor(1, bottom);
    }

    public override void _Process(double delta)
    {
        _time += delta;
        QueueRedraw();
    }

    public override void _Draw()
    {
        DrawTextureRect(_gradient, new Rect2(Vector2.Zero, Size), false);
        if (_game is not null)
        {
            const float step = 96;
            var shift = (float)(_time * 11 % step);
            for (var x = -step + shift; x < Size.X + step; x += step)
            {
                for (var y = -step + shift; y < Size.Y + step; y += step)
                {
                    DrawCircle(new Vector2(x, y), 14, new Color(Colors.White, 0.2f));
                    DrawCircle(new Vector2(x + step / 2, y + step / 2), 8, new Color(Colors.White, 0.15f));
                }
            }

            return;
        }

        foreach (var (y, width, speed, start) in new[] { (0.06f, 260f, 9f, 0f), (0.3f, 340f, 6f, 500f), (0.55f, 210f, 12f, 250f) })
        {
            var x = (float)((start + _time * speed) % (Size.X + width)) - width;
            DrawTextureRect(GameArt.Get("cloud"), new Rect2(x, Size.Y * y, width, width / 2), false);
        }

        var wide = Math.Max(Size.X, 1000);
        DrawTextureRect(GameArt.Get("hills", pixels: 1600), new Rect2((Size.X - wide) / 2, Size.Y - wide / 4, wide, wide / 4), false);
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
