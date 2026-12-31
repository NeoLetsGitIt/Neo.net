namespace Neo.Board.Games;

public enum Role { Sheriff, Deputy, Outlaw, Renegade }

public sealed record ShootoutCard(int Id, string Kind, char Suit, int Rank);

/// <summary>인물: 이름 · 생명 · 능력 설명. 능력은 <see cref="WildShootout"/> 이 Id 로 처리한다.</summary>
public sealed record ShootoutCharacter(string Id, string Name, int Hp, string Ability);

public sealed class Gunman
{
    public Role Role;
    public string Character = "";
    public int Hp;
    public int MaxHp;
    public bool Alive = true;
    public List<int> Hand = [];

    /// <summary>앞에 놓인 카드 (무기 · 술통 · 말 · 조준경 · 감옥 · 다이너마이트).</summary>
    public List<int> Table = [];
}

/// <summary>누군가의 대답을 기다리는 일: shot(회피 필요) · raid(총격 필요) · duel(총격을 번갈아) · store(한 장 고르기) · peek(세 장 중 돌려놓을 한 장).</summary>
public sealed class Ask
{
    public string Kind = "";
    public int Seat;
    public int Source;
    public int Need = 1;
}

public sealed class WildShootoutState : GameState
{
    public Gunman[] Gunmen = [];
    public List<int> Deck = [];
    public List<int> Discard = [];
    public int Turn;

    /// <summary>draw · play · discard</summary>
    public string Phase = "draw";

    public int Shots;
    public List<Ask> Asks = [];

    /// <summary>잡화점에 펼친 카드, 또는 미리 본 세 장.</summary>
    public List<int> Open = [];
}

/// <summary>
/// 황야의 결투: 정체를 숨기고 싸운다. 보안관만 공개. 보안관 · 부관은 무법자와 배신자를 모두, 무법자는 보안관을, 배신자는 마지막까지 혼자 남아야 이긴다.
/// 판정 카드를 뒤집는 술통 · 감옥 · 다이너마이트와, 죽을 피해를 받을 때의 맥주는 서버가 자동으로 쓴다.
/// </summary>
public sealed class WildShootout : BoardGame<WildShootoutState>
{
    public override GameInfo Info { get; } = new("wild-shootout", "황야의 결투", "정체를 숨긴 채 총격전! 보안관·무법자·배신자가 서로를 노립니다.", 4, 7, false);

    private static readonly WildShootoutRules Rules = BoardRules.Current.WildShootout;

    /// <summary>카드 80장. 무늬와 숫자는 고르게 새로 배정했다 (판정 확률은 하트 1/4, 다이너마이트 폭발은 스페이드 2–9).</summary>
    public static IReadOnlyList<ShootoutCard> Cards { get; } =
        [.. Rules.Deck.SelectMany(c => Enumerable.Repeat(c.Key, c.Value)).Select((kind, i) => new ShootoutCard(i, kind, "HSDC"[i % 4], i * 5 % 13 + 2))];

