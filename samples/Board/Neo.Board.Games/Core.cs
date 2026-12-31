using System.Text.Json;

namespace Neo.Board.Games;

/// <summary>게임 소개 — 로비의 "게임 고르기"에 그대로 보인다. 표시 이름은 서버 설정(Board:Names:{Id})으로 바꿀 수 있다.</summary>
public sealed record GameInfo(string Id, string Name, string Summary, int MinPlayers, int MaxPlayers, bool RealTime);

/// <summary>끝난 판: 자리별 점수와 이긴 자리(들).</summary>
public sealed record GameResult(int[] Scores, int[] Winners);

/// <summary>규칙이 쓰는 바깥 세계: 지금 시각(밀리초)과 난수. 테스트는 둘 다 고정한다.</summary>
/// <param name="TurnSeconds">한 번의 선택에 주는 시간을 게임의 기본값 대신 이것으로 (서버 설정).</param>
public sealed record GameContext(long Now, Random Rng, int? TurnSeconds = null);

/// <summary>모든 게임의 공통 상태. 필드 그대로 JSON 으로 저장했다 되살린다.</summary>
public abstract class GameState
{
    public string[] Names = [];

    /// <summary>자리를 비운(나갔거나 끊긴) 플레이어 — 컴퓨터가 대신 둔다.</summary>
    public bool[] Away = [];

    public long ChangedAt;
    public long? Deadline;
    public int Version;
    public List<string> Log = [];
    public GameResult? Result;

    public int Players => Names.Length;

    /// <summary>이 판이 쓰는 값. 도중에 설정을 다시 읽어도 시작할 때의 값으로 끝낸다 (저장하지 않으므로 서버를 다시 켜면 그때의 값).</summary>
    internal BoardRules Rules { get; set; } = BoardRules.Current;

    public void Say(string text)
    {
        Log.Add(text);
        if (Log.Count > 40) Log.RemoveAt(0);
    }

    /// <summary>가장 높은 점수가 이긴다 (동점이면 공동 승리).</summary>
    public void FinishByScore(int[] scores) => Finish(scores, [.. Enumerable.Range(0, scores.Length).Where(i => scores[i] == scores.Max())]);

    public void Finish(int[] scores, int[] winners)
    {
        Result = new GameResult(scores, winners);
        Say(BoardText.Get("game.over_winner", string.Join(", ", winners.Select(w => Names[w]))));
    }
}

/// <summary>클라이언트가 보낸 행동 하나: { "type": "play", … }. 형식이 틀리면 <see cref="BadActionException"/>.</summary>
public readonly struct GameAction(JsonElement json)
{
    public string Type => Text("type") ?? "";

    public string? Text(string name) => Find(name) is { ValueKind: JsonValueKind.String } v ? v.GetString() : null;

    public int? Int(string name) => Find(name) is { ValueKind: JsonValueKind.Number } v && v.TryGetInt32(out var n) ? n : null;

    public long? Long(string name) => Find(name) is { ValueKind: JsonValueKind.Number } v ? (long)v.GetDouble() : null;

    public bool Flag(string name) => Find(name) is { ValueKind: JsonValueKind.True };

    public int Need(string name) => Int(name) ?? throw new BadActionException(name);

    public int[] Ints(string name) => Find(name) is { ValueKind: JsonValueKind.Array } v ? Ints(v, name) : throw new BadActionException(name);

    public string[] Texts(string name) => Find(name) is { ValueKind: JsonValueKind.Array } v
        ? [.. v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString()! : throw new BadActionException(name))]
        : throw new BadActionException(name);

    public List<int[]> IntLists(string name) => Find(name) is { ValueKind: JsonValueKind.Array } v
        ? [.. v.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Array ? Ints(x, name) : throw new BadActionException(name))]
        : throw new BadActionException(name);

    private static int[] Ints(JsonElement array, string name)
        => [.. array.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.Number && x.TryGetInt32(out var n) ? n : throw new BadActionException(name))];

    private JsonElement? Find(string name) => json.ValueKind == JsonValueKind.Object && json.TryGetProperty(name, out var v) ? v : null;
}

