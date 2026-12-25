using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace NeoBoard;

/// <summary>성과 길: 빈칸을 누르면 타일이 놓여 보이고, 다시 누르면 돌아간다. 판은 밀고, 두 손가락(또는 휠)으로 키운다.</summary>
public partial class CastleRoadsView : TableView
{
    private sealed record Art(int[][] Cities, int[][] Roads, int[] Fields, bool Shield = false, bool Monastery = false);

    /// <summary>타일 자료. 변(북 0 · 동 1 · 남 2 · 서 3)과 특징 번호 순서(도시 → 길 → 들판 → 수도원)는 서버(CastleRoads.cs)와 같다. 들판은 말을 그릴 반쪽 변.</summary>
    private static readonly Dictionary<string, Art> Tiles = new()
    {
        ["A"] = Tile("", "2", "0", monastery: true),
        ["B"] = Tile("", "", "0", monastery: true),
        ["C"] = Tile("0123", "", "", shield: true),
        ["D"] = Tile("0", "13", "24"),
        ["E"] = Tile("0", "", "4"),
        ["F"] = Tile("13", "", "04", shield: true),
        ["G"] = Tile("02", "", "26"),
        ["H"] = Tile("1 3", "", "0"),
        ["I"] = Tile("0 1", "", "6"),
        ["J"] = Tile("0", "12", "63"),
        ["K"] = Tile("0", "23", "36"),
        ["L"] = Tile("0", "1 2 3", "236"),
        ["M"] = Tile("03", "", "4", shield: true),
        ["N"] = Tile("03", "", "4"),
        ["O"] = Tile("03", "12", "23", shield: true),
        ["P"] = Tile("03", "12", "23"),
        ["Q"] = Tile("013", "", "4", shield: true),
        ["R"] = Tile("013", "", "4"),
        ["S"] = Tile("013", "2", "45", shield: true),
        ["T"] = Tile("013", "2", "45"),
        ["U"] = Tile("", "02", "26"),
        ["V"] = Tile("", "23", "51"),
        ["W"] = Tile("", "1 2 3", "036"),
        ["X"] = Tile("", "0 1 2 3", "1357"),
    };

    private static readonly Dictionary<string, string> Caps = new()
    {
        ["0"] = "M0 0 Q50 52 100 0 Z",
        ["0123"] = "M0 0 H100 V100 H0 Z",
        ["03"] = "M0 0 H100 Q88 88 0 100 Z",
        ["13"] = "M0 0 Q50 34 100 0 V100 Q50 66 0 100 Z",
        ["02"] = "M0 0 H100 Q66 50 100 100 H0 Q34 50 0 0 Z",
        ["013"] = "M0 0 H100 V100 Q50 58 0 100 Z",
    };

    private static readonly Vector2[] Halves = { new(30, 10), new(70, 10), new(90, 31), new(90, 70), new(70, 90), new(30, 90), new(10, 70), new(10, 31) };

    private readonly Dictionary<int, Vector2> _fingers = new();
    private readonly List<(string Id, int X, int Y, int Rot)> _tiles = new();
    private Control _board = null!;
    private CastleRoadsState? _s;
    private (int X, int Y, int Rot)? _ghost;
    private float _zoom = 1;
    private Vector2 _pan;
    private Vector2 _pressedAt;
    private bool _pressed;
    private bool _dragged;
    private double _placedAt = -10000;

