using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Neo.Chess.Shared;
using Neo.Client;
using Neo.Client.Godot;

namespace NeoChess;

/// <summary>
/// 화면: 왼쪽 판(클릭으로 기물을 골라 옮긴다 — 둘 수 있는 칸을 점으로), 오른쪽 빠른 대전 · 방 만들기 · 코드로 들어가기 · 기권 · 접속자 목록.
/// 실행 인자: <c>-- --server=http://localhost:5070 --profile=player1</c> · 검증 <c>-- --scenario</c>.
/// 시작하면 두던 대국이 있는지 묻고(GET current), 있으면 이어서 둔다.
/// </summary>
public partial class Main : Control
{
    // 백그라운드 콜백(HTTP 응답 · 실시간 수신)을 메인 스레드로 — 애드온 NeoGodot 이 SceneTree.ProcessFrame 에서 비운다 (노드 · _Process 필요 없음)
    private readonly QueueDispatcher _queue = NeoGodot.MainThread;
    private ChessSession? _session;
    private ChessGameDto? _game;
    private ChessPosition _position = ChessPosition.Start();
    private BoardView _board = null!;
    private Label _status = null!;
    private Label _players = null!;
    private LineEdit _code = null!;

    public override async void _Ready()
    {
        var args = OS.GetCmdlineUserArgs().ToDictionary(a => a.Split('=')[0], a => a.Contains('=') ? a[(a.IndexOf('=') + 1)..] : "");
        var server = new Uri(args.TryGetValue("--server", out var url) && url.Length > 0 ? url : "http://localhost:5070/");

        if (args.ContainsKey("--scenario"))
        {
            var code = await new Scenario(server, _queue).RunAsync();
            GetTree().Quit(code);
            return;
        }

        BuildUi();
        _session = new ChessSession(server, _queue, args.TryGetValue("--profile", out var profile) && profile.Length > 0 ? profile : "player");
        _session.GameUpdated += Show;
        _session.Hub.PresenceChanged += _ => RefreshPlayers();
        _session.Hub.Kicked += reason => _status.Text = Texts.Get("chess.kicked", reason);

        var signIn = await _session.SignInAsync();
        if (signIn.IsFailure)
        {
            _status.Text = Texts.Get("chess.login_failed", signIn.Error!.Message);
            return;
        }

        var connect = await _session.ConnectAsync();
        _status.Text = connect.IsSuccess ? Texts.Get("chess.welcome", _session.User!.Id[..8]) : Texts.Get("chess.connect_failed", connect.Error!.Message);
        RefreshPlayers();

        // 두던 대국이 있으면 이어서
        var current = await _session.CurrentAsync();
        if (current.IsSuccess) await Watch(current.Value.Id);

        // 화면 확인용: -- --shot=res 밖의 경로.png → 잠시 뒤 화면을 저장하고 끝낸다 (창 모드에서만 — 헤드리스는 그리지 않는다)
        if (args.TryGetValue("--shot", out var shot) && shot.Length > 0)
        {
            await ToSignal(GetTree().CreateTimer(1.5), SceneTreeTimer.SignalName.Timeout);
            GetViewport().GetTexture().GetImage().SavePng(shot);
            GetTree().Quit();
        }
    }