public sealed class BadActionException(string field) : Exception(BoardText.Get("game.bad_request", field));

/// <summary>서버가 게임 종류를 모른 채 다루는 모양.</summary>
public interface IBoardGame
{
    GameInfo Info { get; }

    GameState Start(string[] names, GameContext ctx);

    /// <summary>행동을 적용한다. 안 되면 까닭(사용자에게 보일 문장), 되면 null.</summary>
    string? Act(GameState state, int seat, GameAction action, GameContext ctx);

    /// <summary>시간이 된 일을 처리한다 (제한 시간 · 빈자리 대신 두기 · 실시간 게임의 움직임).</summary>
    void Tick(GameState state, GameContext ctx);

    /// <summary>다음에 <see cref="Tick"/> 을 불러야 할 시각. 없으면 null.</summary>
    long? NextTick(GameState state);

    /// <summary>게임 중에 스스로 나갔다. 보통은 컴퓨터가 대신 두고, 둘이 겨루는 게임은 여기서 끝낼 수 있다.</summary>
    void Leave(GameState state, int seat, GameContext ctx);

    /// <summary>지금 행동을 기다리는 자리들.</summary>
    IReadOnlyList<int> Waiting(GameState state);

    /// <summary>그 자리에서 볼 수 있는 것만 담은 화면 자료 — 남의 패는 넣지 않는다.</summary>
    object View(GameState state, int seat);

    string Save(GameState state);
    /// <param name="json"><see cref="Save"/> 의 결과</param>
    /// <param name="from">되돌리는 판. 그 판이 쓰던 값을 이어서 쓴다</param>
    GameState Load(string json, GameState? from = null);
}

/// <summary>
/// 게임 하나의 규칙. 차례제 게임은 <see cref="Play"/> · <see cref="Auto"/> · <see cref="Turn"/> · <see cref="Show"/> 만 만들면
/// 제한 시간과 빈자리 대신 두기는 여기서 한다. 실시간 게임은 <see cref="TickCore"/> · <see cref="NextTickCore"/> 를 바꾼다.
/// </summary>
public abstract class BoardGame<TState> : IBoardGame where TState : GameState, new()
{
    private static BoardRules Common => BoardRules.Current;
    private static readonly JsonSerializerOptions Json = new() { IncludeFields = true, IgnoreReadOnlyProperties = true };
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    public abstract GameInfo Info { get; }

    /// <summary>한 번의 선택에 주는 시간. 뽑기와 퍼즐처럼 제한 시간을 스스로 정하는 게임은 rules.json 에 없다.</summary>
    protected virtual int TurnSeconds => Common.TurnSeconds.GetValueOrDefault(Info.Id, 60);

    protected abstract void Setup(TState s, GameContext ctx);
    protected abstract string? Play(TState s, int seat, GameAction a, GameContext ctx);

    /// <summary>그 자리를 대신해 합법적인 행동을 하나 한다 (반드시 게임이 앞으로 나아가야 한다).</summary>
    protected abstract void Auto(TState s, int seat, GameContext ctx);

    /// <summary>지금 행동해야 하는 자리들.</summary>
    protected abstract IReadOnlyList<int> Turn(TState s);

    protected abstract object Show(TState s, int seat);

    public GameState Start(string[] names, GameContext ctx)
    {
        if (names.Length < Info.MinPlayers || names.Length > Info.MaxPlayers) throw new ArgumentOutOfRangeException(nameof(names));
        var s = new TState { Names = names, Away = new bool[names.Length] };
        Setup(s, ctx);
        Changed(s, ctx);
        return s;
    }

    public string? Act(GameState state, int seat, GameAction action, GameContext ctx)
    {
        using var _ = state.Rules.Use();
        var s = (TState)state;
        if (s.Result is not null) return BoardText.Get("game.already_over");
        string? error;
        try { error = Play(s, seat, action, ctx); }
        catch (BadActionException e) { return e.Message; }
        if (error is null) Changed(s, ctx);
        return error;
    }

    public void Tick(GameState state, GameContext ctx)
    {
        using var _ = state.Rules.Use();
        var s = (TState)state;
        if (s.Result is null) TickCore(s, ctx);
    }

