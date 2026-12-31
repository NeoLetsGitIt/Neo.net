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
    public override GameInfo Info => new("wild-shootout", BoardText.Get("wild_shootout.name"), BoardText.Get("wild_shootout.summary"), 4, 7, false);

    private static WildShootoutRules Rules => BoardRules.Current.WildShootout;

    /// <summary>카드 80장. 무늬와 숫자는 고르게 새로 배정했다 (판정 확률은 하트 1/4, 다이너마이트 폭발은 스페이드 2–9).</summary>
    private static readonly Derived<IReadOnlyList<ShootoutCard>> CardsNow = new(() =>
        [.. Rules.Deck.SelectMany(c => Enumerable.Repeat(c.Key, c.Value)).Select((kind, i) => new ShootoutCard(i, kind, "HSDC"[i % 4], i * 5 % 13 + 2))]);
    public static IReadOnlyList<ShootoutCard> Cards => CardsNow.Value;

    private static readonly Derived<IReadOnlyList<ShootoutCharacter>> CharactersNow = new(() =>
    [
        new("tough", BoardText.Get("wild_shootout.tough"), Rules.Lives["tough"], BoardText.Get("wild_shootout.tough_about")),
        new("gambler", BoardText.Get("wild_shootout.gambler"), Rules.Lives["gambler"], BoardText.Get("wild_shootout.gambler_about")),
        new("juggler", BoardText.Get("wild_shootout.juggler"), Rules.Lives["juggler"], BoardText.Get("wild_shootout.juggler_about")),
        new("avenger", BoardText.Get("wild_shootout.avenger"), Rules.Lives["avenger"], BoardText.Get("wild_shootout.avenger_about")),
        new("pickpocket", BoardText.Get("wild_shootout.pickpocket"), Rules.Lives["pickpocket"], BoardText.Get("wild_shootout.pickpocket_about")),
        new("shadow", BoardText.Get("wild_shootout.shadow"), Rules.Lives["shadow"], BoardText.Get("wild_shootout.shadow_about")),
        new("scout", BoardText.Get("wild_shootout.scout"), Rules.Lives["scout"], BoardText.Get("wild_shootout.scout_about")),
        new("lucky", BoardText.Get("wild_shootout.lucky"), Rules.Lives["lucky"], BoardText.Get("wild_shootout.lucky_about")),
        new("rider", BoardText.Get("wild_shootout.rider"), Rules.Lives["rider"], BoardText.Get("wild_shootout.rider_about")),
        new("scavenger", BoardText.Get("wild_shootout.scavenger"), Rules.Lives["scavenger"], BoardText.Get("wild_shootout.scavenger_about")),
        new("hawkeye", BoardText.Get("wild_shootout.hawkeye"), Rules.Lives["hawkeye"], BoardText.Get("wild_shootout.hawkeye_about")),
        new("medic", BoardText.Get("wild_shootout.medic"), Rules.Lives["medic"], BoardText.Get("wild_shootout.medic_about")),
        new("marksman", BoardText.Get("wild_shootout.marksman"), Rules.Lives["marksman"], BoardText.Get("wild_shootout.marksman_about")),
        new("quickhand", BoardText.Get("wild_shootout.quickhand"), Rules.Lives["quickhand"], BoardText.Get("wild_shootout.quickhand_about")),
        new("undertaker", BoardText.Get("wild_shootout.undertaker"), Rules.Lives["undertaker"], BoardText.Get("wild_shootout.undertaker_about")),
        new("wildfire", BoardText.Get("wild_shootout.wildfire"), Rules.Lives["wildfire"], BoardText.Get("wild_shootout.wildfire_about")),
    ]);
    public static IReadOnlyList<ShootoutCharacter> Characters => CharactersNow.Value;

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
        s.Say(BoardText.Get("wild_shootout.sheriff_is", s.Names[s.Turn]));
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

        s.Say(BoardText.Get("wild_shootout.flipped", s.Names[seat], what, ok ? BoardText.Get("wild_shootout.flip_success") : BoardText.Get("wild_shootout.flip_fail")));
        return ok;
    }

    protected override string? Play(WildShootoutState s, int seat, GameAction a, GameContext ctx)
    {
        if (Turn(s)[0] != seat) return BoardText.Get("common.not_your_turn");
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
            if (a.Type != "pick" || !s.Open.Contains(pick)) return BoardText.Get("wild_shootout.choose_open");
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
        if (a.Type != "respond" || !G(s, seat).Hand.Contains(card)) return BoardText.Get("wild_shootout.respond");
        if (!ActsAs(s, seat, card, Wanted(ask))) return ask.Kind == "shot" ? BoardText.Get("wild_shootout.need_missed") : BoardText.Get("wild_shootout.need_fire");
        Respond(s, ask, card);
        return null;
    }

    private static string Wanted(Ask ask) => ask.Kind == "shot" ? "missed" : "fire";

    private static void Respond(WildShootoutState s, Ask ask, int card)
    {
        G(s, ask.Seat).Hand.Remove(card);
        s.Discard.Add(card);
        s.Say($"{s.Names[ask.Seat]} — {(ask.Kind == "shot" ? BoardText.Get("wild_shootout.dodged") : BoardText.Get("wild_shootout.fired_back"))}");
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
        s.Say(BoardText.Get("wild_shootout.store_took", s.Names[ask.Seat], CardName(card)));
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
                if (s.Phase != "draw") return BoardText.Get("wild_shootout.already_drew");
                return DrawPhase(s, seat, a.Text("from"), a.Int("target"), ctx);
            case "play":
                if (s.Phase != "play") return BoardText.Get("wild_shootout.draw_first");
                var card = a.Need("card");
                return me.Hand.Contains(card) ? PlayCard(s, seat, card, a.Int("target"), a.Int("pick"), ctx) : BoardText.Get("wild_shootout.not_in_hand");
            case "heal":
                if (s.Phase != "play" || !Is(s, seat, "medic")) return BoardText.Get("wild_shootout.ability_not_now");
                var pair = a.Ints("cards");
                if (pair.Length != 2 || pair[0] == pair[1] || pair.Any(c => !me.Hand.Contains(c))) return BoardText.Get("wild_shootout.choose_two_discard");
                if (me.Hp >= me.MaxHp) return BoardText.Get("wild_shootout.life_full");
                me.Hand.RemoveAll(pair.Contains);
                s.Discard.AddRange(pair);
                me.Hp++;
                s.Say(BoardText.Get("wild_shootout.medic_healed", s.Names[seat]));
                return null;
            case "end":
                if (s.Phase == "draw") return BoardText.Get("wild_shootout.draw_first");
                if (me.Hand.Count > me.Hp) { s.Phase = "discard"; return null; }
                NextTurn(s, ctx);
                return null;
            case "discard":
                var cards = a.Ints("cards");
                if (s.Phase != "discard") return BoardText.Get("wild_shootout.no_discard_now");
                if (cards.Distinct().Count() != cards.Length || cards.Any(c => !me.Hand.Contains(c)) || me.Hand.Count - cards.Length != Math.Max(0, me.Hp))
                    return BoardText.Get("wild_shootout.discard_down_to", me.Hp);
                DiscardAndEnd(s, seat, cards, ctx);
                return null;
            default: return BoardText.Get("common.unknown_action");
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
            if (!Is(s, seat, "pickpocket")) return BoardText.Get("wild_shootout.no_ability");
            if (target is not { } t || t < 0 || t >= s.Players || t == seat || !G(s, t).Alive || G(s, t).Hand.Count == 0) return BoardText.Get("wild_shootout.choose_with_cards");
            StealRandom(s, t, seat, ctx);
            Give(s, seat, 1, ctx);
        }
        else if (from == "discard")
        {
            if (!Is(s, seat, "scavenger") || s.Discard.Count == 0) return BoardText.Get("wild_shootout.discard_empty");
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
        if (kind == "missed") { if (!Is(s, seat, "juggler")) return BoardText.Get("wild_shootout.missed_only_reply"); kind = "fire"; }
        if (NeedsTarget(kind))
        {
            if (target is not { } t || t < 0 || t >= s.Players || t == seat || !G(s, t).Alive) return BoardText.Get("wild_shootout.choose_target");
            var distance = Distance(s, seat, t);
            switch (kind)
            {
                case "fire" when s.Shots > 0 && !Unlimited(s, seat): return BoardText.Get("wild_shootout.fire_once");
                case "fire" when distance > Range(s, seat): return BoardText.Get("wild_shootout.too_far", distance, Range(s, seat));
                case "steal" when distance > 1: return BoardText.Get("wild_shootout.only_near");
                case "steal" or "drop" when G(s, t).Hand.Count + G(s, t).Table.Count == 0: return BoardText.Get("wild_shootout.nothing_to_take");
                case "jail" when G(s, t).Role == Role.Sheriff: return BoardText.Get("wild_shootout.no_jail_sheriff");
                case "jail" when Has(s, t, "jail"): return BoardText.Get("wild_shootout.already_jailed");
            }
        }

        if (kind == "beer" && (me.Hp >= me.MaxHp || Alive(s).Count == 2)) return me.Hp >= me.MaxHp ? BoardText.Get("wild_shootout.life_full") : BoardText.Get("wild_shootout.beer_two_left");
        return (kind is "barrel" or "mustang" or "scope" or "dynamite") && Has(s, seat, kind) ? BoardText.Get("wild_shootout.already_placed") : null;
    }

    private static string? PlayCard(WildShootoutState s, int seat, int card, int? target, int? pick, GameContext ctx)
    {
        if (PlayError(s, seat, card, target) is { } error) return error;
        var me = G(s, seat);
        var kind = KindOf(card) == "missed" ? "fire" : KindOf(card);
        var to = target ?? -1;
        if ((kind is "steal" or "drop") && pick is { } wanted && !G(s, to).Table.Contains(wanted)) return BoardText.Get("wild_shootout.card_not_there");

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
                else { s.Discard.Add(taken); s.Say(BoardText.Get("wild_shootout.discarded", s.Names[to], CardName(taken))); }
                break;
        }

        return null;
    }

    private static void Shoot(WildShootoutState s, int source, int target, int need, GameContext ctx)
    {
        var barrels = (Is(s, target, "shadow") ? 1 : 0) + (Has(s, target, "barrel") ? 1 : 0);
        for (var i = 0; i < barrels && need > 0; i++) if (Flip(s, target, c => c.Suit == 'H', BoardText.Get("wild_shootout.barrel"), ctx)) need--;
        if (need > 0) s.Asks.Add(new Ask { Kind = "shot", Seat = target, Source = source, Need = need });
    }

    /// <summary>피해. source 가 -1 이면 다이너마이트.</summary>
    private static void Hurt(WildShootoutState s, int seat, int amount, int source, GameContext ctx)
    {
        var me = G(s, seat);
        me.Hp -= amount;
        s.Say(BoardText.Get("wild_shootout.hurt", s.Names[seat], amount, Math.Max(0, me.Hp)));
        while (me.Hp <= 0 && Alive(s).Count > 2 && me.Hand.Cast<int?>().FirstOrDefault(c => KindOf(c!.Value) == "beer") is { } beer)
        {
            me.Hand.Remove(beer);
            s.Discard.Add(beer);
            me.Hp++;
            s.Say(BoardText.Get("wild_shootout.beer_saved", s.Names[seat]));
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
        s.Say(BoardText.Get("wild_shootout.fell", s.Names[seat], RoleName(me.Role)));
        var heir = Alive(s).Where(i => Is(s, i, "undertaker")).Select(i => (int?)i).FirstOrDefault();
        (heir is { } h ? G(s, h).Hand : s.Discard).AddRange(me.Hand.Concat(me.Table));
        me.Hand.Clear();
        me.Table.Clear();

        if (CheckWin(s) || killer < 0 || killer == seat || !G(s, killer).Alive) return;
        if (me.Role == Role.Outlaw) Give(s, killer, Rules.OutlawReward, ctx);
        else if (me.Role == Role.Deputy && G(s, killer).Role == Role.Sheriff)
        {
            s.Say(BoardText.Get("wild_shootout.shot_deputy", s.Names[killer]));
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
                if (Flip(s, s.Turn, c => !(c.Suit == 'S' && c.Rank <= 9), BoardText.Get("wild_shootout.dynamite"), ctx))
                {
                    var next = Others(s, s.Turn).Select(i => (int?)i).FirstOrDefault(i => !Has(s, i!.Value, "dynamite")) ?? s.Turn;
                    G(s, next).Table.Add(dynamite);
                }
                else
                {
                    s.Discard.Add(dynamite);
                    s.Say(BoardText.Get("wild_shootout.exploded"));
                    Hurt(s, s.Turn, Rules.DynamiteDamage, -1, ctx);
                    if (s.Result is not null) return;
                    if (!me.Alive) continue;
                }
            }

            if (me.Table.Cast<int?>().FirstOrDefault(c => KindOf(c!.Value) == "jail") is not { } jail) return;
            me.Table.Remove(jail);
            s.Discard.Add(jail);
            if (Flip(s, s.Turn, c => c.Suit == 'H', BoardText.Get("wild_shootout.jail_escape"), ctx)) return;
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

    public static string RoleName(Role role) => role switch { Role.Sheriff => BoardText.Get("wild_shootout.sheriff"), Role.Deputy => BoardText.Get("wild_shootout.deputy"), Role.Outlaw => BoardText.Get("wild_shootout.outlaw"), _ => BoardText.Get("wild_shootout.renegade") };

    public static string CardName(int card) => KindOf(card) switch
    {
        "fire" => BoardText.Get("wild_shootout.fire"), "missed" => BoardText.Get("wild_shootout.missed"), "beer" => BoardText.Get("wild_shootout.beer"), "saloon" => BoardText.Get("wild_shootout.saloon"), "stage" => BoardText.Get("wild_shootout.stage"), "bank" => BoardText.Get("wild_shootout.bank"), "store" => BoardText.Get("wild_shootout.store"),
        "steal" => BoardText.Get("wild_shootout.steal"), "drop" => BoardText.Get("wild_shootout.drop"), "duel" => BoardText.Get("wild_shootout.duel"), "raid" => BoardText.Get("wild_shootout.raid"), "gatling" => BoardText.Get("wild_shootout.gatling"), "barrel" => BoardText.Get("wild_shootout.barrel"), "mustang" => BoardText.Get("wild_shootout.mustang"),
        "scope" => BoardText.Get("wild_shootout.scope"), "jail" => BoardText.Get("wild_shootout.jail"), "dynamite" => BoardText.Get("wild_shootout.dynamite"), "gun1" => BoardText.Get("wild_shootout.gun1"), "gun2" => BoardText.Get("wild_shootout.gun2"), "gun3" => BoardText.Get("wild_shootout.gun3"), "gun4" => BoardText.Get("wild_shootout.gun4"), _ => BoardText.Get("wild_shootout.gun5"),
    };

    private static string Effect(string kind) => BoardText.Get($"wild_shootout.{kind}_use", kind switch { "stage" => [Rules.StageCards], "bank" => [Rules.BankCards], "dynamite" => [Rules.DynamiteDamage], _ => [] });

    private static object View(int card) => new { id = card, kind = KindOf(card), name = CardName(card), effect = Effect(KindOf(card)), suit = Cards[card].Suit.ToString(), rank = Cards[card].Rank };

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
                effect = Effect(KindOf(c)),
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
