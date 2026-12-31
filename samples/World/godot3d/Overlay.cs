using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Neo.Client.World;

namespace NeoWander;

/// <summary>3D 위에 겹쳐 그리는 글자: 이름표 · HP 바 · 퀘스트 표시 · 피해 숫자 · 말풍선 · 출구 이름. 카메라로 자리를 옮겨 온다.</summary>
public partial class Overlay : Control
{
    private sealed class Floating
    {
        public required string Text;
        public required Vector3 At;
        public required Color Color;
        public required int Size;
        public float Age;
        public float Drift;
    }

    private const float FloatSeconds = 1.1f;

    private readonly Main _main;
    private readonly List<Floating> _floats = [];
    private readonly Dictionary<string, (string Text, double Until)> _bubbles = new();
    private double _time;

    public Overlay(Main main)
    {
        _main = main;
        MouseFilter = MouseFilterEnum.Ignore;
        SetAnchorsPreset(LayoutPreset.FullRect);
    }

    /// <summary>떠 있는 숫자의 수 (검증용).</summary>
    public int FloatCount => _floats.Count;

    public void Float(string text, Vector3 at, Color color, int size = 22)
        => _floats.Add(new Floating { Text = text, At = at, Color = color, Size = size, Drift = (GD.Randf() - 0.5f) * 50 });

    public void Bubble(string name, string text) => _bubbles[name] = (text.Length > 40 ? text[..40] + "…" : text, _time + 5);

    public override void _Process(double delta)
    {
        _time += delta;
        foreach (var f in _floats) f.Age += (float)delta;
        _floats.RemoveAll(f => f.Age > FloatSeconds);
        QueueRedraw();
    }

    public override void _Draw()
    {
        var c = _main.Connection;
        if (c?.Zone is null || _main.Map is null) return;

        foreach (var exit in WanderMaps.LandOf(_main.Map).Exits) Text(new Vector3(exit.Area.CenterX, 2.6f, exit.Area.CenterZ), $"▶ {exit.Label}", exit.TargetMapId == 3 ? new Color("dcaaff") : new Color("a8dcff"), 17);

        foreach (var (npc, actor) in _main.Stage.Npcs)
        {
            var top = actor.Position + Vector3.Up * actor.Height;
            Text(top, npc.Name, Npcs.ColorOf(npc.Role), 15);
            if (npc.Role == NpcRole.Quest && Npcs.QuestMark(c, npc.Id) is { Length: > 0 } mark) Text(top, mark, new Color("ffd94a"), 34, -20);
        }

        foreach (var (id, actor) in _main.Stage.Actors)
        {
            var self = id == c.EntityId;
            if (!c.Entities.TryGet(id, out var e) && !self) continue;
            var kind = self ? WorldEntityKinds.Player : e.Kind;
            if (kind == WorldEntityKinds.Gold || (kind == WorldEntityKinds.Monster && actor.IsDead)) continue;
            var top = actor.Position + Vector3.Up * actor.Height;
            var name = self ? _main.SelfName : e.Name;
            var focused = id == c.Combat.TargetId || id == _main.Controls.HoverId;
            if (kind == WorldEntityKinds.Monster)
            {
                if (focused) Text(top, name.Length > 0 ? name : Texts.Get("common.monster"), new Color("ffb0a0"), 15, -9);
                if (focused || e.HpPct < 100) Bar(top, e.HpPct / 100f, new Color("d23a2e"));
            }
            else if (kind == WorldEntityKinds.Player)
            {
                var party = !self && Npcs.IsPartyMember(c, e);
                Text(top, self || e.Level == 0 ? name : $"{name}  Lv {e.Level}", self ? new Color("fff2cc") : party ? new Color("8dffb0") : new Color("b8d4ff"), 15, -9);
                var hp = self ? c.Combat.Hp / (float)Math.Max(1, c.Combat.MaxHp) : e.HpPct / 100f;
                if (hp < 1 || focused) Bar(top, hp, new Color("4cc05a"));
                if (_bubbles.TryGetValue(name, out var bubble) && bubble.Until > _time) DrawBubble(top, bubble.Text);
            }
        }

        foreach (var f in _floats)
        {
            var t = f.Age / FloatSeconds;
            var color = new Color(f.Color, 1 - Mathf.Max(0, t - 0.5f) * 2);
            var size = (int)(f.Size * (1 + 0.6f * Mathf.Max(0, 0.15f - f.Age) / 0.15f));
            Text(f.At, f.Text, color, size, -70 * (1 - (1 - t) * (1 - t)), f.Drift * t);
        }
    }

