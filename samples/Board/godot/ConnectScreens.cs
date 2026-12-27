using System;
using System.Threading.Tasks;
using Godot;

namespace NeoBoard;

/// <summary>들어오기 전 화면: 서버 주소 · 아이디 · 안내.</summary>
public sealed class ConnectScreens(Main main)
{
    public void Server()
    {
        main.NewScreen();
        var page = Welcome();
        page.Add(Ui.Text("접속할 서버 주소를 적으세요.", center: true));
        var address = page.Add(Ui.Input("예: 192.168.0.10:5230", main.Server?.GetLeftPart(UriPartial.Authority) ?? ""));
        address.VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Url;
        var error = Ui.Text("", 25, Ui.Bad, center: true);
        async Task Connect()
        {
            error.Text = "";
            if (BoardConfig.Normalize(address.Text) is not { } server) error.Text = "주소를 다시 확인하세요.";
            else if (!await BoardConfig.CheckAsync(server)) error.Text = $"{server.GetLeftPart(UriPartial.Authority)} 에서 보드게임 서버를 찾지 못했습니다.";
            else if (!BoardConfig.Save(server)) error.Text = $"{BoardConfig.Path} 에 저장하지 못했습니다.";
            else main.GetTree().ReloadCurrentScene(); // 처음부터 새 주소로
        }

        page.Add(Ui.Button("연결", Connect));
        address.TextSubmitted += _ => Ui.Run(Connect);
        if (main.Session is not null) page.Add(Ui.Button("취소", () => _ = main.GetTree().ReloadCurrentScene(), plain: true));
        page.Add(error);
        page.Add(Ui.Text($"이 주소는 설정 파일에 저장됩니다.\n{BoardConfig.Path}", 20, Ui.Soft, center: true));
    }

    /// <summary>동물들이 맞아 주는 첫 화면의 종이 판.</summary>
    private VBoxContainer Welcome()
    {
        main.Screen.Add(new Control { CustomMinimumSize = new Vector2(0, 60) });
        var friends = main.Screen.Add(new HBoxContainer { Alignment = BoxContainer.AlignmentMode.Center });
        friends.AddThemeConstantOverride("separation", 0);
        foreach (var (name, size) in new[] { ("penguin-idle", 160), ("cat-happy", 210), ("rabbit-idle", 160) }) friends.Add(Ui.Picture(GameArt.Get(name, pixels: 420), size, 210));
        var sheet = main.Screen.Add(new PanelContainer());
        sheet.AddThemeStyleboxOverride("panel", Ui.Sheet(44, 34));
        var page = sheet.Add(new VBoxContainer());
        page.Add(Ui.Text("네오 보드 라이브", 54, center: true));
        return page;
    }

    public void Message(string text)
    {
        main.NewScreen();
        main.Screen.Add(new Control { CustomMinimumSize = new Vector2(0, 100) });
        main.Screen.Add(Ui.Picture(GameArt.Get("rabbit-sad", pixels: 420), 0, 230));
        main.Screen.Add(Ui.Text(text, center: true));
        main.Screen.Add(Ui.Button("다시 시도", () => _ = main.GetTree().ReloadCurrentScene()));
        main.Screen.Add(Ui.Button("서버 주소 바꾸기", Server, plain: true));
    }

    public void Handle()
    {
        main.NewScreen();
        var page = Welcome();
        page.Add(Ui.Text("다른 사람에게 보일 아이디를 정하세요.\n초대를 받을 때도 씁니다.", center: true));
        var name = page.Add(Ui.Input("아이디 (2~12자)", max: 12));
        async Task Save()
        {
            if (await main.Session!.SetHandleAsync(name.Text)) await main.EnterAsync();
        }

        name.TextSubmitted += _ => Ui.Run(Save);
        page.Add(Ui.Button("시작하기", Save));
    }
}