    public static IReadOnlyList<ShootoutCharacter> Characters { get; } =
    [
        new("tough", "흉터 사나이", Rules.Lives["tough"], "피해 1마다 카드 한 장을 뽑습니다."),
        new("gambler", "카드 도박사", Rules.Lives["gambler"], "차례에 두 번째로 뽑은 카드가 빨간색이면 한 장 더 뽑습니다."),
        new("juggler", "양손잡이 곡예사", Rules.Lives["juggler"], "총격과 회피를 서로 바꿔 쓸 수 있습니다."),
        new("avenger", "앙갚음하는 목동", Rules.Lives["avenger"], "나를 다치게 한 사람의 손에서 카드를 가져옵니다."),
        new("pickpocket", "기차역 소매치기", Rules.Lives["pickpocket"], "첫 카드를 다른 사람의 손에서 뽑을 수 있습니다."),
        new("shadow", "술집 그림자", Rules.Lives["shadow"], "언제나 술통이 있는 것으로 칩니다."),
        new("scout", "언덕 위 정찰병", Rules.Lives["scout"], "세 장을 보고 두 장을 고릅니다."),
        new("lucky", "네잎클로버 행운아", Rules.Lives["lucky"], "판정할 때 두 장을 뒤집어 좋은 쪽을 씁니다."),
        new("rider", "모래바람 기수", Rules.Lives["rider"], "다른 사람에게는 거리가 1 더 멀어 보입니다."),
        new("scavenger", "고물 수집가", Rules.Lives["scavenger"], "첫 카드를 버린 더미에서 뽑을 수 있습니다."),
        new("hawkeye", "매의 눈 사냥꾼", Rules.Lives["hawkeye"], "다른 사람이 거리 1만큼 가깝게 보입니다."),
        new("medic", "마을 약초꾼", Rules.Lives["medic"], "카드 두 장을 버리고 생명 1을 회복합니다."),
        new("marksman", "꿰뚫는 명사수", Rules.Lives["marksman"], "내 총격은 회피 두 장이 있어야 피합니다."),
        new("quickhand", "빈손의 마술사", Rules.Lives["quickhand"], "손이 비면 곧바로 한 장을 뽑습니다."),
        new("undertaker", "말 없는 장의사", Rules.Lives["undertaker"], "쓰러진 사람의 카드를 모두 가져갑니다."),
        new("wildfire", "불꽃 난사꾼", Rules.Lives["wildfire"], "한 차례에 총격을 몇 번이든 쓸 수 있습니다."),
    ];

    private static Gunman G(WildShootoutState s, int seat) => s.Gunmen[seat];

    private static bool Is(WildShootoutState s, int seat, string character) => G(s, seat).Character == character;

    private static string KindOf(int card) => Cards[card].Kind;

    private static bool Has(WildShootoutState s, int seat, string kind) => G(s, seat).Table.Any(c => KindOf(c) == kind);

    protected override IReadOnlyList<int> Turn(WildShootoutState s) => [s.Asks.Count > 0 ? s.Asks[0].Seat : s.Turn];

    protected override void Setup(WildShootoutState s, GameContext ctx)
    {
        Role[] roles = [Role.Sheriff, Role.Renegade, Role.Outlaw, Role.Outlaw, Role.Deputy, Role.Outlaw, Role.Deputy];
        var dealt = ctx.Rng.Shuffled(roles.Take(s.Players));
        var characters = ctx.Rng.Shuffled(Characters);
        s.Deck = ctx.Rng.Shuffled(Enumerable.Range(0, Cards.Count));
        s.Gunmen = [.. dealt.Select((role, i) =>
        {
            var hp = characters[i].Hp + (role == Role.Sheriff ? Rules.SheriffExtraLife : 0);
            return new Gunman { Role = role, Character = characters[i].Id, Hp = hp, MaxHp = hp, Hand = [.. Enumerable.Range(0, hp).Select(_ => s.Deck.Pop())] };
        })];
        s.Turn = dealt.IndexOf(Role.Sheriff);
        s.Say($"보안관은 {s.Names[s.Turn]}!");
    }

    private static List<int> Alive(WildShootoutState s) => [.. Enumerable.Range(0, s.Players).Where(i => G(s, i).Alive)];

    private static List<int> Others(WildShootoutState s, int seat)
        => [.. Enumerable.Range(1, s.Players - 1).Select(i => (seat + i) % s.Players).Where(i => G(s, i).Alive)];

    public static int Distance(WildShootoutState s, int from, int to)
    {
        var alive = Alive(s);
        var gap = Math.Abs(alive.IndexOf(from) - alive.IndexOf(to));
        var distance = Math.Min(gap, alive.Count - gap);
        if (Has(s, to, "mustang")) distance++;
        if (Is(s, to, "rider")) distance++;
        if (Has(s, from, "scope")) distance--;
        if (Is(s, from, "hawkeye")) distance--;
        return Math.Max(1, distance);
    }

    public static int Range(WildShootoutState s, int seat)
        => G(s, seat).Table.Select(KindOf).FirstOrDefault(k => k.StartsWith("gun", StringComparison.Ordinal)) is { } gun ? gun[3] - '0' : 1;

