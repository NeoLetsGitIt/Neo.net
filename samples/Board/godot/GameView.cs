using Godot;

namespace NeoBoard;

/// <summary>한 게임의 화면. 판이 시작될 때 만들고 상태가 올 때마다 <see cref="Show"/>.</summary>
public abstract partial class GameView : VBoxContainer
{
    public BoardSession Session { get; init; } = null!;

    public Sfx Sfx { get; init; } = null!;

    public abstract void Show(Room room, Play play);

    /// <summary>확인용(Scenario): 사람 대신 할 일이 있으면 한다. 매 프레임 불린다.</summary>
    public abstract void AutoPlay();
}
