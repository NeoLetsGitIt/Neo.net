using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using Godot;

namespace NeoBoard;

/// <summary>판이 끝났을 때 뜨는 창: 이긴 사람과 점수, 뽑기는 뽑힌 이름.</summary>
public sealed class ResultDialog(Main main)
{
    public void Show(Room room, GameResult result)
    {
        if (room.Play!.View.TryGetProperty("outcome", out var outcome))
        {
            ShowDraw(room, outcome.Deserialize(BoardJsonContext.Default.ListDrawOutcome)!);
            return;
        }

        var won = result.Winners.Contains(room.You);
        var tie = room.Players.Count > 1 && result.Winners.Count == room.Players.Count;
        var box = main.Dialog(tie ? Texts.Get("result.draw") : won ? Texts.Get("result.won") : Texts.Get("result.over"));
        main.Sfx.End(won);
        if (won) main.Overlay.Add(new Confetti());
        box.Add(Ui.Picture(won ? GameArt.Get("star") : Ui.Animal(room.You, "sad"), 0, 150));
        // 둘이 두는 게임과 퍼즐은 끝난 까닭을 한 줄로 보낸다
        if (room.Play.View.TryGetProperty("ending", out var ending) && ending.GetString() is { } why) box.Add(Ui.Text(why, 26, center: true));
        foreach (var seat in Enumerable.Range(0, room.Players.Count).OrderByDescending(result.Winners.Contains).ThenByDescending(i => result.Scores[i]))
        {
            var winner = result.Winners.Contains(seat);
            var line = box.Add(new PanelContainer());
            line.AddThemeStyleboxOverride("panel", Ui.Box(winner ? Ui.Sun : Colors.White, 26, 14, winner ? Ui.Gold : null, winner ? 3 : 0));
            var row = line.Add(new HBoxContainer());
            row.Add(Ui.Avatar(seat, winner ? "happy" : "sad", 64));
            row.Add(Ui.Text(room.Players[seat].Name, 30));
            if (winner) row.Add(Ui.Picture(GameArt.Get("crown"), 48, 38));
            row.Add(Ui.Text(result.Scores[seat].ToString(), 30, Ui.Accent, wrap: false));
        }

        if (room.IsHost) box.Add(Ui.Button(Texts.Get("result.again"), () => main.Session!.CommandAsync("again")));
        else box.Add(Ui.Text(Texts.Get("result.host_reopens"), 23, Ui.Ink));
        box.Add(Ui.Button(Texts.Get("result.leave"), () => main.Session!.CommandAsync("leave"), plain: true));
    }

    /// <summary>뽑기는 이기고 지는 자리가 아니라 뽑힌 이름을 보여 준다.</summary>
    private void ShowDraw(Room room, List<DrawOutcome> outcome)
    {
        var box = main.Dialog(Texts.Get("result.drawn"));
        main.Sfx.End(true);
        main.Overlay.Add(new Confetti());
        var many = outcome.Count > 6;
        foreach (var one in outcome)
        {
            var line = box.Add(new PanelContainer());
            line.AddThemeStyleboxOverride("panel", Ui.Box(one.Hit ? Ui.Sun : Colors.White, 26, many ? 8 : 14, one.Hit ? Ui.Gold : null, one.Hit ? 3 : 0));
            var row = line.Add(new HBoxContainer());
            row.Add(Ui.Avatar(one.Entry, one.Hit ? "happy" : "idle", many ? 52 : 64));
            row.Add(Ui.Text(one.Name, 30));
            row.Add(Ui.Text(one.Text, 30, one.Hit ? Ui.Accent : Ui.Soft, wrap: false));
        }

        if (room.IsHost)
        {
            // 대기실을 거치지 않고 바로 한 번 더
            box.Add(Ui.Button(Texts.Get("result.draw_again"), async () =>
            {
                if (await main.Session!.CommandAsync("again")) await main.Session.CommandAsync("start");
            }));
        }
        else box.Add(Ui.Text(Texts.Get("result.host_reopens"), 23, Ui.Ink));
        box.Add(Ui.Button(Texts.Get("result.leave"), () => main.Session!.CommandAsync("leave"), plain: true));
    }
}