    private bool At(Vector3 world, out Vector2 screen)
    {
        screen = default;
        var camera = _main.Camera;
        if (camera.IsPositionBehind(world)) return false;
        screen = camera.UnprojectPosition(world);
        return new Rect2(-100, -100, Size.X + 200, Size.Y + 200).HasPoint(screen);
    }

    private void Text(Vector3 world, string text, Color color, int size, float dy = 0, float dx = 0)
    {
        if (text.Length == 0 || !At(world, out var at)) return;
        var font = GetThemeDefaultFont();
        var width = font.GetStringSize(text, fontSize: size).X;
        var pos = new Vector2(Mathf.Round(at.X - width / 2 + dx), Mathf.Round(at.Y + dy));
        DrawStringOutline(font, pos, text, fontSize: size, size: 4, modulate: new Color(0, 0, 0, color.A * 0.8f));
        DrawString(font, pos, text, fontSize: size, modulate: color);
    }

    private void Bar(Vector3 world, float part, Color color)
    {
        if (!At(world, out var at)) return;
        var box = new Rect2(Mathf.Round(at.X - 30), Mathf.Round(at.Y - 5), 60, 7);
        DrawRect(box.Grow(1), new Color(0, 0, 0, 0.85f));
        DrawRect(new Rect2(box.Position, new Vector2(box.Size.X * Mathf.Clamp(part, 0, 1), box.Size.Y)), color);
    }

    private void DrawBubble(Vector3 world, string text)
    {
        if (!At(world, out var at)) return;
        var font = GetThemeDefaultFont();
        var width = font.GetStringSize(text, fontSize: 15).X;
        var box = new Rect2(at.X - width / 2 - 10, at.Y - 62, width + 20, 28);
        DrawStyleBox(WanderTheme.Box(new Color(0.06f, 0.05f, 0.05f, 0.88f), new Color("8a6a3c"), 1, 6), box);
        DrawString(font, box.Position + new Vector2(10, 19), text, fontSize: 15, modulate: new Color("f4ecd8"));
    }
}

/// <summary>어두운 바탕 · 놋쇠 테두리 — 화면 전체의 모양.</summary>
public static class WanderTheme
{
    public static readonly Color Gold = new("e8c987");

    public static StyleBoxFlat Box(Color fill, Color border, int width = 1, int radius = 3, int margin = 0)
    {
        var box = new StyleBoxFlat { BgColor = fill, BorderColor = border };
        box.SetBorderWidthAll(width);
        box.SetCornerRadiusAll(radius);
        if (margin > 0) box.SetContentMarginAll(margin);
        return box;
    }

    public static Theme Create()
    {
        var theme = new Theme { DefaultFontSize = 14 };
        Color text = new("e6dcc8"), edge = new("5c4930"), dark = new(0.055f, 0.047f, 0.043f, 0.95f);
        theme.SetStylebox("panel", "PanelContainer", Box(new Color(0.085f, 0.07f, 0.06f, 0.94f), new Color("8a6a3c"), 2, 5, 12));
        foreach (var type in new[] { "Button", "OptionButton" })
        {
            theme.SetStylebox("normal", type, Box(new Color("2b211a"), edge, 1, 3, 6));
            theme.SetStylebox("hover", type, Box(new Color("40301f"), new Color("b58d4e"), 1, 3, 6));
            theme.SetStylebox("pressed", type, Box(new Color("1a130e"), new Color("b58d4e"), 1, 3, 6));
            theme.SetStylebox("disabled", type, Box(new Color("1a1613"), new Color("33291d"), 1, 3, 6));
            theme.SetColor("font_color", type, text);
        }

        foreach (var type in new[] { "LineEdit", "ItemList" })
        {
            var state = type == "ItemList" ? "panel" : "normal";
            theme.SetStylebox(state, type, Box(dark, edge, 1, 3, 6));
            theme.SetStylebox("focus", type, Box(Colors.Transparent, new Color("b58d4e"), 1, 3, 6));
            theme.SetColor("font_color", type, text);
        }

        foreach (var state in new[] { "selected", "selected_focus", "hovered_selected", "hovered_selected_focus" }) theme.SetStylebox(state, "ItemList", Box(new Color("5a4222"), new Color("b58d4e")));
        theme.SetConstant("line_separation", "ItemList", 4);
        theme.SetColor("font_color", "Label", text);
        theme.SetColor("font_color", "CheckBox", text);
        theme.SetColor("default_color", "RichTextLabel", text);
        theme.SetStylebox("panel", "TooltipPanel", Box(new Color(0.05f, 0.04f, 0.04f, 0.96f), new Color("8a6a3c"), 1, 3, 8));
        return theme;
    }
}