    private static bool Unlimited(WildShootoutState s, int seat) => Is(s, seat, "wildfire") || Has(s, seat, "gun1");

    private static bool ActsAs(WildShootoutState s, int seat, int card, string kind)
        => KindOf(card) == kind || (Is(s, seat, "juggler") && (kind is "fire" or "missed") && (KindOf(card) is "fire" or "missed"));

    private static int? DrawOne(WildShootoutState s, GameContext ctx)
    {
        if (s.Deck.Count == 0)
        {
            if (s.Discard.Count == 0) return null;
            s.Deck = ctx.Rng.Shuffled(s.Discard);
            s.Discard = [];
        }

        return s.Deck.Pop();
    }

    private static void Give(WildShootoutState s, int seat, int count, GameContext ctx)
    {
        for (var i = 0; i < count; i++) if (DrawOne(s, ctx) is { } card) G(s, seat).Hand.Add(card);
    }

    /// <summary>판정 카드를 뒤집는다. 행운아는 두 장 중 좋은 쪽.</summary>
    private static bool Flip(WildShootoutState s, int seat, Func<ShootoutCard, bool> good, string what, GameContext ctx)
    {
        var ok = false;
        for (var i = 0; i < (Is(s, seat, "lucky") ? 2 : 1); i++)
        {
            if (DrawOne(s, ctx) is not { } card) break;
            s.Discard.Add(card);
            ok |= good(Cards[card]);
        }

        s.Say($"{s.Names[seat]} — {what} 판정: {(ok ? "성공" : "실패")}");
        return ok;
    }

    protected override string? Play(WildShootoutState s, int seat, GameAction a, GameContext ctx)
    {
        if (Turn(s)[0] != seat) return "내 차례가 아닙니다.";
        var error = s.Asks.Count > 0 ? Answer(s, seat, a, ctx) : Act(s, seat, a, ctx);
        if (error is null) Settle(s, ctx);
        return error;
    }

    private static string? Answer(WildShootoutState s, int seat, GameAction a, GameContext ctx)
    {
        var ask = s.Asks[0];
        if (ask.Kind is "store" or "peek")
        {
            var pick = a.Need("card");
            if (a.Type != "pick" || !s.Open.Contains(pick)) return "펼쳐진 카드에서 고르세요.";
            Pick(s, ask, pick);
            return null;
        }

        if (a.Type == "take")
        {
            s.Asks.RemoveAt(0);
            Hurt(s, seat, 1, ask.Source, ctx);
            return null;
        }

        var card = a.Need("card");
        if (a.Type != "respond" || !G(s, seat).Hand.Contains(card)) return "손에 있는 카드로 대응하거나 피해를 받으세요.";
        if (!ActsAs(s, seat, card, Wanted(ask))) return ask.Kind == "shot" ? "회피 카드가 필요합니다." : "총격 카드가 필요합니다.";
        Respond(s, ask, card);
        return null;
    }

    private static string Wanted(Ask ask) => ask.Kind == "shot" ? "missed" : "fire";

    private static void Respond(WildShootoutState s, Ask ask, int card)
    {
        G(s, ask.Seat).Hand.Remove(card);
        s.Discard.Add(card);
        s.Say($"{s.Names[ask.Seat]} — {(ask.Kind == "shot" ? "회피!" : "총격으로 맞대응")}");
        if (ask.Kind == "duel") (ask.Seat, ask.Source) = (ask.Source, ask.Seat);
        else if (--ask.Need <= 0) s.Asks.RemoveAt(0);
    }

    private static void Pick(WildShootoutState s, Ask ask, int card)
    {
        s.Open.Remove(card);
        s.Asks.RemoveAt(0);
        if (ask.Kind == "peek")
        {
            G(s, ask.Seat).Hand.AddRange(s.Open);
            s.Open.Clear();
            s.Deck.Add(card);
            return;
        }

        G(s, ask.Seat).Hand.Add(card);
        s.Say($"{s.Names[ask.Seat]} — 잡화점에서 {CardName(card)}");
        if (s.Asks.Count > 0 || s.Open.Count == 0) return;
        s.Discard.AddRange(s.Open);
        s.Open.Clear();
    }

