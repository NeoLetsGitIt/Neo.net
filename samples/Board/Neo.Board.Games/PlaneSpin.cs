namespace Neo.Board.Games;

public sealed class PlaneSpinState : GameState
{
    public int[] Coins = [];

    /// <summary>비행기 각도 = A0 + Speed × (t − T0). 도, 밀리초, 시계 방향.</summary>
    public double A0;
    public long T0;
    public double Speed;

    /// <summary>이 동안은 높이 떠 있어 코인을 건드리지 않는다.</summary>
    public long AirFrom;
    public long AirTo;

    /// <summary>여기까지의 사건(코인 통과)은 처리했다.</summary>
    public long Done;

    public long[] TapAt = [];

    /// <summary>마지막 튕기기: 자리 · 정확도 0–100, 마지막으로 코인을 잃은 자리.</summary>
    public int LastHit = -1;
    public int LastQuality;
    public int LastLoss = -1;
    public int Events;
    public List<int> OutOrder = [];
}

/// <summary>
/// 빙글 비행기: 원을 도는 비행기가 내 앞(±reach 도)에 왔을 때 채를 튕긴다. 정확할수록 멀리 날아가 다음 사람들을 넘긴다. 늦으면 바로 뒤의 내 코인을 잃는다.
/// 비행기 위치는 식 하나로 정해지므로 클라이언트는 틱 없이 부드럽게 그리고, 서버는 누른 시각의 위치로 판정한다.
/// 네트워크 지연을 봐주려고 코인 통과는 graceMs 뒤에 확정하고, 누른 시각은 그보다 오래된 값을 받지 않는다.
/// </summary>
public sealed class PlaneSpin : BoardGame<PlaneSpinState>
{
    public const double CoinOffset = 18;
    private static readonly PlaneSpinRules Rules = BoardRules.Current.PlaneSpin;

    public override GameInfo Info { get; } = new("plane-spin", BoardText.Get("plane_spin.name"), BoardText.Get("plane_spin.summary"), 2, 4, true);

    protected override void Setup(PlaneSpinState s, GameContext ctx)
    {
        s.Coins = [.. Enumerable.Repeat(Rules.StartCoins, s.Players)];
        s.TapAt = new long[s.Players];
        s.A0 = ctx.Rng.NextDouble() * 360;
        s.T0 = s.Done = ctx.Now;
        s.Speed = Rules.MinSpeed;
        s.AirFrom = ctx.Now;
        s.AirTo = ctx.Now + Rules.StartDelayMs;   // 시작하자마자 잃지 않게
    }

    public static double SeatAngle(PlaneSpinState s, int seat) => seat * 360.0 / s.Players;

    public static double AngleAt(PlaneSpinState s, long time) => Wrap(s.A0 + s.Speed * (time - s.T0));

    private static double Wrap(double a) => (a % 360 + 360) % 360;

    private static bool Flying(PlaneSpinState s, long time) => time >= s.AirFrom && time < s.AirTo;

    protected override IReadOnlyList<int> Turn(PlaneSpinState s) => [.. Enumerable.Range(0, s.Players).Where(i => s.Coins[i] > 0)];

    protected override string? Play(PlaneSpinState s, int seat, GameAction a, GameContext ctx)
    {
        if (a.Type != "tap") return BoardText.Get("common.unknown_action");
        if (s.Coins[seat] <= 0) return BoardText.Get("plane_spin.out_already");
        var at = Math.Clamp(a.Long("at") ?? ctx.Now, Math.Max(s.Done + 1, ctx.Now - Rules.GraceMs), Math.Max(s.Done + 1, ctx.Now));
        if (at < s.TapAt[seat] + Rules.CooldownMs) return BoardText.Get("plane_spin.paddle_not_ready");
        s.TapAt[seat] = at;
        var off = Wrap(AngleAt(s, at) - SeatAngle(s, seat) + 180) - 180;
        if (!Flying(s, at) && Math.Abs(off) <= Rules.Reach) Hit(s, seat, at, 1 - Math.Abs(off) / Rules.Reach, ctx.Rng);
        return null;
    }

