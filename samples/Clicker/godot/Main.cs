using System;
using System.Collections.Generic;
using System.Linq;
using Godot;
using Neo.Clicker.Contracts;
using Neo.Client;
using Neo.Client.Godot;

namespace NeoClicker;

/// <summary>
/// Neo Clicker 화면: 클릭해서 골드를 모으고, 상점에서 사고, 다른 접속자의 활동을 실시간으로 본다.
/// 클릭은 0.5초마다 묶어서 보낸다 (요청 수를 줄이고, 묶음 ID 로 재전송에 안전).
/// 실행 인자: <c>-- --server=http://localhost:5080</c> (기본) · <c>--scenario</c> (헤드리스 검증 후 종료) · <c>--profile=이름</c> (게스트 계정 파일) · <c>--name=표시이름</c> (처음 가입할 때, 기본 "손님" + 네 자리).
/// </summary>
public partial class Main : Control
{
    // 백그라운드 콜백(HTTP 응답 · 실시간 수신)을 메인 스레드로 — 애드온 NeoGodot 이 SceneTree.ProcessFrame 에서 비운다 (노드 · _Process 필요 없음)
    private readonly QueueDispatcher _queue = NeoGodot.MainThread;
    private ClickerSession? _session;
    private int _pendingClicks;
    private double _sinceFlush;
    private bool _flushing;
    private long _gold;

    private Label _status = null!;
    private Label _goldLabel = null!;
    private VBoxContainer _shop = null!;
    private ItemList _players = null!;
    private Label _playersTitle = null!;
    private LineEdit _nameEdit = null!;
    private RichTextLabel _log = null!;

    public override async void _Ready()
    {
        var args = OS.GetCmdlineUserArgs().ToDictionary(a => a.Split('=')[0], a => a.Contains('=') ? a[(a.IndexOf('=') + 1)..] : "");
        var server = new Uri(args.TryGetValue("--server", out var url) && url.Length > 0 ? url : "http://localhost:5080/");

        if (args.ContainsKey("--scenario"))
        {
            var code = await new Scenario(server, _queue).RunAsync();
            GetTree().Quit(code);
            return;
        }

        BuildUi();
        _session = new ClickerSession(server, _queue, args.TryGetValue("--profile", out var profile) && profile.Length > 0 ? profile : "player");
        _session.Neo.Auth.SessionEnded += reason => _status.Text = Texts.Get("clicker.session_ended", reason);
        _session.Hub.On<ActivityDto>(ClickerRoutes.ActivityEvent, a => Log($"{a.Name}: {a.Text}"));
        _session.Hub.PresenceChanged += _ => RefreshPlayers();   // 누가 들어오거나 나가면 (neo.presence)
        _session.Hub.Kicked += reason => _status.Text = Texts.Get("clicker.kicked", reason);

        var signIn = await _session.SignInAsync(args.TryGetValue("--name", out var name) && name.Length > 0 ? name : ClickerSession.NewGuestName());
        if (signIn.IsFailure)
        {
            _status.Text = Texts.Get("clicker.login_failed", signIn.Error!.Message);
            return;
        }

        ShowName();
        var connect = await _session.ConnectAsync();
        if (connect.IsFailure) Log(Texts.Get("clicker.connect_failed", connect.Error!.Message));
        RefreshPlayers();

        var wallet = await _session.WalletAsync();
        if (wallet.IsSuccess) SetGold(wallet.Value.Currencies.FirstOrDefault(c => c.Code == ClickerRoutes.Gold)?.Amount ?? 0);

        var shop = await _session.ShopAsync();
        if (shop.IsSuccess)
        {
            foreach (var item in shop.Value)
            {
                var button = new Button { Text = Texts.Get("clicker.shop_item", item.Name, item.Price) };
                button.Pressed += () => Buy(item);
                _shop.AddChild(button);
            }
        }
    }

    public override void _Process(double delta)
    {
        _sinceFlush += delta;
        if (_sinceFlush >= 0.5 && _pendingClicks > 0 && !_flushing) FlushClicks();
    }

    private async void FlushClicks()
    {
        _sinceFlush = 0;
        _flushing = true;
        var count = Math.Min(_pendingClicks, ClickerRoutes.MaxClicksPerBatch);
        _pendingClicks -= count;
        var batch = _session!.NewBatchId();
        try
        {
            // 네트워크 오류면 같은 묶음 ID 로 한 번 더 — 서버는 한 번만 반영한다
            var result = await _session.SendClicksAsync(count, batch);
            if (result.IsFailure && result.Error!.IsNetworkError) result = await _session.SendClicksAsync(count, batch);

            if (result.IsSuccess) SetGold(result.Value.Gold);
            else
            {
                _pendingClicks += count;   // 429 등 — 다음에 다시
                if (result.Error!.IsRateLimited) _sinceFlush = -(result.Error.RetryAfter?.TotalSeconds ?? 1);
                else Log(Texts.Get("clicker.click_failed", result.Error.Message));
            }
        }
        finally
        {
            _flushing = false;
        }
    }

