using System;
using System.Linq;
using Godot;
using Neo.Client.World;
using Neo.World.Protocol;

namespace NeoWander;

/// <summary>
/// Neo Wander 화면: 게스트 로그인 → 캐릭터 고르기 · 만들기 → 입장. 방향키(WASD)로 걸어 다니고, 노란 점(골드)을 밟으면 줍는다.
/// 채팅: 입력 칸에 그냥 쓰면 주변(시야 반경), <c>/z 내용</c> 은 존 전체, <c>/w 이름 내용</c> 은 귓속말(다른 존 서버에 있어도).
/// 다른 플레이어(파랑) · NPC(주황)는 서버 틱 사이를 보간해 그린다. 맵 끝의 출구(초원 동쪽 · 숲 서쪽)로 가면 다른 맵(서버를 나눴으면 다른 존 서버)으로 옮긴다.
/// 실행 인자: <c>-- --server=http://localhost:5090</c> · <c>--profile=이름</c> · <c>--websocket</c> · <c>--scenario</c> (헤드리스 검증 후 종료).
/// </summary>
public partial class Main : Control
{
    private const double SendInterval = 0.05; // 20Hz

    private readonly MainThreadQueue _queue = new();
    private WanderSession? _session;
    private double _sinceSend;
    private double _sinceWallet;
    private long _picked;

    private Label _status = null!;
    private Label _hud = null!;
    private VBoxContainer _lobby = null!;
    private ItemList _characters = null!;
    private LineEdit _name = null!;
    private MapView _map = null!;
    private RichTextLabel _chatLog = null!;
    private LineEdit _chatInput = null!;

    public override async void _Ready()
    {
        var args = OS.GetCmdlineUserArgs().ToDictionary(a => a.Split('=')[0], a => a.Contains('=') ? a[(a.IndexOf('=') + 1)..] : "");
        var server = new Uri(args.TryGetValue("--server", out var url) && url.Length > 0 ? url : "http://localhost:5090/");
        var webSocket = args.ContainsKey("--websocket");

        if (args.ContainsKey("--scenario"))
        {
            var code = await new Scenario(server, _queue, webSocket).RunAsync();
            GetTree().Quit(code);
            return;
        }

        BuildUi();
        _session = new WanderSession(server, _queue, args.TryGetValue("--profile", out var profile) && profile.Length > 0 ? profile : "player", webSocket: webSocket);
        var signIn = await _session.SignInAsync();
        if (signIn.IsFailure)
        {
            _status.Text = "로그인 실패: " + signIn.Error!.Message;
            return;
        }

        _status.Text = $"게스트 {_session.User!.DisplayName ?? _session.User.Id} — 캐릭터를 고르거나 만드세요";
        await RefreshCharactersAsync();
    }

    public override void _Process(double delta)
    {
        _queue.Drain();
        var c = _session?.Connection;
        if (c is null || c.Zone is null)
        {
            return;
        }

        // 입력 → 20Hz 로 이동 보내기 (예측은 SDK 가 바로 반영)
        _sinceSend += delta;
        if (_sinceSend >= SendInterval && _chatInput.HasFocus())
        {
            _sinceSend = 0; // 채팅을 쓰는 동안은 걷지 않는다
        }

        if (_sinceSend >= SendInterval)
        {
            var input = Input.GetVector("ui_left", "ui_right", "ui_up", "ui_down");
            if (Input.IsKeyPressed(Key.A)) input.X -= 1;
            if (Input.IsKeyPressed(Key.D)) input.X += 1;
            if (Input.IsKeyPressed(Key.W)) input.Y -= 1;
            if (Input.IsKeyPressed(Key.S)) input.Y += 1;
            if (input.LengthSquared() > 0)
            {
                input = input.Normalized() * WanderSession.Speed * (float)_sinceSend;
                _session!.Step(input.X, input.Y);
            }

            _sinceSend = 0;
        }

        _sinceWallet += delta;
        if (_sinceWallet > 5)
        {
            _sinceWallet = 0;
            RefreshWallet();
        }

        _hud.Text = $"맵 {c.Zone.MapId} · 채널 {c.Zone.Channel} · 보이는 엔터티 {c.Entities.Count} · RTT {c.RoundTripMilliseconds:0}ms · 주운 골드 {_picked} · 존 이동 {c.Transfers}";
        _map.QueueRedraw();
    }

    private void BuildUi()
    {
        var root = new HBoxContainer();
        root.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(root);

        _lobby = new VBoxContainer { CustomMinimumSize = new Vector2(260, 0) };
        root.AddChild(_lobby);
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _lobby.AddChild(_status);
        _lobby.AddChild(new Label { Text = "내 캐릭터" });
        _characters = new ItemList { CustomMinimumSize = new Vector2(0, 200) };
        _lobby.AddChild(_characters);
        var enter = new Button { Text = "들어가기" };
        enter.Pressed += EnterSelected;
        _lobby.AddChild(enter);
        _name = new LineEdit { PlaceholderText = "새 캐릭터 이름 (2~16자)" };
        _lobby.AddChild(_name);
        var create = new Button { Text = "만들기" };
        create.Pressed += Create;
        _lobby.AddChild(create);
        _hud = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        _lobby.AddChild(_hud);
        _chatLog = new RichTextLabel { CustomMinimumSize = new Vector2(0, 180), ScrollFollowing = true, BbcodeEnabled = false, SizeFlagsVertical = SizeFlags.ExpandFill };
        _lobby.AddChild(_chatLog);
        _chatInput = new LineEdit { PlaceholderText = "채팅 (/z 존 전체, /w 이름 귓속말)" };
        _chatInput.TextSubmitted += SendChat;
        _lobby.AddChild(_chatInput);

        _map = new MapView { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsVertical = SizeFlags.ExpandFill };
        root.AddChild(_map);
    }