    private static void Hit(PlaneSpinState s, int seat, long at, double quality, Random rng)
    {
        s.A0 = AngleAt(s, at);
        s.T0 = at;
        s.Speed = Math.Min(Rules.MaxSpeed, s.Speed * Rules.HitSpeedUp);
        s.AirFrom = at;
        s.AirTo = at + (long)((45 + 230 * quality + rng.Next(-20, 21)) / s.Speed);
        s.LastHit = seat;
        s.LastQuality = (int)Math.Round(quality * 100);
        s.Events++;
    }

    /// <summary>from 뒤로 비행기가 그 각도를 처음 지나는 시각.</summary>
    private static long Crossing(PlaneSpinState s, double angle, long from)
        => from + 1 + (long)(Wrap(angle - AngleAt(s, from + 1)) / s.Speed);

    /// <summary>다음 사건: 코인 자리 통과, 빈자리는 채 앞 통과.</summary>
    private static (long At, int Seat, bool Paddle) NextEvent(PlaneSpinState s)
        => Enumerable.Range(0, s.Players).Where(i => s.Coins[i] > 0).SelectMany(i => s.Away[i]
            ? new[] { (At: Crossing(s, SeatAngle(s, i), s.Done), Seat: i, Paddle: true), (At: Crossing(s, SeatAngle(s, i) + CoinOffset, s.Done), Seat: i, Paddle: false) }
            : [(At: Crossing(s, SeatAngle(s, i) + CoinOffset, s.Done), Seat: i, Paddle: false)]).MinBy(e => e.At);

    protected override long? NextTickCore(PlaneSpinState s) => NextEvent(s).At + Rules.GraceMs;

    protected override void TickCore(PlaneSpinState s, GameContext ctx)
    {
        var before = s.Events;
        while (s.Result is null && NextEvent(s) is var e && e.At + Rules.GraceMs <= ctx.Now)
        {
            s.Done = e.At;
            if (Flying(s, e.At)) continue;
            if (e.Paddle)
            {
                if (ctx.Rng.Next(100) < Rules.AwayHitPercent) Hit(s, e.Seat, e.At, ctx.Rng.NextDouble(), ctx.Rng);
                continue;
            }

            Lose(s, e.Seat, e.At);
        }

        if (s.Events != before) Changed(s, ctx);
    }

    private static void Lose(PlaneSpinState s, int seat, long at)
    {
        s.Coins[seat]--;
        s.LastLoss = seat;
        s.Events++;
        s.A0 = AngleAt(s, at);
        s.T0 = at;
        s.Speed = Math.Max(Rules.MinSpeed, s.Speed * Rules.LossSlowDown);
        s.AirFrom = at;
        s.AirTo = at + (long)(40 / s.Speed);
        s.Say(BoardText.Get("plane_spin.lost_coin", s.Names[seat], s.Coins[seat]));
        if (s.Coins[seat] > 0) return;
        s.OutOrder.Add(seat);
        var alive = Enumerable.Range(0, s.Players).Where(i => s.Coins[i] > 0).ToList();
        if (alive.Count > 1) return;
        var scores = new int[s.Players];
        for (var i = 0; i < s.OutOrder.Count; i++) scores[s.OutOrder[i]] = i;
        scores[alive[0]] = s.Players - 1;
        s.Finish(scores, [alive[0]]);
    }

    protected override void Auto(PlaneSpinState s, int seat, GameContext ctx) { }

    protected override void Changed(PlaneSpinState s, GameContext ctx)
    {
        base.Changed(s, ctx);
        s.Deadline = null;
    }

    protected override object Show(PlaneSpinState s, int seat) => new
    {
        coins = s.Coins,
        a0 = s.A0,
        t0 = s.T0,
        speed = s.Speed,
        airFrom = s.AirFrom,
        airTo = s.AirTo,
        tapAt = s.TapAt,
        lastHit = s.LastHit,
        lastQuality = s.LastQuality,
        lastLoss = s.LastLoss,
        events = s.Events,
        reach = Rules.Reach,
        coinOffset = CoinOffset,
        cooldown = Rules.CooldownMs,
    };
}
