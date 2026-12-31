using System;
using Godot;

namespace NeoBoard;

/// <summary>판을 직접 그리고 자리를 눌러 두는 게임의 공통 틀. 판의 좌표(<see cref="Area"/>)는 웹 화면과 같고, 화면 크기에 맞춰 줄인다.</summary>
public abstract partial class DuelView : TableView
{
    private protected static readonly Color Pick = new("f59a00");
    private protected static readonly Color Can = new("46bf72");
    private bool _pressed;
    private Vector2 _from;

    protected Control Board { get; private set; } = null!;

    /// <summary>판 전체 (테두리 포함).</summary>
    protected abstract Rect2 Area { get; }

    /// <summary>판을 그린다 (좌표는 <see cref="Area"/> 기준).</summary>
    protected abstract void Paint();

    /// <summary>판의 이 자리를 눌렀다.</summary>
    protected abstract void Touch(Vector2 at);

    /// <summary>누른 채 끌기: 시작한 자리와 지금 자리. 놓을 때 done 이 참이고, 그때 true 를 돌려주면 <see cref="Touch"/> 는 부르지 않는다.</summary>
    protected virtual bool Drag(Vector2 from, Vector2 at, bool done) => false;

    protected override Control MakeBoard()
    {
        Board = new Control { TextureFilter = TextureFilterEnum.LinearWithMipmaps, MouseFilter = MouseFilterEnum.Stop, ClipContents = true };
        Board.Draw += () =>
        {
            if (Play is null || Area.Size.X <= 0) return;
            var (scale, origin) = Layout();
            Board.DrawSetTransform(origin, 0, Vector2.One * scale);
            Paint();
            Board.DrawSetTransform(Vector2.Zero);
        };
        Board.Resized += Board.QueueRedraw;
        Board.GuiInput += e =>
        {
            var ready = Play is not null && !Over && !Busy && Area.Size.X > 0;
            if (e is InputEventMouseMotion motion && _pressed && ready) Drag(_from, At(motion.Position), false);
            if (e is not InputEventMouseButton { ButtonIndex: MouseButton.Left } press) return;
            var tapped = _pressed && !press.Pressed;
            _pressed = press.Pressed;
            if (!ready) return;
            var at = At(press.Position);
            if (press.Pressed) _from = at;
            else if (tapped && !Drag(_from, at, true)) Touch(at);
        };
        return Board;
    }

    private Vector2 At(Vector2 screen)
    {
        var (scale, origin) = Layout();
        return (screen - origin) / scale;
    }

    private (float Scale, Vector2 Origin) Layout()
    {
        var scale = Math.Min(Board.Size.X / Area.Size.X, Board.Size.Y / Area.Size.Y);
        return (scale, Board.Size / 2 - Area.GetCenter() * scale);
    }

    /// <summary>확인용: 판의 이 자리를 진짜 입력으로 누른다.</summary>
    protected void TapBoard(Vector2 at)
    {
        var (scale, origin) = Layout();
        Tap(Board, origin + at * scale);
    }

    /// <summary>판 바탕: 아래쪽 면과 윗면.</summary>
    protected void Slab(Color top, Color edge, int radius)
    {
        Board.DrawStyleBox(Ui.Box(edge, radius), Area);
        Board.DrawStyleBox(Ui.Box(top, radius), new Rect2(Area.Position, Area.Size - new Vector2(0, 8)));
    }

    protected void Picture(Texture2D texture, Vector2 center, float size, float alpha = 1) =>
        Board.DrawTextureRect(texture, new Rect2(center - Vector2.One * size / 2, Vector2.One * size), false, new Color(1, 1, 1, alpha));

    protected void Ring(Vector2 center, float radius, Color color, float width) => Board.DrawArc(center, radius, 0, Mathf.Tau, 48, color, width, true);

    /// <summary>가운데 맞춘 글.</summary>
    protected void Write(string text, Vector2 center, int size, Color color) =>
        Board.DrawString(Ui.Font, center + new Vector2(-100, (Ui.Font.GetAscent(size) - Ui.Font.GetDescent(size)) / 2), text, HorizontalAlignment.Center, 200, size, color);

    /// <summary>아래쪽 단추 한 줄.</summary>
    protected HBoxContainer Row() => Bottom.Add(new HBoxContainer());

    /// <summary>무승부 제안(offer 를 줄 때만)과 기권. 기권은 한 번 더 묻는다.</summary>
    protected void Quit(Container row, int? offer = null)
    {
        if (offer is { } from)
        {
            var asked = from == 1 - You;
            Wide(row, Ui.Button(asked ? Texts.Get("duel.accept_draw_short") : from == You ? Texts.Get("duel.offered_short") : Texts.Get("duel.offer_draw"), () => Send("draw"), plain: !asked, size: 26)).Disabled = from == You;
        }

        Wide(row, Ui.Button(Texts.Get("duel.resign"), () =>
        {
            var box = Ask(Texts.Get("duel.resign_title"));
            box.Add(Ui.Text(Texts.Get("duel.resign_body"), 25, center: true));
            box.Add(Ui.Button(Texts.Get("duel.resign_yes"), () => Answer("resign")));
            box.Add(Ui.Button(Texts.Get("duel.resign_no"), () => CloseDialog(), plain: true));
        }, plain: true, size: 26));
    }

    protected static Button Wide(Container row, Button button)
    {
        row.AddChild(button);
        button.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        return button;
    }
}