    public void Leave(GameState state, int seat, GameContext ctx)
    {
        using var _ = state.Rules.Use();
        LeaveCore((TState)state, seat, ctx);
    }

    protected virtual void LeaveCore(TState state, int seat, GameContext ctx)
    {
        state.Away[seat] = true;
        state.Say(BoardText.Get("game.left_auto", state.Names[seat]));
    }

    public long? NextTick(GameState state)
    {
        using var _ = state.Rules.Use();
        return state.Result is null ? NextTickCore((TState)state) : null;
    }

    public IReadOnlyList<int> Waiting(GameState state)
    {
        using var _ = state.Rules.Use();
        return state.Result is null ? [.. Turn((TState)state)] : [];
    }

    /// <summary>보내는 것은 나중이므로 지금의 판으로 다 만들어 둔다.</summary>
    public object View(GameState state, int seat)
    {
        using var _ = state.Rules.Use();
        return JsonSerializer.SerializeToElement(Show((TState)state, seat), Web);
    }

    public string Save(GameState state) => JsonSerializer.Serialize((TState)state, Json);

    public GameState Load(string json, GameState? from = null)
    {
        var state = JsonSerializer.Deserialize<TState>(json, Json)!;
        if (from is not null) state.Rules = from.Rules;
        return state;
    }

    protected virtual void TickCore(TState s, GameContext ctx)
    {
        var late = ctx.Now >= s.Deadline;
        foreach (var seat in Turn(s).Where(i => late || (s.Away[i] && ctx.Now >= s.ChangedAt + Common.AwayDelayMs)).ToList())
        {
            if (s.Result is not null || !Turn(s).Contains(seat)) break;
            if (late && !s.Away[seat]) s.Say(BoardText.Get("game.timed_out", s.Names[seat]));
            Auto(s, seat, ctx);
            Changed(s, ctx);
        }
    }

    protected virtual long? NextTickCore(TState s)
        => Turn(s).Any(i => s.Away[i]) ? Math.Min(s.ChangedAt + Common.AwayDelayMs, s.Deadline ?? long.MaxValue) : s.Deadline;

    protected virtual void Changed(TState s, GameContext ctx)
    {
        s.Version++;
        s.ChangedAt = ctx.Now;
        s.Deadline = s.Result is null ? ctx.Now + (ctx.TurnSeconds ?? TurnSeconds) * 1000L : null;
    }
}

public static class RandomExtensions
{
    public static List<T> Shuffled<T>(this Random rng, IEnumerable<T> items)
    {
        var array = items.ToArray();
        rng.Shuffle(array);
        return [.. array];
    }

    public static T Pick<T>(this Random rng, IReadOnlyList<T> items) => items[rng.Next(items.Count)];

    /// <summary>맨 뒤 하나를 꺼낸다 (더미의 맨 위).</summary>
    public static T Pop<T>(this List<T> list)
    {
        var item = list[^1];
        list.RemoveAt(list.Count - 1);
        return item;
    }
}

/// <summary>만들 수 있는 게임 목록.</summary>
public static class GameCatalog
{
    public static IReadOnlyList<IBoardGame> All { get; } =
    [
        new TileRummy(), new FruitBell(), new GemMerchant(), new SecretCode(), new ColorCards(),
        new PlaneSpin(), new BugChase(), new DiceCasino(), new WildShootout(), new CastleRoads(),
        new WorldEstate(), new IslandVillage(), new CornerBlocks(),
        new Chess(), new Janggi(), new Go(), new Sudoku(), new ParkingEscape(),
        new PinballDraw(), new LadderDraw(),
    ];

    /// <summary>
    /// 자기 화면이 따로 있는 게임. 보드게임의 목록 · 세션에는 보이지 않고, 자리가 차면(난입) 바로 시작한다.
    /// </summary>
    public static IReadOnlyList<IBoardGame> Apart { get; } = [new CookDuel()];

    public static bool IsApart(string id) => Apart.Any(g => g.Info.Id == id);

    public static IBoardGame? Find(string id) => All.Concat(Apart).FirstOrDefault(g => g.Info.Id == id);
}
