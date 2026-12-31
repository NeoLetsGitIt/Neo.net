using Microsoft.Extensions.Hosting.Internal;
using Neo.Ai;

namespace Neo.Framework.Tests;

public sealed class AiPromptsTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("neo-prompts").FullName;
    private readonly AiPrompts _prompts;

    public AiPromptsTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, AiPrompts.Folder));
        File.WriteAllText(Path.Combine(_root, AiPrompts.Folder, "look.md"), "최대 {max}개만 고릅니다.\r\n{more}");
        File.WriteAllText(Path.Combine(_root, AiPrompts.Folder, "look.json"), """{"type":"object","description":"최대 {max}개"}""");
        _prompts = new AiPrompts(new HostingEnvironment { ContentRootPath = _root });
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Slots_are_filled_and_other_braces_stay()
    {
        Assert.Equal("최대 6개만 고릅니다.\n끝", _prompts.Get("look.md", ("max", 6), ("more", "끝")));
        Assert.Equal("""{"type":"object","description":"최대 6개"}""", _prompts.Get("look.json", ("max", 6)));
    }

    [Fact]
    public void An_edited_file_in_the_settings_folder_wins()
    {
        var edited = Directory.CreateDirectory(Path.Combine(_root, "settings", AiPrompts.Folder));
        File.WriteAllText(Path.Combine(edited.FullName, "look.md"), "많아야 {max}개");
        Assert.Equal("많아야 6개", _prompts.Get("look.md", ("max", 6)));
    }

    [Fact]
    public void Missing_value_is_an_error()
        => Assert.Contains("{more}", Assert.Throws<InvalidOperationException>(() => _prompts.Get("look.md", ("max", 6))).Message);
}