    private void BuildUi()
    {
        var root = new HBoxContainer { Position = new Vector2(16, 16) };
        AddChild(root);
        _board = new BoardView { CustomMinimumSize = new Vector2(BoardView.Size * 8, BoardView.Size * 8) };
        _board.MovePicked += uci => Play(uci);
        root.AddChild(_board);

        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) };
        root.AddChild(new Control { CustomMinimumSize = new Vector2(16, 0) });
        root.AddChild(panel);
        panel.AddChild(new Label { Text = Texts.Get("app.name") });
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(300, 80) };
        panel.AddChild(_status);

        var match = new Button { Text = Texts.Get("chess.quick_match") };
        match.Pressed += async () => await Enter(await _session!.MatchAsync());
        panel.AddChild(match);
        var create = new Button { Text = Texts.Get("chess.create_room") };
        create.Pressed += async () => await Enter(await _session!.CreateRoomAsync());
        panel.AddChild(create);
        var joinRow = new HBoxContainer();
        _code = new LineEdit { PlaceholderText = Texts.Get("chess.room_code"), CustomMinimumSize = new Vector2(150, 0) };
        var join = new Button { Text = Texts.Get("chess.enter") };
        join.Pressed += async () => await Enter(await _session!.JoinAsync(_code.Text));
        joinRow.AddChild(_code);
        joinRow.AddChild(join);
        panel.AddChild(joinRow);
        var resign = new Button { Text = Texts.Get("chess.resign") };
        resign.Pressed += async () =>
        {
            if (_game is null) return;
            var result = await _session!.ResignAsync(_game.Id);
            if (result.Game is not null) Show(result.Game);
        };
        panel.AddChild(resign);

        panel.AddChild(new Label { Text = Texts.Get("chess.players_title") });
        _players = new Label();
        panel.AddChild(_players);
    }

    private async System.Threading.Tasks.Task Enter(Neo.Client.ApiResult<ChessGameDto> result)
    {
        if (result.IsFailure)
        {
            _status.Text = result.Error!.Code switch
            {
                ChessRoutes.AlreadyPlaying => Texts.Get("chess.already_playing"),
                ChessRoutes.GameNotFound => Texts.Get("chess.no_room"),
                ChessRoutes.RoomFull => Texts.Get("chess.already_started"),
                ChessRoutes.OwnRoom => Texts.Get("chess.own_room"),
                _ => result.Error.Message,
            };
            return;
        }

        await Watch(result.Value.Id);
    }

    private async System.Threading.Tasks.Task Watch(string gameId)
    {
        var game = await _session!.WatchAsync(gameId);
        if (game is not null) Show(game);
    }

    private void Show(ChessGameDto game)
    {
        _game = game;
        _position = ChessPosition.FromFen(game.Fen);
        var me = _session!.User!.Id;
        var myColor = game.WhiteId == me ? 1 : game.BlackId == me ? -1 : 0;
        _board.Set(_position, myColor, game.Status == ChessStatus.Playing && (game.WhiteToMove ? 1 : -1) == myColor, game.Moves.LastOrDefault());
        _status.Text = game.Status switch
        {
            ChessStatus.Waiting => game.Code is { } code ? Texts.Get("chess.waiting_room", code) : Texts.Get("chess.finding"),
            ChessStatus.Playing => Texts.Get("chess.turn_line", Short(game.WhiteName), Short(game.BlackName), game.WhiteToMove ? Texts.Get("chess.white") : Texts.Get("chess.black"), game.Check ? Texts.Get("chess.check_tag") : ""),
            _ => Texts.Get("chess.ended", game.Result, Reason(game.Reason)),
        };
    }

    private async void Play(string uci)
    {
        if (_game is null) return;
        var result = await _session!.MoveAsync(_game.Id, uci, _game.Moves.Count);
        if (result.Game is not null) Show(result.Game);
        if (!result.Accepted) _status.Text += Texts.Get("chess.rejected", result.Error);
    }

    private async void RefreshPlayers()
    {
        if (_session is null) return;
        try
        {
            var players = await _session.OnlinePlayersAsync();
            _players.Text = string.Join("\n", players.Select(p => Short(p.Name)));
        }
        catch (Exception e)
        {
            _players.Text = Texts.Get("chess.players_failed", e.Message);
        }
    }

    private static string Short(string? name) => name is null ? "-" : name.Length > 14 ? name[..12] + "…" : name;

    private static string Reason(string? reason) => reason switch
    {
        ChessEndReason.Checkmate => Texts.Get("chess.checkmate"),
        ChessEndReason.Stalemate => Texts.Get("chess.stalemate"),
        ChessEndReason.Resign => Texts.Get("chess.resign"),
        ChessEndReason.FiftyMoves => Texts.Get("chess.fifty_moves"),
        ChessEndReason.InsufficientMaterial => Texts.Get("chess.no_material"),
        _ => reason ?? "",
    };
}