    private static string? Act(WildShootoutState s, int seat, GameAction a, GameContext ctx)
    {
        var me = G(s, seat);
        switch (a.Type)
        {
            case "draw":
                if (s.Phase != "draw") return "이미 뽑았습니다.";
                return DrawPhase(s, seat, a.Text("from"), a.Int("target"), ctx);
            case "play":
                if (s.Phase != "play") return "먼저 카드를 뽑으세요.";
                var card = a.Need("card");
                return me.Hand.Contains(card) ? PlayCard(s, seat, card, a.Int("target"), a.Int("pick"), ctx) : "손에 없는 카드입니다.";
            case "heal":
                if (s.Phase != "play" || !Is(s, seat, "medic")) return "지금은 쓸 수 없는 능력입니다.";
                var pair = a.Ints("cards");
                if (pair.Length != 2 || pair[0] == pair[1] || pair.Any(c => !me.Hand.Contains(c))) return "버릴 카드 두 장을 고르세요.";
                if (me.Hp >= me.MaxHp) return "이미 생명이 가득합니다.";
                me.Hand.RemoveAll(pair.Contains);
                s.Discard.AddRange(pair);
                me.Hp++;
                s.Say($"{s.Names[seat]} — 카드 두 장으로 생명 회복");
                return null;
            case "end":
                if (s.Phase == "draw") return "먼저 카드를 뽑으세요.";
                if (me.Hand.Count > me.Hp) { s.Phase = "discard"; return null; }
                NextTurn(s, ctx);
                return null;
            case "discard":
                var cards = a.Ints("cards");
                if (s.Phase != "discard") return "지금은 버리지 않습니다.";
                if (cards.Distinct().Count() != cards.Length || cards.Any(c => !me.Hand.Contains(c)) || me.Hand.Count - cards.Length != Math.Max(0, me.Hp))
                    return $"생명만큼({me.Hp}장) 남기고 버리세요.";
                DiscardAndEnd(s, seat, cards, ctx);
                return null;
            default: return "알 수 없는 행동입니다.";
        }
    }

    private static void DiscardAndEnd(WildShootoutState s, int seat, int[] cards, GameContext ctx)
    {
        G(s, seat).Hand.RemoveAll(cards.Contains);
        s.Discard.AddRange(cards);
        NextTurn(s, ctx);
    }

    private static string? DrawPhase(WildShootoutState s, int seat, string? from, int? target, GameContext ctx)
    {
        var me = G(s, seat);
        if (from == "player")
        {
            if (!Is(s, seat, "pickpocket")) return "그 능력이 없습니다.";
            if (target is not { } t || t < 0 || t >= s.Players || t == seat || !G(s, t).Alive || G(s, t).Hand.Count == 0) return "카드가 있는 사람을 고르세요.";
            StealRandom(s, t, seat, ctx);
            Give(s, seat, 1, ctx);
        }
        else if (from == "discard")
        {
            if (!Is(s, seat, "scavenger") || s.Discard.Count == 0) return "버린 더미에서 뽑을 수 없습니다.";
            me.Hand.Add(s.Discard.Pop());
            Give(s, seat, 1, ctx);
        }
        else if (Is(s, seat, "scout"))
        {
            for (var i = 0; i < 3; i++) if (DrawOne(s, ctx) is { } card) s.Open.Add(card);
            if (s.Open.Count == 3) s.Asks.Add(new Ask { Kind = "peek", Seat = seat, Source = seat });
            else { me.Hand.AddRange(s.Open); s.Open.Clear(); }
        }
        else
        {
            Give(s, seat, Rules.DrawCards, ctx);
            if (Is(s, seat, "gambler") && me.Hand.Count > 0 && (Cards[me.Hand[^1]].Suit is 'H' or 'D')) Give(s, seat, 1, ctx);
        }

        s.Phase = "play";
        return null;
    }