    private async System.Threading.Tasks.Task RefreshCharactersAsync()
    {
        _characters.Clear();
        foreach (var character in await _session!.CharactersAsync())
        {
            var index = _characters.AddItem(character.ToString());
            _characters.SetItemMetadata(index, character.Id);
        }
    }

    private async void Create()
    {
        var created = await _session!.CreateAsync(_name.Text.Trim());
        _status.Text = created.IsSuccess ? $"{created.Value.Name} 을(를) 만들었습니다" : "만들지 못함: " + created.Error!.Message;
        await RefreshCharactersAsync();
    }

    private async void EnterSelected()
    {
        var selected = _characters.GetSelectedItems();
        if (selected.Length == 0) return;
        var id = _characters.GetItemMetadata(selected[0]).AsString();
        var character = (await _session!.CharactersAsync()).FirstOrDefault(c => c.Id == id);
        if (character is null) return;
        var entered = await _session.EnterAsync(character);
        if (entered.IsFailure)
        {
            _status.Text = "들어가지 못함: " + entered.Error!.Message;
            return;
        }

        var c = _session.Connection!;
        _map.Connection = c;
        _status.Text = $"{character.Name} — 방향키 · WASD 로 걷기, 노란 점이 골드";
        c.GoldPicked += g => _picked += g.Amount;
        c.ChatReceived += m => _chatLog.AddText(ChatLine(m) + "\n");
        c.ChatRejected += r => _chatLog.AddText($"(보내지 못함: {RejectReason(r.Code)})\n");
        c.ZoneChanged += z => _status.Text = $"맵 {z.MapId} 로 왔습니다";
        c.Reconnecting += () => _status.Text = "연결이 끊겨 다시 들어가는 중…";
        c.Kicked += reason => _status.Text = $"다른 곳에서 접속해 끊겼습니다 ({reason})";
        c.Disconnected += d => _status.Text = $"연결 끝: {d}";
        RefreshWallet();
    }

    private void SendChat(string line)
    {
        _chatInput.Clear();
        _chatInput.ReleaseFocus();
        var c = _session?.Connection;
        line = line.Trim();
        if (c is null || line.Length == 0) return;
        if (line.StartsWith("/z ", StringComparison.Ordinal))
        {
            c.SayToZone(line[3..]);
        }
        else if (line.StartsWith("/w ", StringComparison.Ordinal) && line[3..].Split(' ', 2) is [var name, var text])
        {
            c.Whisper(name, text);
        }
        else
        {
            c.Say(line);
        }
    }

    internal static string ChatLine(ChatMessage m) => m.Channel switch
    {
        WorldChatChannels.Zone => $"[존] {m.From}: {m.Text}",
        WorldChatChannels.Whisper => $"[귓] {m.From} → {m.To}: {m.Text}",
        _ => $"{m.From}: {m.Text}",
    };

    private static string RejectReason(byte code) => code switch
    {
        WorldChatResultCodes.TooLong => "너무 김",
        WorldChatResultCodes.RateLimited => "너무 자주",
        WorldChatResultCodes.Blocked => "쓸 수 없는 말",
        WorldChatResultCodes.TargetNotFound => "그 이름은 접속해 있지 않음",
        _ => $"코드 {code}",
    };

    private async void RefreshWallet()
    {
        var gold = await _session!.WalletGoldAsync();
        if (gold is not null) _status.Text = $"{_session.Character?.Name} — 지갑 골드 {gold} (원장)";
    }
}

/// <summary>위에서 본 맵: 존 테두리, 엔터티(보간한 위치), 내 캐릭터(예측 위치).</summary>
public partial class MapView : Control
{
    public WorldConnection? Connection { get; set; }

    public override void _Draw()
    {
        DrawRect(new Rect2(Vector2.Zero, Size), new Color(0.12f, 0.16f, 0.12f));
        var c = Connection;
        if (c?.Zone is null) return;
        var scale = Mathf.Min(Size.X / c.Entities.Width, Size.Y / c.Entities.Height);
        Vector2 At(float x, float z) => new(x * scale, z * scale);
        DrawRect(new Rect2(Vector2.Zero, new Vector2(c.Entities.Width, c.Entities.Height) * scale), new Color(0.3f, 0.5f, 0.3f), filled: false, width: 2);

        foreach (var entity in c.Entities.All.Values)
        {
            if (entity.Id == c.EntityId) continue;
            c.Entities.TryGetRenderPosition(entity.Id, out var x, out var z);
            var (color, radius) = entity.Kind switch
            {
                WorldEntityKinds.Gold => (new Color(1f, 0.85f, 0.2f), 2.5f),
                WorldEntityKinds.Npc => (new Color(1f, 0.55f, 0.2f), 4f),
                _ => (new Color(0.35f, 0.6f, 1f), 5f),
            };
            DrawCircle(At(x, z), radius, color);
        }

        DrawCircle(At(c.Movement.X, c.Movement.Z), 6, new Color(0.3f, 1f, 0.4f));
    }
}
