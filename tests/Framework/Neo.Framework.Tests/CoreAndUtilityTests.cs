using Neo.Core.Paging;
using Neo.Core.Results;
using Neo.Data.Files.Serialization;
using Neo.Utilities.Conversion;
using Neo.Utilities.Extensions;
using Neo.Utilities.Identifiers;
using Neo.Utilities.Text;

namespace Neo.Framework.Tests;

public class CoreAndUtilityTests
{
    [Fact]
    public void Result_success_and_failure()
    {
        var ok = Result.Success(5).Map(x => x * 2);
        Assert.True(ok.IsSuccess);
        Assert.Equal(10, ok.Value);

        Result<int> fail = Error.NotFound("x.not_found", "없음");
        Assert.True(fail.IsFailure);
        Assert.Equal(ErrorType.NotFound, fail.Error.Type);
        Assert.Throws<InvalidOperationException>(() => fail.Value);
    }

    [Fact]
    public void ResultFactory_creates_generic_failure()
    {
        var r = ResultFactory.Failure<Result<string>>(Error.Failure("e", "m"));
        Assert.True(r.IsFailure);
        Assert.Equal("e", r.Error.Code);
    }

    [Fact]
    public void PageRequest_normalizes_values()
    {
        var p = new PageRequest(0, 10_000);
        Assert.Equal(1, p.Page);
        Assert.Equal(PageRequest.MaxSize, p.Size);
    }

    [Theory]
    [InlineData("UserName", "user_name")]
    [InlineData("HTTPServer", "http_server")]
    [InlineData("userId2Value", "user_id2_value")]
    public void ToSnakeCase(string input, string expected) => Assert.Equal(expected, input.ToSnakeCase());

    [Fact]
    public void Masking()
    {
        Assert.Equal("010****5678", "01012345678".Mask(3, 4));
        Assert.Equal("ho**@test.com", "hong@test.com".MaskEmail());
    }

    [Fact]
    public void SafeConvert_returns_default_on_invalid()
    {
        Assert.Equal(1234, "1,234".ToInt());
        Assert.Equal(-1, "abc".ToInt(-1));
        Assert.True("Y".ToBool());
        Assert.Equal(DayOfWeek.Monday, "monday".ToEnum(DayOfWeek.Sunday));
    }

    [Fact]
    public void KoreanHelper()
    {
        Assert.True(Neo.Utilities.Text.KoreanHelper.IsValidBusinessNumber("220-81-62517"));
        Assert.False(Neo.Utilities.Text.KoreanHelper.IsValidBusinessNumber("220-81-62518"));
        Assert.Equal("010-1234-5678", Neo.Utilities.Text.KoreanHelper.FormatPhoneNumber("01012345678"));
        Assert.Equal("02-123-4567", Neo.Utilities.Text.KoreanHelper.FormatPhoneNumber("021234567"));
        Assert.Equal("사과를", Neo.Utilities.Text.KoreanHelper.WithJosa("사과", "을", "를"));
        Assert.Equal("수박을", Neo.Utilities.Text.KoreanHelper.WithJosa("수박", "을", "를"));
    }

    [Fact]
    public void SequentialGuids_are_unique()
    {
        var ids = Enumerable.Range(0, 1000).Select(_ => IdGenerator.NewSequentialGuid()).ToHashSet();
        Assert.Equal(1000, ids.Count);
        Assert.Equal(12, IdGenerator.NewShortId().Length);
    }

    [Fact]
    public void DateTime_to_kst()
    {
        var utc = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Assert.Equal(9, utc.ToKst().Hour);
    }

    [Fact]
    public void Json_roundtrips_domain_entity_with_private_members_and_korean()
    {
        var item = Item.Create("한글 상품", 1200m);
        var json = JsonDataSerializer.Default.Serialize(item);

        Assert.Contains("한글 상품", json);              // 한글 이스케이프 안 함
        Assert.DoesNotContain("domainEvents", json);   // 도메인 이벤트 제외

        var restored = JsonDataSerializer.Default.Deserialize<Item>(json)!;
        Assert.Equal(item.Id, restored.Id);
        Assert.Equal("한글 상품", restored.Name);
        Assert.Equal(1200m, restored.Price);
    }

    [Fact]
    public void Xml_roundtrips_poco()
    {
        var list = new List<Setting> { new() { Id = "theme", Value = "dark" } };
        var xml = XmlDataSerializer.Default.Serialize(list);
        var restored = XmlDataSerializer.Default.Deserialize<List<Setting>>(xml)!;
        Assert.Equal("dark", Assert.Single(restored).Value);
    }

    private sealed class Row
    {
        public string Name { get; set; } = string.Empty;
        public int Qty { get; set; }
        public decimal? Price { get; set; }
    }

    [Fact]
    public void Csv_handles_quotes_commas_and_newlines()
    {
        var rows = new[]
        {
            new Row { Name = "키보드, 무선", Qty = 2, Price = 59000.5m },
            new Row { Name = "say \"hi\"\nnext", Qty = 1, Price = null },
        };

        var csv = CsvConverter.Write(rows);
        var back = CsvConverter.Read<Row>(csv);

        Assert.Equal(2, back.Count);
        Assert.Equal("키보드, 무선", back[0].Name);
        Assert.Equal(59000.5m, back[0].Price);
        Assert.Equal("say \"hi\"\nnext", back[1].Name);
        Assert.Null(back[1].Price);
    }
}