/// <summary>판: 칸 · 기물(원 + 글자) · 마지막 수 · 고른 기물이 갈 수 있는 칸. 흑이면 뒤집어 그린다.</summary>
public partial class BoardView : Control
{
    public new const int Size = 64;

    private static readonly Color Light = new(0.86f, 0.84f, 0.78f);
    private static readonly Color Dark = new(0.45f, 0.55f, 0.62f);
    private static readonly Color Highlight = new(0.95f, 0.8f, 0.3f, 0.5f);

    private ChessPosition _position = ChessPosition.Start();
    private int _side = 1;
    private bool _myTurn;
    private int _selected = -1;
    private (int From, int To)? _last;
    private List<ChessMove> _targets = [];

    public event Action<string>? MovePicked;

    public void Set(ChessPosition position, int side, bool myTurn, string? lastMove)
    {
        _position = position;
        _side = side == 0 ? 1 : side;
        _myTurn = myTurn;
        _selected = -1;
        _targets = [];
        _last = ChessMove.TryParse(lastMove, out var move) ? (move.From, move.To) : null;
        QueueRedraw();
    }

    public override void _GuiInput(InputEvent e)
    {
        if (e is not InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } click || !_myTurn) return;
        var square = SquareAt(click.Position);
        if (square < 0) return;

        var target = _targets.Where(m => m.To == square).ToList();
        if (target.Count > 0)
        {
            // 승격은 퀸으로 (샘플 — 고르는 화면은 두지 않는다)
            var move = target.FirstOrDefault(m => m.Promotion is Piece.None or Piece.Queen);
            _selected = -1;
            _targets = [];
            MovePicked?.Invoke(move.Uci);
        }
        else if (_position[square] != 0 && Math.Sign(_position[square]) == _side)
        {
            _selected = square;
            _targets = _position.LegalMoves().Where(m => m.From == square).ToList();
        }
        else
        {
            _selected = -1;
            _targets = [];
        }

        QueueRedraw();
    }

    public override void _Draw()
    {
        var font = ThemeDB.FallbackFont;
        for (var square = 0; square < 64; square++)
        {
            var rect = new Rect2(Origin(square), new Vector2(Size, Size));
            DrawRect(rect, (square % 8 + square / 8) % 2 == 0 ? Dark : Light);
            if (_last is { } last && (square == last.From || square == last.To) || square == _selected) DrawRect(rect, Highlight);

            var piece = _position[square];
            if (piece != 0)
            {
                var center = rect.GetCenter();
                var white = piece > 0;
                DrawCircle(center, Size * 0.36f, white ? Colors.White : new Color(0.12f, 0.12f, 0.14f));
                DrawArc(center, Size * 0.36f, 0, Mathf.Tau, 32, white ? new Color(0.2f, 0.2f, 0.2f) : new Color(0.9f, 0.9f, 0.9f), 2);
                var letter = char.ToUpperInvariant(Piece.Letter(piece)).ToString();
                DrawString(font, center + new Vector2(-9, 10), letter, HorizontalAlignment.Left, -1, 28, white ? Colors.Black : Colors.White);
            }
        }

        foreach (var move in _targets) DrawCircle(Origin(move.To) + new Vector2(Size / 2f, Size / 2f), 8, new Color(0.1f, 0.6f, 0.3f, 0.8f));
    }

    private Vector2 Origin(int square)
    {
        int file = square % 8, rank = square / 8;
        return _side > 0 ? new Vector2(file * Size, (7 - rank) * Size) : new Vector2((7 - file) * Size, rank * Size);
    }

    private int SquareAt(Vector2 point)
    {
        int col = (int)(point.X / Size), row = (int)(point.Y / Size);
        if (col is < 0 or > 7 || row is < 0 or > 7) return -1;
        return _side > 0 ? (7 - row) * 8 + col : row * 8 + (7 - col);
    }
}