    private static void StealRandom(WildShootoutState s, int from, int to, GameContext ctx)
    {
        var card = ctx.Rng.Pick(G(s, from).Hand);
        G(s, from).Hand.Remove(card);
        G(s, to).Hand.Add(card);
    }

    private static bool NeedsTarget(string kind) => kind is "fire" or "steal" or "drop" or "duel" or "jail";

    /// <summary>이 카드를 지금 낼 수 없는 까닭 (낼 수 있으면 null).</summary>
    public static string? PlayError(WildShootoutState s, int seat, int card, int? target)
    {
        var me = G(s, seat);
        var kind = KindOf(card);
        if (kind == "missed") { if (!Is(s, seat, "juggler")) return "회피는 총격을 받았을 때 씁니다."; kind = "fire"; }
        if (NeedsTarget(kind))
        {
            if (target is not { } t || t < 0 || t >= s.Players || t == seat || !G(s, t).Alive) return "대상을 고르세요.";
            var distance = Distance(s, seat, t);
            switch (kind)
            {
                case "fire" when s.Shots > 0 && !Unlimited(s, seat): return "총격은 한 차례에 한 번입니다.";
                case "fire" when distance > Range(s, seat): return $"너무 멉니다 (거리 {distance}, 사거리 {Range(s, seat)}).";
                case "steal" when distance > 1: return "거리 1인 사람에게만 쓸 수 있습니다.";
                case "steal" or "drop" when G(s, t).Hand.Count + G(s, t).Table.Count == 0: return "가져올 카드가 없습니다.";
                case "jail" when G(s, t).Role == Role.Sheriff: return "보안관은 가둘 수 없습니다.";
                case "jail" when Has(s, t, "jail"): return "이미 감옥에 있습니다.";
            }
        }

        if (kind == "beer" && (me.Hp >= me.MaxHp || Alive(s).Count == 2)) return me.Hp >= me.MaxHp ? "이미 생명이 가득합니다." : "둘만 남으면 맥주는 효과가 없습니다.";
        return (kind is "barrel" or "mustang" or "scope" or "dynamite") && Has(s, seat, kind) ? "이미 놓여 있습니다." : null;
    }

    private static string? PlayCard(WildShootoutState s, int seat, int card, int? target, int? pick, GameContext ctx)
    {
        if (PlayError(s, seat, card, target) is { } error) return error;
        var me = G(s, seat);
        var kind = KindOf(card) == "missed" ? "fire" : KindOf(card);
        var to = target ?? -1;
        if ((kind is "steal" or "drop") && pick is { } wanted && !G(s, to).Table.Contains(wanted)) return "그 카드는 거기 없습니다.";

        me.Hand.Remove(card);
        s.Say($"{s.Names[seat]} — {CardName(card)}{(NeedsTarget(kind) ? $" → {s.Names[to]}" : "")}");
        if (kind is "barrel" or "mustang" or "scope" or "dynamite" || kind.StartsWith("gun", StringComparison.Ordinal))
        {
            if (kind.StartsWith("gun", StringComparison.Ordinal))
            {
                s.Discard.AddRange(me.Table.Where(c => KindOf(c).StartsWith("gun", StringComparison.Ordinal)));
                me.Table.RemoveAll(c => KindOf(c).StartsWith("gun", StringComparison.Ordinal));
            }

            me.Table.Add(card);
            return null;
        }

        if (kind == "jail") { G(s, to).Table.Add(card); return null; }

        s.Discard.Add(card);
        switch (kind)
        {
            case "fire":
                s.Shots++;
                Shoot(s, seat, to, Is(s, seat, "marksman") ? 2 : 1, ctx);
                break;
            case "gatling": foreach (var other in Others(s, seat)) Shoot(s, seat, other, 1, ctx); break;
            case "raid": foreach (var other in Others(s, seat)) s.Asks.Add(new Ask { Kind = "raid", Seat = other, Source = seat }); break;
            case "duel": s.Asks.Add(new Ask { Kind = "duel", Seat = to, Source = seat }); break;
            case "beer": me.Hp++; break;
            case "saloon": foreach (var i in Alive(s)) G(s, i).Hp = Math.Min(G(s, i).MaxHp, G(s, i).Hp + 1); break;
            case "stage": Give(s, seat, Rules.StageCards, ctx); break;
            case "bank": Give(s, seat, Rules.BankCards, ctx); break;
            case "store":
                List<int> order = [seat, .. Others(s, seat)];
                foreach (var _ in order) if (DrawOne(s, ctx) is { } open) s.Open.Add(open);
                s.Asks.AddRange(order.Take(s.Open.Count).Select(i => new Ask { Kind = "store", Seat = i, Source = seat }));
                break;
            case "steal" or "drop":
                if (pick is not { } taken) taken = G(s, to).Hand.Count > 0 ? ctx.Rng.Pick(G(s, to).Hand) : ctx.Rng.Pick(G(s, to).Table);
                G(s, to).Hand.Remove(taken);
                G(s, to).Table.Remove(taken);
                if (kind == "steal") me.Hand.Add(taken);
                else { s.Discard.Add(taken); s.Say($"{s.Names[to]} — {CardName(taken)} 버림"); }
                break;
        }

        return null;
    }

