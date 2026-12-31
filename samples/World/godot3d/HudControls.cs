using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Neo.Client.World;

namespace NeoWander;

/// <summary>둥근 HP 구슬 — 채운 만큼 액체가 차오른다.</summary>
public partial class Orb : Control
{
    private readonly ShaderMaterial _material;
    private float _shown = 1;

    public Orb(Color color)
    {
        CustomMinimumSize = new Vector2(132, 132);
        MouseFilter = MouseFilterEnum.Ignore;
        _material = new ShaderMaterial
        {
            Shader = new Shader
            {
                Code = """
                    shader_type canvas_item;
                    uniform float fill = 1.0;
                    uniform vec3 tint : source_color;
                    void fragment() {
                        vec2 p = UV * 2.0 - 1.0;
                        float r = length(p);
                        float level = 1.0 - fill * 2.0 + sin(p.x * 5.0 + TIME * 2.0) * 0.025;
                        vec3 empty = vec3(0.05, 0.035, 0.04);
                        vec3 liquid = tint * (0.45 + 0.55 * (1.0 - r)) + tint * 0.5 * smoothstep(0.05, 0.0, abs(p.y - level));
                        vec3 c = p.y * 0.9 > level ? liquid : empty;
                        c += vec3(0.5) * smoothstep(0.35, 0.0, length(p - vec2(-0.35, -0.45)));
                        float rim = smoothstep(0.86, 0.9, r);
                        c = mix(c, mix(vec3(0.55, 0.42, 0.24), vec3(0.2, 0.14, 0.08), p.y * 0.5 + 0.5), rim);
                        COLOR = vec4(c, 1.0 - smoothstep(0.98, 1.0, r));
                    }
                    """,
            },
        };
        _material.SetShaderParameter("tint", color);
        var rect = new ColorRect { Material = _material, MouseFilter = MouseFilterEnum.Ignore };
        rect.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(rect);
        Text = new Label { HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, MouseFilter = MouseFilterEnum.Ignore };
        Text.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(Text);
    }

    public Label Text { get; }

    public float Value { get; set; } = 1;

    public override void _Process(double delta)
    {
        _shown = Mathf.Lerp(_shown, Value, 1 - Mathf.Exp(-8 * (float)delta));
        _material.SetShaderParameter("fill", _shown);
    }
}

/// <summary>스킬 칸: 그림 · 단축키 · 남은 쿨다운. 누르면 쓴다.</summary>
public partial class SkillSlot : Control
{
    private readonly WanderSkill _skill;
    private double _left;
    private double _total = 1;
    private bool _off;

    public SkillSlot(WanderSkill skill)
    {
        _skill = skill;
        CustomMinimumSize = new Vector2(58, 58);
        TooltipText = Texts.Get("hud.skill_tip", skill.Label, skill.Id);
    }

    public event Action? Pressed;

    public void Update(TimeSpan left, bool disabled)
    {
        var seconds = left.TotalSeconds;
        if (seconds > _left + 0.05) _total = seconds;
        (_left, _off) = (seconds, disabled);
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent @event)
    {
        if (@event is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left }) Pressed?.Invoke();
    }

    public override void _Draw()
    {
        var box = new Rect2(Vector2.Zero, Size);
        DrawRect(box, new Color("15110e"));
        var ink = _off ? new Color("6a5a4a") : _skill.Id == WanderSkills.Smash.Id ? new Color("ff9a3c") : new Color("d8d4c8");
        var (w, h) = (Size.X, Size.Y);
        // 검
        DrawColoredPolygon([new(w * 0.72f, h * 0.14f), new(w * 0.86f, h * 0.28f), new(w * 0.42f, h * 0.7f), new(w * 0.3f, h * 0.58f)], ink);
        DrawLine(new Vector2(w * 0.24f, h * 0.52f), new Vector2(w * 0.48f, h * 0.76f), ink, 4);
        DrawLine(new Vector2(w * 0.35f, h * 0.65f), new Vector2(w * 0.18f, h * 0.82f), ink, 5);
        if (_skill.Id == WanderSkills.Smash.Id)
        {
            foreach (var angle in new[] { 0.2f, 0.75f, 1.3f }) DrawLine(new Vector2(w * 0.6f, h * 0.6f), new Vector2(w * 0.6f, h * 0.6f) + Vector2.FromAngle(angle) * w * 0.3f, ink, 2.5f);
        }

        if (_left > 0)
        {
            // 시계 방향으로 걷히는 그늘
            var center = Size / 2;
            var part = (float)Math.Clamp(_left / _total, 0, 1);
            var points = new List<Vector2> { center };
            for (var i = 0; i <= 24; i++)
            {
                var direction = Vector2.FromAngle(-Mathf.Pi / 2 + Mathf.Tau * (1 - part + part * i / 24f));
                points.Add(center + direction * (w / 2) / Mathf.Max(Mathf.Abs(direction.X), Mathf.Abs(direction.Y)));
            }

            if (part > 0.01f) DrawColoredPolygon(points.ToArray(), new Color(0, 0, 0, 0.72f));
            DrawString(ThemeDB.FallbackFont, new Vector2(0, h / 2 + 7), $"{_left:0.0}", HorizontalAlignment.Center, w, 18, Colors.White);
        }

        DrawRect(box, new Color("8a6a3c"), filled: false, width: 2);
        DrawString(ThemeDB.FallbackFont, new Vector2(5, 15), _skill.Id.ToString(), fontSize: 13, modulate: new Color("e8d5a8"));
    }
}

