using System;
using System.Collections.Generic;
using Godot;

namespace NeoBoard;

/// <summary>화면 뒤의 하늘: 로비는 구름과 언덕, 게임 안에서는 그 게임 색과 물방울무늬.</summary>
public partial class Sky : Control
{
    private const float Round = 40; // 종이 판의 둥근 모서리
    private Color _top;
    private Color _bottom;
    private Rect2 _covered;
    private string? _game;
    private double _time;
    private double _drawn;

    /// <summary>이 판에 가려지는 곳은 그리지 않는다 (느린 폰을 위해).</summary>
    public Control? Cover { get; set; }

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
        Cover = null;
        (_top, _bottom) = GameArt.Backdrop(game ?? "lobby");
        QueueRedraw();
    }

    public override void _Process(double delta)
    {
        var covered = Cover is { } sheet && IsInstanceValid(sheet) && sheet.IsInsideTree() ? sheet.GetGlobalRect().Grow(-Round) : default;
        if (covered != _covered)
        {
            _covered = covered;
            QueueRedraw();
        }

        // 구름은 아주 느리니 초당 열두 번이면 된다. 게임 안의 배경은 멈춰 있어 판이 바뀔 때만 그린다
        _time += delta;
        if (_game is not null || _time - _drawn < 0.08) return;
        _drawn = _time;
        QueueRedraw();
    }

    public override void _Draw()
    {
        if (_covered.HasArea())
        {
            var (from, to) = (_covered.Position, _covered.End);
            Strip(new Rect2(0, 0, Size.X, from.Y));
            Strip(new Rect2(0, from.Y, from.X, to.Y - from.Y));
            Strip(new Rect2(to.X, from.Y, Size.X - to.X, to.Y - from.Y));
            Strip(new Rect2(0, to.Y, Size.X, Size.Y - to.Y));
        }
        else Strip(new Rect2(Vector2.Zero, Size));
        if (_game is not null) return;

        foreach (var (y, width, speed, start) in new[] { (0.06f, 260f, 9f, 0f), (0.3f, 340f, 6f, 500f), (0.55f, 210f, 12f, 250f) })
        {
            var x = (float)((start + _time * speed) % (Size.X + width)) - width;
            DrawTextureRect(GameArt.Get("cloud"), new Rect2(x, Size.Y * y, width, width / 2), false);
        }

        var wide = Math.Max(Size.X, 1000);
        DrawTextureRect(GameArt.Get("hills", pixels: 1024), new Rect2((Size.X - wide) / 2, Size.Y - wide / 4, wide, wide / 4), false);
    }

    private void Strip(Rect2 area)
    {
        if (!area.HasArea()) return;
        var (top, bottom) = (_top.Lerp(_bottom, area.Position.Y / Size.Y), _top.Lerp(_bottom, area.End.Y / Size.Y));
        DrawPolygon(new[] { area.Position, new Vector2(area.End.X, area.Position.Y), area.End, new Vector2(area.Position.X, area.End.Y) }, new[] { top, top, bottom, bottom });
        if (_game is not null) DrawTextureRectRegion(GameArt.Get("dots", pixels: 128), area, area);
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
