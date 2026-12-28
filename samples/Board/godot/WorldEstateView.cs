using System;
using System.Collections.Generic;
using System.Linq;
using Godot;

namespace NeoBoard;

/// <summary>세계 땅부자: 둘레 28칸을 돌며 도시를 산다. 칸을 누르면 값과 통행료가 가운데에 보인다.</summary>
public partial class WorldEstateView : DuelView
{
    private const double StepMs = 170;

    /// <summary>도시 여섯 색과 바다.</summary>
    private static readonly Color[] Groups = { new("c07a3a"), new("4fb6e8"), new("e56bb0"), new("f0a000"), new("46bf72"), new("7a5ad1"), new("1ea3a8") };
    private static readonly string[] Buildings = { "빈 땅", "별장", "빌딩", "호텔" };

    private readonly List<double> _stepAt = new();
    private WorldEstateState _s = null!;
    private List<int> _shown = new();
    private int _look = -1;

    protected override Rect2 Area => new(-6, -6, 812, 820);

    private int Here => _s.At[_s.Turn];

    protected override void Read(Play play, bool first)
    {
        var before = _s;
        _s = BoardSession.View(play, BoardJsonContext.Default.WorldEstateState);
        if (first)
        {
            _shown = _s.At.ToList();
            _stepAt.AddRange(_s.At.Select(_ => 0.0));
            return;
        }

        if (before.Rolls != _s.Rolls) Sfx.Dice(before.Turn == You);
        else if (before.Money[You] < _s.Money[You]) Sfx.Coin();
        else if (before.Money[You] > _s.Money[You]) Sfx.Flip();
    }

    protected override string Moment() => $"{_s.Turn}/{_s.Phase}/{_s.Rolls}";

    protected override void Reset() => _look = -1;

    private bool Pickable(int tile) => Mine && (_s.Phase == "fly" ? tile != Here : _s.Phase is "sell" or "festival" && _s.Owner[tile] == You);

    protected override void Build()
    {
        Board.QueueRedraw();
        Top.Add(Ui.Text($"{_s.Round} / {_s.Rounds} 바퀴", 24, Ui.Bad, center: true));
        People(i => _s.Out[i] ? "파산" : $"{_s.Money[i]}만 · 재산 {_s.Wealth[i]}");
        if (Mine)
        {
            var row = Row();
            switch (_s.Phase)
            {
                case "roll":
                    Wide(row, Ui.Button("주사위 굴리기", () => Send("roll"), size: 32));
                    if (_s.Stuck[You] > 0) Wide(row, Ui.Button($"{_s.Fee}만 내고 나가기", () => Send("fee"), plain: true, size: 26)).Disabled = _s.Money[You] < _s.Fee;
                    break;
                case "buy" or "build":
                    var phase = _s.Phase;
                    Wide(row, Ui.Button($"{(phase == "buy" ? "사기" : "짓기")} {_s.Cost}만", () => Send(phase), size: 32)).SetMeta("id", "yes");
                    Wide(row, Ui.Button("넘기기", () => Send("skip"), plain: true, size: 28));
                    break;
                default:
                    var what = _s.Phase;
                    var ready = _look >= 0 && Pickable(_look);
                    var text = what == "sell" ? ready ? $"팔기 +{_s.Sale[_look]}만" : "팔기" : what == "festival" ? "축제 열기" : "날아가기";
                    var go = Wide(row, Ui.Button(text, () => Send(what, ("tile", _look)), size: 32));
                    go.SetMeta("id", "yes");
                    go.Disabled = !ready;
                    break;
            }
        }

        var name = _s.Tiles[Here].Name;
        Hint(!Mine ? WaitingFor() : _s.Phase switch
        {
            "roll" => _s.Stuck[You] > 0 ? "안개에 묶였습니다. 같은 눈이 나오면 풀립니다" : "주사위를 굴리세요",
            "buy" => $"{name}을(를) 살까요?",
            "build" => $"{name}에 건물을 올릴까요?",
            "sell" => $"{_s.Cost}만이 필요합니다. 팔 땅을 누르세요",
            "festival" => "축제를 열 내 땅을 누르세요 (통행료 두 배)",
            _ => "전세기가 기다립니다. 갈 곳을 누르세요",
        });
    }