    private async void Buy(ShopItemDto item)
    {
        var key = RequestOptions.NewIdempotencyKey();   // 이 "한 번 사기"의 키
        var result = await _session!.BuyAsync(item.Code, key);
        if (result.IsFailure && result.Error!.IsNetworkError) result = await _session.BuyAsync(item.Code, key);   // 같은 키로 재시도 — 두 번 사지 않는다

        if (result.IsSuccess)
        {
            SetGold(result.Value.Gold);
            Log(Texts.Get("clicker.bought", item.Name, result.Value.Owned));
        }
        else if (result.Error!.IsInsufficientBalance && result.Error.Shortfall is { } s)
        {
            Log(Texts.Get("clicker.not_enough", s.Available, s.Required));
        }
        else
        {
            Log(Texts.Get("clicker.buy_failed", result.Error.Message));
        }
    }

    private async void RefreshPlayers()
    {
        if (_session is null) return;
        try
        {
            IReadOnlyList<PlayerDto> players = await _session.OnlinePlayersAsync();
            _players.Clear();
            foreach (var p in players) _players.AddItem(p.UserId == _session.User?.Id ? Texts.Get("clicker.me_tag", p.Name) : p.Name);
            _playersTitle.Text = Texts.Get("clicker.players", await _session.OnlineCountAsync());
        }
        catch (Exception ex)
        {
            Log(Texts.Get("clicker.players_failed", ex.Message));
        }
    }

    private void SetGold(long gold)
    {
        _gold = gold;
        _goldLabel.Text = Texts.Get("clicker.gold", _gold + _pendingClicks);
    }

    private void Log(string text) => _log.AppendText(text + "\n");

    private void ShowName()
    {
        if (_session?.User is not { } user) return;
        _status.Text = Texts.Get("clicker.guest", user.DisplayName ?? user.Id);
        _nameEdit.Text = user.DisplayName ?? string.Empty;
    }

    private async void Rename()
    {
        if (_session is null) return;
        var renamed = await _session.RenameAsync(_nameEdit.Text);
        if (renamed.IsFailure)
        {
            // 400 이면 필드 오류(DisplayName)에 규칙 · 필터 사유가 온다
            var reason = renamed.Error!.FieldErrors.TryGetValue("DisplayName", out var errors) ? errors[0] : renamed.Error.Message;
            Log(Texts.Get("clicker.rename_failed", reason));
            return;
        }

        ShowName();
        RefreshPlayers();
    }

    private void BuildUi()
    {
        var root = new HBoxContainer { AnchorRight = 1, AnchorBottom = 1 };
        AddChild(root);

        var left = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        root.AddChild(left);
        _status = new Label { Text = Texts.Get("clicker.connecting") };
        _goldLabel = new Label { Text = Texts.Get("clicker.gold", 0) };
        _goldLabel.AddThemeFontSizeOverride("font_size", 32);
        var click = new Button { Text = Texts.Get("clicker.click"), CustomMinimumSize = new Vector2(200, 120) };
        click.Pressed += () =>
        {
            _pendingClicks++;
            _goldLabel.Text = Texts.Get("clicker.gold", _gold + _pendingClicks);
        };
        _shop = new VBoxContainer();
        _log = new RichTextLabel { SizeFlagsVertical = SizeFlags.ExpandFill, ScrollFollowing = true };
        var nameRow = new HBoxContainer();
        _nameEdit = new LineEdit { PlaceholderText = Texts.Get("clicker.name_hint"), SizeFlagsHorizontal = SizeFlags.ExpandFill, MaxLength = 20 };
        var rename = new Button { Text = Texts.Get("clicker.rename") };
        rename.Pressed += Rename;
        _nameEdit.TextSubmitted += _ => Rename();
        nameRow.AddChild(_nameEdit);
        nameRow.AddChild(rename);
        left.AddChild(_status);
        left.AddChild(nameRow);
        left.AddChild(_goldLabel);
        left.AddChild(click);
        left.AddChild(new Label { Text = Texts.Get("clicker.shop") });
        left.AddChild(_shop);
        left.AddChild(_log);

        var right = new VBoxContainer { CustomMinimumSize = new Vector2(200, 0) };
        root.AddChild(right);
        _playersTitle = new Label { Text = Texts.Get("clicker.players_title") };
        right.AddChild(_playersTitle);
        _players = new ItemList { SizeFlagsVertical = SizeFlags.ExpandFill };
        right.AddChild(_players);
    }
}