/// <summary>가방의 칸 하나.</summary>
public partial class BagSlot : Control
{
    public int ItemId { get; private set; }

    private uint _count;
    private bool _worn;
    private bool _selected;

    public BagSlot() => CustomMinimumSize = new Vector2(56, 56);

    public event Action<int>? Picked;

    public event Action<int>? Used;

    public void Set(int itemId, uint count, bool worn, bool selected)
    {
        (ItemId, _count, _worn, _selected) = (itemId, count, worn, selected);
        TooltipText = itemId == 0 ? "" : $"{WanderItems.Name(itemId)} ×{count}{(worn ? Texts.Get("hud.worn_tip") : "")}{(IsGear(itemId) ? Texts.Get("hud.equip_tip") : "")}";
        QueueRedraw();
    }

    public static bool IsGear(int itemId) => itemId is > 1000 and < 2000;

    public override void _GuiInput(InputEvent @event)
    {
        if (ItemId == 0 || @event is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click) return;
        if (click.DoubleClick) Used?.Invoke(ItemId);
        else Picked?.Invoke(ItemId);
    }

    public override void _Draw()
    {
        var (w, h) = (Size.X, Size.Y);
        DrawRect(new Rect2(Vector2.Zero, Size), _worn ? new Color("2c2413") : new Color("14110f"));
        switch (ItemId)
        {
            case 0:
                break;
            case WanderItems.WoodenSword:
                DrawLine(new Vector2(w * 0.3f, h * 0.72f), new Vector2(w * 0.78f, h * 0.2f), new Color("b98a56"), 6);
                DrawLine(new Vector2(w * 0.26f, h * 0.54f), new Vector2(w * 0.5f, h * 0.76f), new Color("7a5633"), 4);
                break;
            case WanderItems.LeatherArmor:
                DrawColoredPolygon([new(w * 0.2f, h * 0.25f), new(w * 0.38f, h * 0.2f), new(w * 0.5f, h * 0.3f), new(w * 0.62f, h * 0.2f), new(w * 0.8f, h * 0.25f), new(w * 0.7f, h * 0.48f), new(w * 0.7f, h * 0.82f), new(w * 0.3f, h * 0.82f), new(w * 0.3f, h * 0.48f)], new Color("8a5a36"));
                break;
            case WanderItems.ElderAmulet:
                DrawArc(new Vector2(w * 0.5f, h * 0.36f), w * 0.22f, Mathf.Pi * 0.9f, Mathf.Pi * 2.1f, 20, new Color("d8b45a"), 2.5f);
                DrawCircle(new Vector2(w * 0.5f, h * 0.64f), w * 0.15f, new Color("8f5fe0"));
                break;
            case WanderItems.SlimeJelly:
                DrawCircle(new Vector2(w * 0.5f, h * 0.55f), w * 0.24f, new Color("3fae58"));
                DrawCircle(new Vector2(w * 0.43f, h * 0.46f), w * 0.07f, new Color("b8f0c0"));
                break;
            case WanderItems.WolfFang:
                DrawColoredPolygon([new(w * 0.32f, h * 0.22f), new(w * 0.62f, h * 0.24f), new(w * 0.6f, h * 0.52f), new(w * 0.4f, h * 0.84f)], new Color("e8e0cc"));
                break;
            default:
                DrawRect(new Rect2(w * 0.3f, h * 0.3f, w * 0.4f, h * 0.4f), new Color("888888"));
                break;
        }

        if (_count > 1) DrawString(ThemeDB.FallbackFont, new Vector2(0, h - 5), _count.ToString(), HorizontalAlignment.Right, w - 5, 13, Colors.White);
        if (_worn) DrawString(ThemeDB.FallbackFont, new Vector2(4, 14), Texts.Get("hud.worn_mark"), fontSize: 11, modulate: new Color("ffd76a"));
        DrawRect(new Rect2(Vector2.Zero, Size), _selected ? new Color("ffd76a") : new Color("4a3b28"), filled: false, width: _selected ? 2.5f : 1.5f);
    }
}

/// <summary>오른쪽 위 지도 — 나를 가운데 두고 화면과 같은 방향으로 돌려 그린다.</summary>
public partial class MiniMap : Control
{
    private const float Radius = 42; // m

    public MiniMap()
    {
        CustomMinimumSize = new Vector2(190, 190);
        ClipContents = true;
        MouseFilter = MouseFilterEnum.Ignore;
    }

    public WorldConnection? Connection { get; set; }

