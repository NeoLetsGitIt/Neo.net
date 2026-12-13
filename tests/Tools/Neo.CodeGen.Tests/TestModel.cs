using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Tests;

/// <summary>임시 모델 폴더 (neo-codegen.json + *.entity.xml). 테스트가 끝나면 지운다.</summary>
internal sealed class TestModel : IDisposable
{
    public const string DefaultConfig = """
        { "layout": "package", "namespace": "Test", "root": ".", "outputs": {} }
        """;

    public string Directory { get; } = Path.Combine(Path.GetTempPath(), "neo-codegen-tests", Guid.NewGuid().ToString("N"));

    public TestModel(string? config = DefaultConfig)
    {
        System.IO.Directory.CreateDirectory(Directory);
        if (config is not null) File.WriteAllText(Path.Combine(Directory, "neo-codegen.json"), config);
    }

    /// <summary>Domain 안쪽 내용만 받아 파일 하나를 쓴다.</summary>
    public TestModel Domain(string body, string name = "Test", string prefix = "TS", string file = "Test.entity.xml")
    {
        File.WriteAllText(Path.Combine(Directory, file), $"""
            <?xml version="1.0" encoding="utf-8"?>
            <Model xmlns="urn:neo:entity:1">
              <Domain name="{name}" errorPrefix="{prefix}">
            {body}
              </Domain>
            </Model>
            """);
        return this;
    }

    public TestModel Raw(string xml, string file = "Test.entity.xml")
    {
        File.WriteAllText(Path.Combine(Directory, file), xml);
        return this;
    }

    public PipelineResult Analyze(bool allowDrop = false) => Pipeline.Analyze(Directory, allowDrop);

    public PipelineResult Lock(bool allowDrop = false)
    {
        var result = Analyze(allowDrop);
        Assert.False(result.Diagnostics.HasErrors, Describe(result));
        Locking.ModelLock.From(result.Model, result.Lock).Save(Directory);
        return result;
    }

    public void Dispose()
    {
        try { System.IO.Directory.Delete(Directory, recursive: true); } catch (IOException) { }
    }

    public static string Describe(PipelineResult result) => string.Join(Environment.NewLine, result.Diagnostics.Items);
}

internal static class ResultAssert
{
    public static void NoErrors(PipelineResult result)
        => Assert.False(result.Diagnostics.HasErrors, TestModel.Describe(result));

    public static void HasError(PipelineResult result, string code)
        => Assert.True(result.Diagnostics.Items.Any(x => x.Severity == Severity.Error && x.Code == code),
            $"오류 {code} 를 기대했지만 없습니다:{Environment.NewLine}{TestModel.Describe(result)}");

    public static void HasWarning(PipelineResult result, string code)
        => Assert.True(result.Diagnostics.Items.Any(x => x.Severity == Severity.Warning && x.Code == code),
            $"경고 {code} 를 기대했지만 없습니다:{Environment.NewLine}{TestModel.Describe(result)}");
}