    private static void Shoot(WildShootoutState s, int source, int target, int need, GameContext ctx)
    {
        var barrels = (Is(s, target, "shadow") ? 1 : 0) + (Has(s, target, "barrel") ? 1 : 0);
        for (var i = 0; i < barrels && need > 0; i++) if (Flip(s, target, c => c.Suit == 'H', "술통", ctx)) need--;
        if (need > 0) s.Asks.Add(new Ask { Kind = "shot", Seat = target, Source = source, Need = need });
    }

    /// <summary>피해. source 가 -1 이면 다이너마이트.</summary>
    private static void Hurt(WildShootoutState s, int seat, int amount, int source, GameContext ctx)
    {
        var me = G(s, seat);
        me.Hp -= amount;
        s.Say($"{s.Names[seat]} — 피해 {amount} (생명 {Math.Max(0, me.Hp)})");
        while (me.Hp <= 0 && Alive(s).Count > 2 && me.Hand.Cast<int?>().FirstOrDefault(c => KindOf(c!.Value) == "beer") is { } beer)
        {
            me.Hand.Remove(beer);
            s.Discard.Add(beer);
            me.Hp++;
            s.Say($"{s.Names[seat]} — 맥주로 버팁니다!");
        }

        if (me.Hp <= 0) { Die(s, seat, source, ctx); return; }
        if (Is(s, seat, "tough")) Give(s, seat, amount, ctx);
        if (Is(s, seat, "avenger") && source >= 0 && source != seat && G(s, source).Hand.Count > 0) StealRandom(s, source, seat, ctx);
    }

    private static void Die(WildShootoutState s, int seat, int killer, GameContext ctx)
    {
        var me = G(s, seat);
        me.Alive = false;
        me.Hp = 0;
        s.Asks.RemoveAll(q => q.Seat == seat);
        s.Say($"{s.Names[seat]} 쓰러짐 — 정체는 {RoleName(me.Role)}!");
        var heir = Alive(s).Where(i => Is(s, i, "undertaker")).Select(i => (int?)i).FirstOrDefault();
        (heir is { } h ? G(s, h).Hand : s.Discard).AddRange(me.Hand.Concat(me.Table));
        me.Hand.Clear();
        me.Table.Clear();

        if (CheckWin(s) || killer < 0 || killer == seat || !G(s, killer).Alive) return;
        if (me.Role == Role.Outlaw) Give(s, killer, Rules.OutlawReward, ctx);
        else if (me.Role == Role.Deputy && G(s, killer).Role == Role.Sheriff)
        {
            s.Say($"{s.Names[killer]} — 부관을 쏘아 카드를 모두 버립니다.");
            s.Discard.AddRange(G(s, killer).Hand.Concat(G(s, killer).Table));
            G(s, killer).Hand.Clear();
            G(s, killer).Table.Clear();
        }
    }