    protected override Control MakeBoard()
    {
        _board = new Control { MouseFilter = MouseFilterEnum.Stop, ClipContents = true };
        _board.Draw += Paint;
        _board.GuiInput += Handle;
        var zoom = _board.Add(new HBoxContainer());
        zoom.AddChild(Ui.Button("+", () => Zoom(1.3f), plain: true, size: 26));
        zoom.AddChild(Ui.Button("-", () => Zoom(1 / 1.3f), plain: true, size: 26));
        zoom.AddChild(Ui.Button("전체", () =>
        {
            _zoom = 1;
            _pan = Vector2.Zero;
            _board.QueueRedraw();
        }, plain: true, size: 22));
        zoom.SetAnchorsAndOffsetsPreset(LayoutPreset.TopRight, LayoutPresetMode.Minsize, 6);
        zoom.GrowHorizontal = GrowDirection.Begin;
        return _board;
    }

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.CastleRoadsState);
        _tiles.Clear();
        _tiles.AddRange(_s.Board.Select(t => (t[0].GetString()!, t[1].GetInt32(), t[2].GetInt32(), t[3].GetInt32())));
        if (before is null) return;
        if (before.Board.Count != _s.Board.Count)
        {
            _placedAt = Session.Now;
            Sfx.Tap();
        }
        else if (before.Scores.Sum() != _s.Scores.Sum()) Sfx.Coin();
        else if (before.Followers.Count < _s.Followers.Count) Sfx.Flip();
    }

    protected override string Moment() => $"{Mine}/{_s!.Board.Count}/{_s.Current}";

    protected override void Reset() => _ghost = null;

    protected override void Build()
    {
        People(i => $"{_s!.Scores[i]}점 · 말 {_s.Left[i]}");
        Top.Add(Ui.Text($"남은 타일 {_s!.Deck}장", 21, Ui.Soft, center: true));
        var row = Bottom.Add(new HBoxContainer { CustomMinimumSize = new Vector2(0, 132) });
        if (_s.Current is { } id)
        {
            var tile = row.Add(Ui.Picture(TileArt(id), 124, 124));
            tile.PivotOffset = new Vector2(62, 62);
            tile.Draw += () => tile.Rotation = Mathf.DegToRad((_ghost?.Rot ?? 0) * 90);
        }

        if (Mine)
        {
            var place = _s.Current is not null;
            var button = row.Add(place
                ? Ui.Button("여기에 놓기", () => Send("place", ("x", _ghost!.Value.X), ("y", _ghost.Value.Y), ("rot", _ghost.Value.Rot)), size: 34)
                : Ui.Button("말 놓지 않기", () => Send("skip"), plain: true, size: 32));
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.Disabled = place && _ghost is null;
        }

        Hint(!Mine ? WaitingFor() : _s.Current is null ? "말을 놓을 곳을 고르세요" : _ghost is null ? "노란 빈칸을 누르세요" : "다시 누르면 돌아갑니다");
        _board.QueueRedraw();
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_s is not null && (Mine || Session.Now - _placedAt < 1000)) _board.QueueRedraw();
    }

    protected override void Auto()
    {
        var (scale, origin) = Layout();
        if (_s!.Current is not null)
        {
            if (Press("여기에 놓기")) return;
            var spot = _s.Placements[Random.Shared.Next(_s.Placements.Count)];
            Tap(_board, origin + new Vector2(spot[0] + 0.5f, spot[1] + 0.5f) * 100 * scale);
        }
        else if (_s.Spots.Count > 0 && Random.Shared.Next(3) > 0)
        {
            Tap(_board, origin + Place(_tiles.Count - 1, _s.Spots[Random.Shared.Next(_s.Spots.Count)]) * scale);
        }
        else Press("말 놓지 않기");
    }

    // ───────── 판 ─────────

    /// <summary>타일 한 칸이 100. 놓인 타일과 놓을 수 있는 칸이 모두 보이게 맞춘 뒤 확대 · 이동을 더한다.</summary>
    private (float Scale, Vector2 Origin) Layout()
    {
        var low = new Vector2(_tiles.Min(t => t.X) - 1, _tiles.Min(t => t.Y) - 1);
        var high = new Vector2(_tiles.Max(t => t.X) + 2, _tiles.Max(t => t.Y) + 2);
        var size = (high - low).Max(new Vector2(5, 4)) * 100;
        var room = _board.Size - new Vector2(0, 90); // 위쪽은 확대 단추 자리
        var scale = Math.Min(room.X / size.X, room.Y / size.Y) * _zoom;
        return (scale, room / 2 + new Vector2(0, 90) - (low + high) / 2 * 100 * scale + _pan);
    }

    private void Zoom(float by)
    {
        var next = Mathf.Clamp(_zoom * by, 1, 5);
        _pan = next <= 1 ? Vector2.Zero : _pan * (next / _zoom);
        _zoom = next;
        _board.QueueRedraw();
    }

    private void Handle(InputEvent e)
    {
        switch (e)
        {
            case InputEventScreenTouch touch:
                if (touch.Pressed) _fingers[touch.Index] = touch.Position;
                else _fingers.Remove(touch.Index);
                break;
            case InputEventScreenDrag drag when _fingers.ContainsKey(drag.Index):
                if (_fingers.Count == 2)
                {
                    var other = _fingers.First(f => f.Key != drag.Index).Value;
                    var before = _fingers[drag.Index].DistanceTo(other);
                    if (before > 1) Zoom(drag.Position.DistanceTo(other) / before);
                    _dragged = true;
                }

                _fingers[drag.Index] = drag.Position;
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelUp, Pressed: true }:
                Zoom(1.15f);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.WheelDown, Pressed: true }:
                Zoom(1 / 1.15f);
                break;
            case InputEventMouseButton { ButtonIndex: MouseButton.Left } press:
                if (press.Pressed)
                {
                    _pressedAt = press.Position;
                    _dragged = false;
                }
                else if (_pressed && !_dragged) Touch(press.Position);
                _pressed = press.Pressed;
                break;
            case InputEventMouseMotion motion when _pressed && _fingers.Count < 2:
                if (motion.Position.DistanceTo(_pressedAt) > 14) _dragged = true;
                if (!_dragged) break;
                _pan += motion.Relative;
                _board.QueueRedraw();
                break;
        }
    }

    private void Touch(Vector2 at)
    {
        if (!Mine || Busy) return;
        var (scale, origin) = Layout();
        var spot = (at - origin) / scale;
        if (_s!.Current is null)
        {
            var near = _s.Spots.Select(f => (Feature: f, Far: spot.DistanceTo(Place(_tiles.Count - 1, f)))).OrderBy(f => f.Far).ToList();
            if (near.Count > 0 && near[0].Far < Math.Max(16, 40 / scale)) Ui.Run(() => Send("follower", ("feature", near[0].Feature)));
            return;
        }

        var (x, y) = (Mathf.FloorToInt(spot.X / 100), Mathf.FloorToInt(spot.Y / 100));
        var turns = _s.Placements.Where(p => p[0] == x && p[1] == y).Select(p => p[2]).ToList();
        if (turns.Count == 0) return;
        var now = _ghost is { } g && g.X == x && g.Y == y ? turns.IndexOf(g.Rot) : -1;
        _ghost = (x, y, turns[(now + 1) % turns.Count]);
        Sfx.Flip();
        Redraw();
    }

    private void Paint()
    {
        if (_s is null || _tiles.Count == 0) return;
        var (scale, origin) = Layout();
        _board.DrawRect(new Rect2(Vector2.Zero, _board.Size), new Color("12322a"));
        void Put(string id, int x, int y, int rot, Color tint, float zoom = 1)
        {
            _board.DrawSetTransform(origin + new Vector2(x + 0.5f, y + 0.5f) * 100 * scale, rot * Mathf.Pi / 2, Vector2.One * scale * zoom);
            _board.DrawTextureRect(TileArt(id), new Rect2(-50, -50, 100, 100), false, tint);
        }

        for (var i = 0; i < _tiles.Count; i++)
        {
            var (id, x, y, rot) = _tiles[i];
            var last = i == _tiles.Count - 1;
            var drop = last ? 1 + (float)Math.Max(0, 1 - (Session.Now - _placedAt) / 220) * 0.4f : 1;
            Put(id, x, y, rot, Colors.White, drop);
            _board.DrawRect(new Rect2(-50, -50, 100, 100), last ? new Color("ffde59") : new Color(0, 0, 0, 0.25f), false, last ? 4 : 1);
        }

        var pulse = 0.35f + (float)Math.Sin(Session.Now / 220) * 0.12f;
        if (Mine && _s.Current is { } current)
        {
            foreach (var cell in _s.Placements.Select(p => (X: p[0], Y: p[1])).Distinct())
            {
                if (_ghost is { } g && g.X == cell.X && g.Y == cell.Y)
                {
                    Put(current, g.X, g.Y, g.Rot, new Color(1, 1, 1, 0.9f));
                    _board.DrawRect(new Rect2(-50, -50, 100, 100), Ui.Accent, false, 5);
                    continue;
                }

                _board.DrawSetTransform(origin + new Vector2(cell.X, cell.Y) * 100 * scale, 0, Vector2.One * scale);
                _board.DrawStyleBox(Ui.Box(new Color(Ui.Gold, pulse), 10, 0, Ui.Gold, 3), new Rect2(8, 8, 84, 84));
            }
        }

        foreach (var follower in _s.Followers)
        {
            _board.DrawSetTransform(origin + Place(follower[1], follower[2]) * scale, 0, Vector2.One * scale);
            _board.DrawTextureRect(Ui.Svg("-16 -14 32 32",
                $"<path d='M0 -11 a5 5 0 0 1 4 8 l8 4 -3 4 -4 -1 4 8 h-6 l-3 -5 -3 5 h-6 l4 -8 -4 1 -3 -4 8 -4 a5 5 0 0 1 4 -8 z' fill='#{Ui.Seat(follower[0]).ToHtml(false)}' stroke='#fff' stroke-width='2'/>", 6),
                new Rect2(-16, -14, 32, 32), false);
        }

        if (Mine && _s.Current is null)
        {
            foreach (var feature in _s.Spots)
            {
                _board.DrawSetTransform(origin + Place(_tiles.Count - 1, feature) * scale, 0, Vector2.One * scale);
                _board.DrawCircle(Vector2.Zero, 11, new Color(Colors.White, 0.45f + pulse));
                _board.DrawArc(Vector2.Zero, 11, 0, Mathf.Tau, 28, Ui.Seat(You), 4, true);
            }
        }

        _board.DrawSetTransform(Vector2.Zero);
    }

    /// <summary>특징 번호에 말을 그릴 자리 (판 전체 좌표).</summary>
    private Vector2 Place(int tile, int feature)
    {
        var (id, x, y, rot) = _tiles[tile];
        var art = Tiles[id];
        Vector2 at;
        if (feature < art.Cities.Length)
        {
            var city = art.Cities[feature];
            at = city.Length == 1 ? Turn(new Vector2(50, 12), city[0]) : city.Length == 3 ? new Vector2(50, 34) : city[0] == 0 && city[1] == 3 ? new Vector2(24, 24) : new Vector2(50, 50);
        }
        else if (feature - art.Cities.Length < art.Roads.Length)
        {
            var road = art.Roads[feature - art.Cities.Length];
            at = road.Length == 1 ? Turn(new Vector2(50, 24), road[0]) : road[1] - road[0] == 2 ? new Vector2(50, 50) : Turn(new Vector2(62, 38), road[0]);
        }
        else
        {
            var field = feature - art.Cities.Length - art.Roads.Length;
            at = field < art.Fields.Length ? Halves[art.Fields[field]] : new Vector2(50, 50);
        }

        return new Vector2(x, y) * 100 + Turn(at, rot);
    }

    private static Vector2 Turn(Vector2 at, int times) => times == 0 ? at : Turn(new Vector2(100 - at.Y, at.X), times - 1);

    private static Art Tile(string cities, string roads, string fields, bool shield = false, bool monastery = false)
    {
        static int[][] Parts(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Select(c => c - '0').ToArray()).ToArray();
        return new Art(Parts(cities), Parts(roads), fields.Select(c => c - '0').ToArray(), shield, monastery);
    }

    /// <summary>도시(붉은 지붕) · 길 · 수도원을 변 자료에서 그린다 (돌리지 않은 모양).</summary>
    private static Texture2D TileArt(string id)
    {
        var art = Tiles[id];
        var svg = "<rect width='100' height='100' fill='#8fbf69'/><path d='M14 58 q3 -7 6 0 M74 66 q3 -7 6 0 M58 82 q3 -7 6 0' stroke='#76a652' stroke-width='2' fill='none'/>";
        foreach (var road in art.Roads)
        {
            var path = road.Length == 1 ? "M50 0 V50" : road[1] - road[0] == 2 ? "M50 0 V100" : "M50 0 Q50 50 100 50";
            svg += $"<g transform='rotate({road[0] * 90} 50 50)' fill='none'><path d='{path}' stroke='#6b6250' stroke-width='13'/><path d='{path}' stroke='#f5eeda' stroke-width='9'/></g>";
        }

        if (art.Roads.Length > 2) svg += "<circle cx='50' cy='50' r='10' fill='#b5744a' stroke='#6b4327' stroke-width='2'/>";
        foreach (var city in art.Cities)
        {
            svg += $"<g transform='rotate({(city.Length == 1 ? city[0] * 90 : 0)} 50 50)'><path d='{Caps[city.Length == 1 ? "0" : string.Concat(city)]}' fill='#cf9160' stroke='#7a4a2a' stroke-width='4' stroke-linejoin='round'/>"
                + "<path d='M38 14 l5 -6 5 6 v6 h-10 z M54 13 l5 -6 5 6 v6 h-10 z' fill='#a94f3b' stroke='#7a4a2a'/></g>";
        }

        if (art.Shield) svg += "<path d='M12 12 h16 v10 q0 8 -8 11 q-8 -3 -8 -11 z' fill='#2f6fd0' stroke='#fff' stroke-width='2'/>";
        if (art.Monastery) svg += "<g stroke='#6b4327' stroke-width='2'><path d='M32 66 V46 L50 32 L68 46 V66 Z' fill='#efe3c6'/><path d='M28 47 L50 29 L72 47' fill='none' stroke='#a94f3b' stroke-width='6'/><path d='M50 26 V14 M45 19 H55' stroke-width='3'/></g>";
        return Ui.Svg("0 0 100 100", svg, 2.5f);
    }
}