    /// <summary>말이 한 칸씩 걸어간다. 멀리 날아갈 때는 바로 옮긴다.</summary>
    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_s is null) return;
        var moved = false;
        for (var i = 0; i < _shown.Count; i++)
        {
            var far = (_s.At[i] - _shown[i] + _s.Tiles.Count) % _s.Tiles.Count;
            if (far == 0 || Session.Now < _stepAt[i]) continue;
            _shown[i] = far > 12 ? _s.At[i] : (_shown[i] + 1) % _s.Tiles.Count;
            _stepAt[i] = Session.Now + StepMs;
            moved = true;
        }

        if (moved) Board.QueueRedraw();
    }

    protected override void Auto()
    {
        if (_s.Phase == "roll") Press("주사위");
        else if (_s.Phase is "buy" or "build") Press(Random.Shared.Next(5) == 0 ? "넘기기" : "yes");
        else if (_look >= 0 && Pickable(_look)) Press("yes");
        else
        {
            var open = Enumerable.Range(0, _s.Tiles.Count).Where(Pickable).ToList();
            TapBoard(Box(open[Random.Shared.Next(open.Count)]).GetCenter());
        }
    }

    /// <summary>8×8 판의 둘레: 왼쪽 위에서 시계 방향으로.</summary>
    private static Rect2 Box(int tile)
    {
        var (side, step) = (tile / 7, tile % 7);
        var cell = side switch { 0 => new Vector2(step, 0), 1 => new Vector2(7, step), 2 => new Vector2(7 - step, 7), _ => new Vector2(0, 7 - step) };
        return new Rect2(cell * 100 + Vector2.One, 98, 98);
    }

    protected override void Touch(Vector2 at)
    {
        for (var tile = 0; tile < _s.Tiles.Count; tile++)
        {
            if (!Box(tile).HasPoint(at)) continue;
            _look = _look == tile ? -1 : tile;
            Redraw();
            return;
        }
    }

    protected override void Paint()
    {
        Slab(new Color("3f8fd6"), new Color("2c69a8"), 18);
        for (var tile = 0; tile < _s.Tiles.Count; tile++) Tile(tile);
        Board.DrawStyleBox(Ui.Box(new Color("d9f1ff"), 16), new Rect2(103, 103, 594, 594));
        Middle();
        for (var i = 0; i < _shown.Count; i++)
        {
            if (_s.Out[i]) continue;
            var center = Box(_shown[i]).Position + new Vector2(30 + i % 2 * 40, 30 + i / 2 * 36);
            var size = i == _s.Turn && !Over ? 29 : 23;
            Board.DrawCircle(center, size, Ui.Seat(i));
            Board.DrawCircle(center, size - 4, Ui.Seat(i).Lerp(Colors.White, 0.7f));
            Picture(Ui.Animal(i), center, size * 1.7f);
        }
    }

    private void Tile(int tile)
    {
        var (land, box, owner) = (_s.Tiles[tile], Box(tile), _s.Owner[tile]);
        var color = Pickable(tile) ? new Color("ffe08a")
            : owner >= 0 ? Ui.Seat(owner).Lerp(Colors.White, 0.68f)
            : land.Kind == "card" ? new Color("ffe9f1") : land.Price > 0 ? new Color("fffdf7") : new Color("fff1c2");
        Board.DrawStyleBox(Ui.Box(color, 9, 0, tile == _look ? Ui.Accent : owner >= 0 ? Ui.Seat(owner) : null, tile == _look ? 6 : owner >= 0 ? 3 : 0), box);
        var center = box.GetCenter();
        if (land.Price > 0) Board.DrawStyleBox(Ui.Box(Groups[land.Group], 5), new Rect2(box.Position + new Vector2(3, 3), 92, 13));
        if (land.Kind == "city")
        {
            if (_s.Level[tile] > 0 && owner >= 0) Picture(GameArt.Get($"house-{_s.Level[tile]}", Ui.Seat(owner)), center + new Vector2(0, -12), 46);
        }
        else Picture(GameArt.Get("world-" + (land.Kind == "resort" ? "sea" : land.Kind)), center + new Vector2(0, -12), 50);
        Write(land.Name.Replace(" 바다", ""), center + new Vector2(0, land.Price > 0 ? 20 : 34), 20, Ui.Ink);
        if (land.Price > 0) Write((owner >= 0 ? _s.Rent[tile] : land.Price).ToString(), center + new Vector2(0, 39), 19, Ui.Soft);
        if (_s.Festival == tile) Picture(GameArt.Get("world-festival"), box.Position + new Vector2(80, 22), 38);
    }

    private new void Middle()
    {
        for (var i = 0; i < _s.Dice.Count; i++) Picture(GameArt.Get($"die-{_s.Dice[i]}", Ui.Seat(_s.Turn)), new Vector2(345 + i * 110, 230), 92);
        var focus = _look >= 0 ? _look : _s.Phase is "buy" or "build" && !Over ? Here : -1;
        if (focus >= 0 && _s.Tiles[focus] is { Price: > 0 } land)
        {
            Board.DrawStyleBox(Ui.Box(Groups[land.Group], 22), new Rect2(200, 330, 400, 240));
            Board.DrawStyleBox(Ui.Box(Colors.White, 18), new Rect2(204, 352, 392, 214));
            var owner = _s.Owner[focus];
            Line(land.Name, 395, 44, Ui.Ink);
            Line(owner >= 0 ? Who(owner) + (land.Kind == "city" ? $" · {Buildings[_s.Level[focus]]}" : "") : $"땅값 {land.Price}만", 455, 32, Ui.Soft);
            Line($"통행료 {_s.Rent[focus]}만", 515, 32, Ui.Accent);
        }
        else if (_s.Card is { } card)
        {
            Board.DrawStyleBox(Ui.Box(Colors.White, 22, 0, new Color("ff9db0"), 5), new Rect2(150, 340, 500, 210));
            Board.DrawMultilineString(Ui.Font, new Vector2(175, 420), card, HorizontalAlignment.Center, 450, 34, 4, Ui.Ink);
        }
    }

    private void Line(string text, float y, int size, Color color)
        => Board.DrawString(Ui.Font, new Vector2(204, y + (Ui.Font.GetAscent(size) - Ui.Font.GetDescent(size)) / 2), text, HorizontalAlignment.Center, 392, size, color);
}