    private static bool CheckWin(WildShootoutState s)
    {
        var alive = Alive(s);
        Role[]? side = null;
        if (alive.All(i => G(s, i).Role != Role.Sheriff)) side = alive.Count == 1 && G(s, alive[0]).Role == Role.Renegade ? [Role.Renegade] : [Role.Outlaw];
        else if (alive.All(i => G(s, i).Role is Role.Sheriff or Role.Deputy)) side = [Role.Sheriff, Role.Deputy];
        if (side is null) return false;
        s.Asks.Clear();
        int[] winners = [.. Enumerable.Range(0, s.Players).Where(i => side.Contains(G(s, i).Role))];
        s.Finish([.. Enumerable.Range(0, s.Players).Select(i => winners.Contains(i) ? 1 : 0)], winners);
        return true;
    }

    /// <summary>행동 하나가 끝난 뒤: 빈손 능력, 차례 주인이 쓰러졌으면 다음 사람.</summary>
    private static void Settle(WildShootoutState s, GameContext ctx)
    {
        if (s.Result is not null) return;
        foreach (var i in Alive(s)) if (Is(s, i, "quickhand") && G(s, i).Hand.Count == 0) Give(s, i, 1, ctx);
        if (s.Asks.Count == 0 && !G(s, s.Turn).Alive) NextTurn(s, ctx);
    }

    private static void NextTurn(WildShootoutState s, GameContext ctx)
    {
        while (s.Result is null)
        {
            s.Turn = Others(s, s.Turn)[0];
            s.Shots = 0;
            s.Phase = "draw";
            var me = G(s, s.Turn);
            if (me.Table.Cast<int?>().FirstOrDefault(c => KindOf(c!.Value) == "dynamite") is { } dynamite)
            {
                me.Table.Remove(dynamite);
                if (Flip(s, s.Turn, c => !(c.Suit == 'S' && c.Rank <= 9), "다이너마이트", ctx))
                {
                    var next = Others(s, s.Turn).Select(i => (int?)i).FirstOrDefault(i => !Has(s, i!.Value, "dynamite")) ?? s.Turn;
                    G(s, next).Table.Add(dynamite);
                }
                else
                {
                    s.Discard.Add(dynamite);
                    s.Say("쾅! 다이너마이트가 터졌습니다.");
                    Hurt(s, s.Turn, Rules.DynamiteDamage, -1, ctx);
                    if (s.Result is not null) return;
                    if (!me.Alive) continue;
                }
            }

            if (me.Table.Cast<int?>().FirstOrDefault(c => KindOf(c!.Value) == "jail") is not { } jail) return;
            me.Table.Remove(jail);
            s.Discard.Add(jail);
            if (Flip(s, s.Turn, c => c.Suit == 'H', "감옥 탈출", ctx)) return;
        }
    }

    protected override void Auto(WildShootoutState s, int seat, GameContext ctx)
    {
        AutoStep(s, seat, ctx);
        Settle(s, ctx);
    }

    private static void AutoStep(WildShootoutState s, int seat, GameContext ctx)
    {
        var me = G(s, seat);
        if (s.Asks.Count > 0)
        {
            var ask = s.Asks[0];
            if (ask.Kind is "store" or "peek") { Pick(s, ask, ctx.Rng.Pick(s.Open)); return; }
            if (me.Hand.Where(c => ActsAs(s, seat, c, Wanted(ask))).Select(c => (int?)c).FirstOrDefault() is { } answer) { Respond(s, ask, answer); return; }
            s.Asks.RemoveAt(0);
            Hurt(s, seat, 1, ask.Source, ctx);
            return;
        }

        if (s.Phase == "draw") { DrawPhase(s, seat, null, null, ctx); return; }
        if (s.Phase == "play")
        {
            foreach (var card in me.Hand.OrderBy(c => KindOf(c) == "fire").ToList())
            {
                if (KindOf(card) is "missed" or "saloon" || (KindOf(card).StartsWith("gun", StringComparison.Ordinal) && Range(s, seat) > 1)) continue;
                var target = NeedsTarget(KindOf(card)) ? Enemies(s, seat).Select(i => (int?)i).FirstOrDefault(i => PlayError(s, seat, card, i) is null) : null;
                if (PlayError(s, seat, card, target) is not null) continue;
                PlayCard(s, seat, card, target, null, ctx);
                return;
            }
        }

        DiscardAndEnd(s, seat, [.. me.Hand.OrderBy(c => KindOf(c) is "missed" or "beer" or "fire").Take(Math.Max(0, me.Hand.Count - me.Hp))], ctx);
    }

