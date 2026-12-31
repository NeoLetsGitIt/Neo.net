using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace NeoBoard;

/// <summary>성과 길: 빈칸을 누르면 타일이 놓여 보이고, 다시 누르면 돌아간다. 판은 밀고, 두 손가락(또는 휠)으로 키운다.</summary>
public partial class CastleRoadsView : TableView
{
    private sealed record Art(int[][] Cities, int[][] Roads, int[] Fields, bool Monastery);

    /// <summary>타일 자료. 변(북 0 · 동 1 · 남 2 · 서 3)과 특징 번호 순서(도시 → 길 → 들판 → 수도원)는 서버(CastleRoads.cs)와 같다. 들판은 말을 그릴 반쪽 변.</summary>
    private static readonly Dictionary<string, Art> Tiles = new()
    {
        ["A"] = Tile("", "2", "0", monastery: true),
        ["B"] = Tile("", "", "0", monastery: true),
        ["C"] = Tile("0123", "", ""),
        ["D"] = Tile("0", "13", "24"),
        ["E"] = Tile("0", "", "4"),
        ["F"] = Tile("13", "", "04"),
        ["G"] = Tile("02", "", "26"),
        ["H"] = Tile("1 3", "", "0"),
        ["I"] = Tile("0 1", "", "6"),
        ["J"] = Tile("0", "12", "63"),
        ["K"] = Tile("0", "23", "36"),
        ["L"] = Tile("0", "1 2 3", "236"),
        ["M"] = Tile("03", "", "4"),
        ["N"] = Tile("03", "", "4"),
        ["O"] = Tile("03", "12", "23"),
        ["P"] = Tile("03", "12", "23"),
        ["Q"] = Tile("013", "", "4"),
        ["R"] = Tile("013", "", "4"),
        ["S"] = Tile("013", "2", "45"),
        ["T"] = Tile("013", "2", "45"),
        ["U"] = Tile("", "02", "26"),
        ["V"] = Tile("", "23", "51"),
        ["W"] = Tile("", "1 2 3", "036"),
        ["X"] = Tile("", "0 1 2 3", "1357"),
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
        _board = new Control { TextureFilter = TextureFilterEnum.LinearWithMipmaps, MouseFilter = MouseFilterEnum.Stop, ClipContents = true };
        _board.Draw += Paint;
        _board.GuiInput += Handle;
        var zoom = _board.Add(new HBoxContainer());
        zoom.AddChild(Ui.Button("+", () => Zoom(1.3f), plain: true, size: 26));
        zoom.AddChild(Ui.Button("-", () => Zoom(1 / 1.3f), plain: true, size: 26));
        zoom.AddChild(Ui.Button(Texts.Get("castle_roads.fit"), () =>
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
        People(i => Texts.Get("castle_roads.score_line", _s!.Scores[i], _s.Left[i]));
        Top.Add(Ui.Text(Texts.Get("castle_roads.tiles_left_count", _s!.Deck), 21, Ui.Soft, center: true));
        var row = Bottom.Add(new HBoxContainer { CustomMinimumSize = new Vector2(0, 132) });
        if (_s.Current is { } id)
        {
            var place = row.Add(new Control { CustomMinimumSize = new Vector2(124, 124) });
            var tile = Fill(place, Ui.Picture(TileArt(id), 124, 124));
            tile.PivotOffset = new Vector2(62, 62);
            tile.Draw += () => tile.Rotation = Mathf.DegToRad((_ghost?.Rot ?? 0) * 90);
            if (Tiles[id].Monastery) Fill(place, Ui.Picture(GameArt.Get("monastery"), 124, 124));
        }

        if (Mine)
        {
            var placing = _s.Current is not null;
            var button = row.Add(placing
                ? Ui.Button(Texts.Get("castle_roads.place_here"), () => Send("place", ("x", _ghost!.Value.X), ("y", _ghost.Value.Y), ("rot", _ghost.Value.Rot)), size: 34)
                : Ui.Button(Texts.Get("castle_roads.skip_follower"), () => Send("skip"), plain: true, size: 32));
            button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
            button.Disabled = placing && _ghost is null;
        }

        Hint(!Mine ? WaitingFor() : _s.Current is null ? Texts.Get("castle_roads.hint_follower") : _ghost is null ? Texts.Get("castle_roads.hint_blank") : Texts.Get("castle_roads.hint_rotate"));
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
            if (Press(Texts.Get("castle_roads.place_here"))) return;
            var spot = _s.Placements[Random.Shared.Next(_s.Placements.Count)];
            Tap(_board, origin + new Vector2(spot[0] + 0.5f, spot[1] + 0.5f) * 100 * scale);
        }
        else if (_s.Spots.Count > 0 && Random.Shared.Next(3) > 0)
        {
            Tap(_board, origin + Place(_tiles.Count - 1, _s.Spots[Random.Shared.Next(_s.Spots.Count)]) * scale);
        }
        else Press(Texts.Get("castle_roads.skip_follower"));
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
        _board.DrawRect(new Rect2(Vector2.Zero, _board.Size), new Color("bfe6f7"));
        void Put(string id, int x, int y, int rot, Color tint, float zoom = 1)
        {
            _board.DrawSetTransform(origin + new Vector2(x + 0.5f, y + 0.5f) * 100 * scale, rot * Mathf.Pi / 2, Vector2.One * scale * zoom);
            _board.DrawTextureRect(TileArt(id), new Rect2(-50, -50, 100, 100), false, tint);
            if (!Tiles[id].Monastery) return;
            _board.DrawSetTransform(origin + new Vector2(x + 0.5f, y + 0.5f) * 100 * scale, 0, Vector2.One * scale * zoom);
            _board.DrawTextureRect(GameArt.Get("monastery"), new Rect2(-50, -50, 100, 100), false, tint);
        }

        for (var i = 0; i < _tiles.Count; i++)
        {
            var (id, x, y, rot) = _tiles[i];
            var last = i == _tiles.Count - 1;
            var drop = last ? 1 + (float)Math.Max(0, 1 - (Session.Now - _placedAt) / 220) * 0.4f : 1;
            Put(id, x, y, rot, Colors.White, drop);
            _board.DrawRect(new Rect2(-50, -50, 100, 100), last ? new Color("ff9d1f") : new Color(Colors.White, 0.5f), false, last ? 4 : 1);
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
                _board.DrawStyleBox(Ui.Box(new Color(Colors.White, pulse + 0.2f), 18, 0, new Color("3d9be8"), 3), new Rect2(8, 8, 84, 84));
            }
        }

        foreach (var follower in _s.Followers)
        {
            _board.DrawSetTransform(origin + Place(follower[1], follower[2]) * scale, 0, Vector2.One * scale);
            _board.DrawTextureRect(GameArt.Get("follower", Ui.Seat(follower[0])), new Rect2(-15, -20, 30, 33), false);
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

    private static Art Tile(string cities, string roads, string fields, bool monastery = false)
    {
        static int[][] Parts(string text) => text.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(p => p.Select(c => c - '0').ToArray()).ToArray();
        return new Art(Parts(cities), Parts(roads), fields.Select(c => c - '0').ToArray(), monastery);
    }

    /// <summary>타일 그림 (돌리지 않은 모양). 수도원은 돌려도 바로 서 있게 따로 얹는다.</summary>
    private static Texture2D TileArt(string id) => GameArt.Get("castle-" + id, pixels: 320);
}
