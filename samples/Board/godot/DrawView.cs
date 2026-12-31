using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using Godot;

namespace NeoBoard;

/// <summary>
/// 뽑기 두 가지의 공통 틀: 이름과 결과를 적는 화면 → (다른 사람은 기다림) → 뽑는 장면.
/// 적는 중에 다른 사람이 드나들어도 입력칸이 사라지지 않게, 단계가 바뀔 때만 다시 만든다.
/// </summary>
public abstract partial class DrawView : TableView
{
    /// <summary>적던 것. 같은 사람들과 다시 뽑을 때 되살린다.</summary>
    protected sealed class Draft
    {
        public List<(string Name, string Prize)> Lines = new();
        public bool Last;
        public int Count = 1;
        public string Prize = "";
    }

    private static readonly Dictionary<string, Draft> Drafts = new();

    private readonly VBoxContainer _holder = new();
    private VBoxContainer? _rows;
    private Control? _keyboard;
    private ScrollContainer? _scroll;
    private string _stage = "";

    protected Draft Written { get; private set; } = null!;

    protected Control Canvas { get; private set; } = null!;

    protected bool Running { get; private set; }

    protected sealed override Control MakeBoard() => _holder;

    protected abstract (List<string> Entries, DrawLimits Limits, int Leader, double StartedAt) Head { get; }

    /// <summary>결과도 사람마다 적는가 (사다리).</summary>
    protected abstract bool Prizes { get; }

    /// <summary>이름표 아래의 나머지 설정.</summary>
    protected virtual void Options(VBoxContainer form)
    {
    }

    protected abstract Task<bool> StartAsync();

    /// <summary>뽑는 장면을 <see cref="Canvas"/> 에 그린다 (매번 화면 크기에 맞춰).</summary>
    protected abstract void Paint();

    protected virtual void Touch(Vector2 at)
    {
    }

    protected virtual void Scene(VBoxContainer holder)
    {
    }

    /// <summary>장면 아래의 단추.</summary>
    protected virtual void Buttons()
    {
    }

    protected sealed override void Build()
    {
        var (entries, _, leader, startedAt) = Head;
        Running = startedAt > 0;
        var stage = Running ? $"run{startedAt}" : leader == You ? "setup" : $"wait{leader}";
        if (stage != _stage)
        {
            _stage = stage;
            _holder.Clear();
            (_rows, _keyboard, _scroll) = (null, null, null);
            if (Running) MakeScene();
            else if (leader == You) MakeForm(entries);
            else
            {
                _holder.Alignment = AlignmentMode.Center;
                _holder.Add(Ui.Picture(Ui.Animal(leader, "happy"), 0, 190));
                _holder.Add(Ui.Text(Texts.Get("draw.writing", Who(leader)), 30, center: true));
            }
        }

        if (Running) Buttons();
    }