    /// <summary>자동 진행이 노릴 상대 — 자기가 아는 정보(내 역할과 보안관)만 쓴다.</summary>
    private static IEnumerable<int> Enemies(WildShootoutState s, int seat)
    {
        var role = G(s, seat).Role;
        return Others(s, seat)
            .Where(i => G(s, i).Role != Role.Sheriff || role == Role.Outlaw || (role == Role.Renegade && Alive(s).Count == 2))
            .OrderByDescending(i => role == Role.Outlaw && G(s, i).Role == Role.Sheriff);
    }

    public static string RoleName(Role role) => role switch { Role.Sheriff => "보안관", Role.Deputy => "부관", Role.Outlaw => "무법자", _ => "배신자" };

    public static string CardName(int card) => KindOf(card) switch
    {
        "fire" => "총격", "missed" => "회피", "beer" => "맥주", "saloon" => "술집 한턱", "stage" => "역마차", "bank" => "은행 마차", "store" => "잡화점",
        "steal" => "강탈", "drop" => "떨구기", "duel" => "결투", "raid" => "습격", "gatling" => "기관총", "barrel" => "술통", "mustang" => "야생마",
        "scope" => "조준경", "jail" => "감옥", "dynamite" => "다이너마이트", "gun1" => "연발 권총", "gun2" => "긴 권총", "gun3" => "소총", "gun4" => "기병총", _ => "저격총",
    };

    private static object View(int card) => new { id = card, kind = KindOf(card), name = CardName(card), suit = Cards[card].Suit.ToString(), rank = Cards[card].Rank };

    protected override object Show(WildShootoutState s, int seat)
    {
        var myTurn = seat >= 0 && s.Asks.Count == 0 && s.Turn == seat && s.Phase == "play" && s.Result is null;
        var ask = s.Asks.FirstOrDefault();
        return new
        {
            players = s.Gunmen.Select((g, i) => new
            {
                character = Characters.First(c => c.Id == g.Character),
                hp = g.Hp,
                maxHp = g.MaxHp,
                alive = g.Alive,
                role = i == seat || !g.Alive || g.Role == Role.Sheriff || s.Result is not null ? g.Role.ToString() : null,
                hand = g.Hand.Count,
                table = g.Table.Select(View),
                distance = seat >= 0 && i != seat && g.Alive && G(s, seat).Alive ? Distance(s, seat, i) : 0,
                range = Range(s, i),
            }),
            hand = (seat < 0 ? [] : G(s, seat).Hand).Select(c => new
            {
                id = c,
                kind = KindOf(c),
                name = CardName(c),
                suit = Cards[c].Suit.ToString(),
                rank = Cards[c].Rank,
                needsTarget = NeedsTarget(KindOf(c)) || KindOf(c) == "missed",
                targets = myTurn ? Others(s, seat).Where(i => PlayError(s, seat, c, i) is null).ToArray() : [],
                playable = myTurn && (NeedsTarget(KindOf(c)) || KindOf(c) == "missed" ? Others(s, seat).Any(i => PlayError(s, seat, c, i) is null) : PlayError(s, seat, c, null) is null),
                answers = ask is not null && ask.Seat == seat && (ask.Kind is "shot" or "raid" or "duel") && ActsAs(s, seat, c, Wanted(ask)),
            }),
            ask = ask is null ? null : new { kind = ask.Kind, seat = ask.Seat, source = ask.Source, need = ask.Need },
            open = ask is null || (ask.Kind == "peek" && ask.Seat != seat) ? [] : s.Open.Select(View),
            turn = s.Turn,
            phase = s.Phase,
            deck = s.Deck.Count,
            discard = s.Discard.Count > 0 ? View(s.Discard[^1]) : null,
        };
    }
}
