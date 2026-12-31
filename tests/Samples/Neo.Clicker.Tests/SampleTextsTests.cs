using System.Text.Json;
using System.Text.RegularExpressions;

namespace Neo.Clicker.Tests;

/// <summary>화면 · 서버의 글은 문구 파일에만 있고, 코드가 찾는 키는 모두 그 파일에 있다 (Clicker · Chess · Drop · Wander).</summary>
public partial class SampleTextsTests
{
    private static readonly JsonDocumentOptions Json = new() { CommentHandling = JsonCommentHandling.Skip };

    [Theory]
    [InlineData("Clicker/godot", "Clicker/godot/localization/clicker.ko.json")]
    [InlineData("Clicker/Neo.Clicker.Server", "Clicker/Neo.Clicker.Server/Localization/clicker-server.ko.json")]
    [InlineData("Chess/godot", "Chess/godot/localization/chess.ko.json")]
    [InlineData("Chess/Neo.Chess.Server", "Chess/Neo.Chess.Server/Localization/chess-server.ko.json")]
    [InlineData("Drop/Neo.Drop.Server", "Drop/Neo.Drop.Server/Localization/drop-server.ko.json")]
    [InlineData("World/godot", "World/godot/localization/wander.ko.json")]
    [InlineData("World/godot3d", "World/godot/localization/wander.ko.json")]
    public void Code_only_asks_for_texts_that_exist(string code, string texts)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(root!.FullName, "Directory.Packages.props"))) root = root.Parent;
        var samples = Path.Combine(root.FullName, "samples");
        using var catalog = JsonDocument.Parse(File.ReadAllText(Path.Combine(samples, texts)), Json);
        var sources = Directory.EnumerateFiles(Path.Combine(samples, code), "*.cs").Where(f => !Path.GetFileName(f).StartsWith("Scenario", StringComparison.Ordinal)).Select(File.ReadAllText).ToList();

        var asked = sources.SelectMany(s => Asked().Matches(s)).Select(m => m.Groups[1].Value).ToHashSet();
        Assert.NotEmpty(asked);
        Assert.All(asked, key => Assert.True(catalog.RootElement.TryGetProperty(key, out _), key));
    }

    [GeneratedRegex(@"Texts?\.(?:Get|Find)\(\s*""([^""{]+[^.""{])""[,)]")]
    private static partial Regex Asked();
}
