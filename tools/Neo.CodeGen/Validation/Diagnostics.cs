using Neo.CodeGen.Model;

namespace Neo.CodeGen.Validation;

public enum Severity
{
    Info,
    Warning,
    Error,
}

/// <summary>검사 결과 한 건. Code 는 테스트 · 문서에서 찾기 쉬운 고정 번호 (NEO1xxx 구조, NEO2xxx 의미, NEO3xxx 잠금 파일).</summary>
public sealed record Diagnostic(Severity Severity, string Code, string Message, SourceLocation Location)
{
    public override string ToString()
    {
        var where = Location.File.Length > 0 ? $"{Location}: " : "";
        return $"{where}{Severity.ToString().ToLowerInvariant()} {Code}: {Message}";
    }
}

public sealed class DiagnosticBag
{
    private readonly List<Diagnostic> _items = [];

    public IReadOnlyList<Diagnostic> Items => _items;

    public bool HasErrors => _items.Any(d => d.Severity == Severity.Error);

    public void Error(string code, string message, SourceLocation location) => _items.Add(new(Severity.Error, code, message, location));

    public void Warning(string code, string message, SourceLocation location) => _items.Add(new(Severity.Warning, code, message, location));

    public void Info(string code, string message, SourceLocation location) => _items.Add(new(Severity.Info, code, message, location));

    public void AddRange(IEnumerable<Diagnostic> items) => _items.AddRange(items);
}

/// <summary>진단 코드 목록 (한 곳에서 관리).</summary>
public static class Codes
{
    // 구조 (XML / XSD)
    public const string XmlMalformed = "NEO1001";
    public const string XsdViolation = "NEO1002";
    public const string NoModelFiles = "NEO1003";
    public const string DomainMismatch = "NEO1004";
    public const string ConfigInvalid = "NEO1005";

    // 의미
    public const string DuplicateName = "NEO2001";
    public const string DuplicateId = "NEO2002";
    public const string InvalidType = "NEO2003";
    public const string UnknownEnum = "NEO2004";
    public const string UnknownField = "NEO2005";
    public const string KeyRule = "NEO2006";
    public const string IdentityRule = "NEO2007";
    public const string ComputedRule = "NEO2008";
    public const string DefaultRule = "NEO2009";
    public const string ApiRule = "NEO2010";
    public const string DuplicateOperationId = "NEO2011";
    public const string ErrorCodeRule = "NEO2012";
    public const string EnumRule = "NEO2013";
    public const string ProcRule = "NEO2014";
    public const string CollationRule = "NEO2015";
    public const string ListRule = "NEO2016";
    public const string DuplicateDbObject = "NEO2017";
    public const string ProcSignature = "NEO2018";
    public const string ProcMissingEngine = "NEO2019";
    public const string RefactorLogConflict = "NEO2020";
    public const string RowVersionRule = "NEO2021";
    public const string EfUnsupported = "NEO2022";
    public const string ReferenceRule = "NEO2023";
    public const string OwnerRule = "NEO2024";
    public const string ClientRule = "NEO2025";
    public const string ActionRule = "NEO2026";

    // 잠금 파일 (model.lock.json) 과의 비교
    public const string LockInvalid = "NEO3001";
    public const string FieldAdded = "NEO3002";
    public const string FieldRenamed = "NEO3003";
    public const string FieldTypeChanged = "NEO3004";
    public const string FieldDropped = "NEO3005";
    public const string IdReused = "NEO3006";
    public const string EntityAdded = "NEO3007";
    public const string EntityRenamed = "NEO3008";
    public const string EntityDropped = "NEO3009";
}
