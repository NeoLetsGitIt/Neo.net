using System;
using Godot;

namespace NeoBoard;

/// <summary>난이도를 고르고 혼자 풀거나 겨루는 퍼즐(스도쿠 · 주차장 탈출)의 공통 틀.</summary>
public abstract partial class RaceView : DuelView
{
    private static readonly string[] Levels = { Texts.Get("race.easy"), Texts.Get("race.normal"), Texts.Get("race.hard") };

    private Label? _clock;
    private (int Level, double From, int Hints) _run;

    protected bool Solo => Room.Players.Count == 1;

    /// <summary>맨 앞사람이 난이도를 고른다. about 은 난이도마다 한 줄.</summary>
    protected void PickLevel(int leader, params string[] about)
    {
        _clock = null;
        if (!Solo) People(_ => "");
        if (leader == You)
        {
            for (var i = 0; i < Levels.Length; i++)
            {
                var level = i;
                Bottom.Add(Ui.Button($"{Levels[i]} · {about[i]}", () => Send("level", ("level", level)))).SetMeta("id", $"level-{i}");
            }
        }

        Hint(leader == You ? Texts.Get("race.hint_level") : Texts.Get("race.level_waiting", Who(leader)));
    }

    /// <summary>난이도 · 걸린 시간 · 힌트를 위쪽에 한 줄로.</summary>
    protected void Clock(int level, double from, int hints)
    {
        _run = (level, from, hints);
        _clock = Top.Add(Ui.Text("", 24, Ui.Soft, center: true));
        Tick();
    }

    private void Tick()
    {
        if (_clock is null || !IsInstanceValid(_clock)) return;
        var seconds = Math.Max(0, (int)((Session.Now - _run.From) / 1000));
        var text = Levels[_run.Level] + (Over ? "" : $" · {seconds / 60}:{seconds % 60:00}") + (_run.Hints > 0 ? Texts.Get("race.hint_tag", _run.Hints) : "");
        if (_clock.Text != text) _clock.Text = text;
    }

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (Play is not null && !Over) Tick();
    }
}