    public WanderMap? Map { get; set; }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.04f, 0.04f, 0.05f, 0.8f));
        var c = Connection;
        if (c?.Zone is null || Map is null) return;
        var scale = Size.X / 2 / Radius;
        Vector2 At(float x, float z)
        {
            var (dx, dz) = (x - c.Movement.X, z - c.Movement.Z);
            return Size / 2 + new Vector2(dx - dz, dx + dz) * 0.7071f * scale;
        }

        Vector2[] Quad(MapRect r) => [At(r.X, r.Z), At(r.X + r.Width, r.Z), At(r.X + r.Width, r.Z + r.Height), At(r.X, r.Z + r.Height)];
        foreach (var part in WanderMaps.PartsOf(Map))
        {
            DrawColoredPolygon(Quad(new MapRect(part.OriginX, part.OriginZ, part.Width, part.Height)), part.Theme switch
            {
                MapTheme.Cave => new Color(0.2f, 0.2f, 0.27f, 0.85f),
                MapTheme.Grove => new Color(0.12f, 0.2f, 0.14f, 0.85f),
                _ => new Color(0.17f, 0.25f, 0.15f, 0.85f),
            });
        }

        var land = WanderMaps.LandOf(Map);
        foreach (var o in land.Obstacles) DrawColoredPolygon(Quad(o), new Color(0.07f, 0.09f, 0.07f));
        foreach (var e in land.Exits) DrawColoredPolygon(Quad(e.Area), e.TargetMapId == 3 ? new Color(0.7f, 0.35f, 1f, 0.8f) : new Color(0.3f, 0.7f, 1f, 0.8f));
        foreach (var npc in Npcs.On(c)) DrawRect(new Rect2(At(npc.X, npc.Z) - Vector2.One * 3, Vector2.One * 6), Npcs.ColorOf(npc.Role));
        foreach (var e in c.Entities.All.Values)
        {
            if (e.Id == c.EntityId || !c.Entities.TryGetRenderPosition(e.Id, out var x, out var z)) continue;
            if (e.Kind == WorldEntityKinds.Monster && (e.Anim == 3 || e.HpPct == 0)) continue;
            DrawCircle(At(x, z), e.Kind == WorldEntityKinds.Gold ? 1.8f : 2.8f, e.Kind switch
            {
                WorldEntityKinds.Gold => new Color("ffd94a"),
                WorldEntityKinds.Monster => new Color("f04a3c"),
                WorldEntityKinds.Player => Npcs.IsPartyMember(c, e) ? new Color("66ff9a") : new Color("66a6ff"),
                _ => new Color("d0b090"),
            });
        }

        DrawCircle(Size / 2, 3.5f, Colors.White);
        DrawRect(new Rect2(Vector2.Zero, Size), new Color("8a6a3c"), filled: false, width: 2);
    }
}

/// <summary>역할이 있는 NPC 하나 (엔터티가 아니라 서버가 보낸 정의의 자리).</summary>
public readonly record struct NpcSpot(NpcRole Role, ushort Id, string Name, float X, float Z);

public static class Npcs
{
    /// <summary>지금 땅(맵 또는 걸어서 이어진 대륙)의 퀘스트 · 창고 · 우편 · 경매 NPC.</summary>
    public static IEnumerable<NpcSpot> On(WorldConnection c)
    {
        return c.Quests.Npcs.Select(n => (NpcRole.Quest, n))
            .Concat(c.Storage.Npcs.Select(n => (NpcRole.Storage, n)))
            .Concat(c.Mail.Npcs.Select(n => (NpcRole.Mail, n)))
            .Concat(c.Auction.Npcs.Select(n => (NpcRole.Auction, n)))
            .Where(p => WanderSession.IsHere(c, p.n.MapId))
            .Select(p => new NpcSpot(p.Item1, p.n.Id, p.n.Name, p.n.X, p.n.Z));
    }

    public static Color ColorOf(NpcRole role) => role switch
    {
        NpcRole.Quest => new Color("dcb8ff"),
        NpcRole.Storage => new Color("86f0e0"),
        NpcRole.Mail => new Color("b0deff"),
        _ => new Color("ffdc82"),
    };

    /// <summary>화면에 보이는 파티원인가.</summary>
    public static bool IsPartyMember(WorldConnection c, WorldEntity e)
        => c.Zone is { } zone && c.Party.Members.Any(m => c.Party.TryGetVitals(m.Id, out var v)
            && v.EntityId == e.Id && WanderSession.IsHere(c, v.MapId) && v.Instance == zone.Instance && v.Channel == zone.Channel);

    /// <summary>퀘스트 NPC 머리 위 표시: "?" 반납할 것 · "!" 받을 것 · 없으면 빈 글.</summary>
    public static string QuestMark(WorldConnection c, ushort npcId)
    {
        if (c.Quests.Active.Values.Any(p => p.IsReady && c.Quests.Find(p.Id)?.Info.TurnIn == npcId)) return "?";
        return c.Quests.Definitions.Values.Any(q => q.Info.Giver == npcId && c.Combat.Level >= q.Info.MinLevel
            && c.Quests.StateOf(q.Id) is var state && (state == WorldQuestStates.None || (state == WorldQuestStates.Completed && q.Info.Repeatable))) ? "!" : "";
    }
}