    private void MakeScene()
    {
        _holder.Alignment = AlignmentMode.Begin;
        Canvas = _holder.Add(new Control { ClipContents = true, SizeFlagsVertical = SizeFlags.ExpandFill, TextureFilter = TextureFilterEnum.LinearWithMipmaps, MouseFilter = MouseFilterEnum.Stop });
        Canvas.Draw += Paint;
        Canvas.GuiInput += e =>
        {
            if (e is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } press) Touch(press.Position);
        };
        Scene(_holder);
    }

    private void MakeForm(List<string> entries)
    {
        var key = $"{Prizes}/{string.Join(",", Room.Players.Select(p => p.UserId))}";
        if (!Drafts.TryGetValue(key, out var draft)) Drafts[key] = draft = new Draft { Lines = entries.Select((n, i) => (n, i == 0 && Prizes ? Texts.Get("common.win") : "")).ToList() };
        Written = draft;
        _holder.Alignment = AlignmentMode.Begin;
        _scroll = _holder.Add(new ScrollContainer { SizeFlagsVertical = SizeFlags.ExpandFill, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, FollowFocus = true });
        var form = _scroll.Add(new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill });
        form.AddThemeConstantOverride("separation", 14);
        _rows = form.Add(new VBoxContainer());
        _rows.AddThemeConstantOverride("separation", 10);
        MakeRows();
        if (Prizes) form.Add(Ui.Text(Texts.Get("draw.prizes_hint_native"), 23, Ui.Soft, center: true));
        Options(form);
        _keyboard = form.Add(new Control());
        var start = _holder.Add(Ui.Button(Texts.Get("draw.start"), async () => { await StartAsync(); }, size: 40));
        start.CustomMinimumSize = new Vector2(0, 104);
        _holder.Add(new Control { CustomMinimumSize = new Vector2(0, 4) });
    }

    private void MakeRows()
    {
        if (_rows is null) return;
        _rows.Clear();
        for (var i = 0; i < Written.Lines.Count; i++)
        {
            var at = i;
            var row = _rows.Add(new HBoxContainer());
            row.AddThemeConstantOverride("separation", 10);
            row.Add(Ui.Avatar(i, size: 64));
            var name = row.Add(Ui.Input(Texts.Get("draw.name"), Written.Lines[i].Name, Head.Limits.Name));
            name.TextChanged += text => Written.Lines[at] = (text, Written.Lines[at].Prize);
            if (Prizes)
            {
                var prize = row.Add(Ui.Input(Texts.Get("draw.pass"), Written.Lines[i].Prize, Head.Limits.Text));
                prize.TextChanged += text => Written.Lines[at] = (Written.Lines[at].Name, text);
            }

            row.Add(Ui.Button("×", () =>
            {
                Written.Lines.RemoveAt(at);
                MakeRows();
            }, plain: true, size: 32)).Disabled = Written.Lines.Count <= 2;
        }

        var full = Written.Lines.Count >= Head.Limits.Entries;
        _rows.Add(Ui.Button(full ? Texts.Get("draw.most_entries", Head.Limits.Entries) : Texts.Get("draw.add_name"), () =>
        {
            Written.Lines.Add(("", ""));
            MakeRows();
        }, plain: true)).Disabled = full;
        Changed();
    }

    /// <summary>줄 수가 바뀌었다.</summary>
    protected virtual void Changed()
    {
    }

    protected Task<bool> SendStart(params (string Name, JsonNode? Value)[] fields)
        => Send("start", fields.Prepend(("names", TextList(Written.Lines.Select(l => l.Name.Trim())))).ToArray());

    protected static JsonArray TextList(IEnumerable<string> texts) => new(texts.Select(t => (JsonNode?)JsonValue.Create(t, BoardJsonContext.Default.String)).ToArray());

    public override void _Process(double delta)
    {
        base._Process(delta);
        if (_keyboard is null || !OS.HasFeature("mobile")) return;

        // 화면 키보드에 입력칸이 가리지 않게 그만큼 아래를 비우고 끌어올린다
        var window = DisplayServer.WindowGetSize();
        var height = DisplayServer.VirtualKeyboardGetHeight() * GetViewportRect().Size.Y / Math.Max(1, window.Y);
        if (Math.Abs(_keyboard.CustomMinimumSize.Y - height) < 1) return;
        _keyboard.CustomMinimumSize = new Vector2(0, height);
        if (height > 0 && GetViewport().GuiGetFocusOwner() is LineEdit focused) Ui.Run(() => LiftAsync(focused, height));
    }

    private async Task LiftAsync(LineEdit input, float keyboard)
    {
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        if (_scroll is not { } scroll || !IsInstanceValid(input) || !input.IsInsideTree()) return;
        var hidden = input.GetGlobalRect().End.Y + 30 - (GetViewportRect().Size.Y - keyboard);
        if (hidden > 0) scroll.ScrollVertical += (int)hidden;
    }

    private int _autoStep;

    /// <summary>확인용: 이름을 더하고(혼자면 가득) 하나를 뺀 뒤 시작한다.</summary>
    protected void AutoSetup()
    {
        string[] names = { Texts.Get("draw.sample_1"), Texts.Get("draw.sample_2"), Texts.Get("draw.sample_3"), Texts.Get("draw.sample_4"), Texts.Get("draw.sample_5"), Texts.Get("draw.sample_6"), Texts.Get("draw.sample_7") };
        var blank = Written.Lines.FindIndex(l => l.Name.Length == 0);
        if (blank >= 0)
        {
            var input = _rows!.GetChild(blank).GetChildren().OfType<LineEdit>().First();
            input.Text = names[blank % names.Length] + (blank > 6 ? "2" : "");
            input.EmitSignal(LineEdit.SignalName.TextChanged, input.Text);
        }
        else if (_autoStep == 0 && Press(Texts.Get("draw.add_name"))) _autoStep = Written.Lines.Count + 1 < (Room.Players.Count == 1 ? Head.Limits.Entries : 4) ? 0 : 1;
        else if (_autoStep == 1 && Press("×")) _autoStep = 2;
        else Press(Texts.Get("draw.start"));
    }

    // ───────── 그리기 도우미 ─────────

    protected int MyEntry => Head.Entries.IndexOf(Room.Players[You].Name);

    protected string NameOf(int entry) => entry == MyEntry ? Texts.Get("common.me") : Head.Entries[entry];

    /// <summary>가운데 맞춘 글. 폭을 넘으면 두 줄까지 나눈다.</summary>
    protected static void Write(Control canvas, string text, Vector2 center, int size, Color color, float width = 0, int lines = 1, Color? outline = null)
    {
        var parts = new List<string> { text };
        if (width > 0)
        {
            parts.Clear();
            var line = "";
            foreach (var letter in text)
            {
                if (line.Length > 0 && Ui.Font.GetStringSize(line + letter, fontSize: size).X > width)
                {
                    parts.Add(line);
                    if (parts.Count == lines) { line = ""; break; }
                    line = "";
                }

                line += letter;
            }

            if (line.Length > 0) parts.Add(line);
        }

        for (var i = 0; i < parts.Count; i++)
        {
            var at = center + new Vector2(-Ui.Font.GetStringSize(parts[i], fontSize: size).X / 2, size * 0.36f + (i - (parts.Count - 1) / 2f) * size * 1.12f);
            if (outline is { } o) canvas.DrawStringOutline(Ui.Font, at, parts[i], fontSize: size, size: size / 3, modulate: o);
            canvas.DrawString(Ui.Font, at, parts[i], fontSize: size, modulate: color);
        }
    }

    /// <summary>공 모양 동물.</summary>
    protected static void Ball(Control canvas, int entry, Vector2 center, float radius, string mood = "idle")
    {
        canvas.DrawCircle(center, radius, Ui.Seat(entry), antialiased: true);
        canvas.DrawCircle(center, radius * 0.86f, Colors.White, antialiased: true);
        canvas.DrawTextureRect(Ui.Animal(entry, mood), new Rect2(center - new Vector2(radius * 0.84f, radius * 0.9f), Vector2.One * radius * 1.68f), false);
    }

    protected static readonly Color Wood = new("f0ae68");
    protected static readonly Color Bark = new("a8652d");

    /// <summary>끝이 둥근 막대.</summary>
    protected static void Bar(Control canvas, Vector2 from, Vector2 to, float width, Color color)
    {
        canvas.DrawLine(from, to, color, width, true);
        canvas.DrawCircle(from, width / 2, color, antialiased: true);
        canvas.DrawCircle(to, width / 2, color, antialiased: true);
    }
}
