using System.Globalization;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Neo.CodeGen.Model;

namespace Neo.CodeGen.Loading;

/// <summary>손으로 쓴 SP 의 파라미터 하나 (.sql 에서 읽은 그대로).</summary>
/// <param name="Name">@ 를 뺀 이름 (ConfigPath).</param>
/// <param name="SqlType">원문 타입 (NVARCHAR(700)) — 진단 메시지용.</param>
/// <param name="Type">논리 타입. 대응하는 타입이 없으면 null.</param>
public sealed record ProcParameterSignature(string Name, string SqlType, LogicalType? Type, bool Output, bool HasDefault, SourceLocation Location);

/// <summary>
/// 손으로 쓴 SP 의 시그니처. ScriptDom 으로 CREATE PROCEDURE 를 파싱해 얻는다.
/// <see cref="ResultSets"/> 는 결과를 돌려주는 SELECT 들의 열 이름 (이름을 알 수 없는 열이 하나라도 있으면 그 SELECT 는 null),
/// <see cref="ReturnCodes"/> 는 @ERROR_* 변수 선언값과 RETURN 리터럴.
/// </summary>
public sealed record ProcSignature(
    string Schema,
    string Name,
    IReadOnlyList<ProcParameterSignature> Parameters,
    IReadOnlyList<IReadOnlyList<string>?> ResultSets,
    IReadOnlySet<int> ReturnCodes,
    SourceLocation Location)
{
    public ProcParameterSignature? Find(string name)
        => Parameters.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
}

/// <summary>.sql 파일에서 CREATE PROCEDURE 를 찾아 시그니처를 읽는다 (SQL Server 프로젝트 폴더 기준).</summary>
public static class SqlServerProcedureReader
{
    /// <summary>
    /// 폴더 아래(bin · obj · 생성 파일 제외)에서 이름이 맞는 프로시저를 찾는다. 파싱은 이름이 들어 있는 파일만 한다.
    /// 돌려주는 값: 이름(대소문자 무시) → 시그니처, 파싱 오류 목록.
    /// </summary>
    public static (IReadOnlyDictionary<string, ProcSignature> Found, IReadOnlyList<(string File, int Line, string Message)> Errors) Read(
        string directory, IReadOnlyCollection<string> names)
    {
        var found = new Dictionary<string, ProcSignature>(StringComparer.OrdinalIgnoreCase);
        var errors = new List<(string, int, string)>();
        if (names.Count == 0 || !Directory.Exists(directory)) return (found, errors);

        foreach (var file in SourceFiles(directory))
        {
            var text = File.ReadAllText(file);
            if (!names.Any(n => text.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;

            foreach (var signature in Parse(file, text, errors))
            {
                if (names.Contains(signature.Name, StringComparer.OrdinalIgnoreCase))
                    found.TryAdd(signature.Name, signature);
            }
        }
        return (found, errors);
    }

    private static IEnumerable<string> SourceFiles(string directory)
        => Directory.EnumerateFiles(directory, "*.sql", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".g.sql", StringComparison.OrdinalIgnoreCase))
            .Where(f => Path.GetRelativePath(directory, f).Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .SkipLast(1).All(part => !part.Equals("bin", StringComparison.OrdinalIgnoreCase) && !part.Equals("obj", StringComparison.OrdinalIgnoreCase)))
            .Order(StringComparer.Ordinal);

    /// <summary>스크립트 한 개의 CREATE PROCEDURE 들 (테스트에서도 쓴다).</summary>
    public static IReadOnlyList<ProcSignature> Parse(string file, string text, List<(string File, int Line, string Message)> errors)
    {
        var parser = new TSql170Parser(initialQuotedIdentifiers: true);
        using var reader = new StringReader(text);
        var fragment = parser.Parse(reader, out var parseErrors);
        foreach (var e in parseErrors)
            errors.Add((file, e.Line, e.Message));
        if (parseErrors.Count > 0) return [];

        var visitor = new ProcedureVisitor(file);
        fragment.Accept(visitor);
        return visitor.Procedures;
    }

    private sealed class ProcedureVisitor(string file) : TSqlFragmentVisitor
    {
        public List<ProcSignature> Procedures { get; } = [];

        public override void ExplicitVisit(CreateProcedureStatement node) => Add(node);

        public override void ExplicitVisit(CreateOrAlterProcedureStatement node) => Add(node);

        private void Add(ProcedureStatementBody node)
        {
            var name = node is CreateProcedureStatement c ? c.ProcedureReference.Name
                : ((CreateOrAlterProcedureStatement)node).ProcedureReference.Name;

            var parameters = node.Parameters.Select(p => new ProcParameterSignature(
                p.VariableName.Value.TrimStart('@'),
                Script(p.DataType),
                MapType(p.DataType),
                p.Modifier == ParameterModifier.Output,
                p.Value is not null,
                new SourceLocation(file, p.StartLine))).ToList();

            var body = new BodyVisitor();
            node.StatementList?.Accept(body);

            Procedures.Add(new ProcSignature(
                name.SchemaIdentifier?.Value ?? "dbo",
                name.BaseIdentifier.Value,
                parameters,
                body.ResultSets,
                body.ReturnCodes,
                new SourceLocation(file, node.StartLine)));
        }
    }

    /// <summary>결과를 돌려주는 SELECT · 반환 코드를 모은다.</summary>
    private sealed class BodyVisitor : TSqlFragmentVisitor
    {
        public List<IReadOnlyList<string>?> ResultSets { get; } = [];
        public HashSet<int> ReturnCodes { get; } = [];

        public override void Visit(SelectStatement node)
        {
            if (node.Into is not null || node.QueryExpression is not QuerySpecification query) return;
            if (query.SelectElements.Any(e => e is SelectSetVariable)) return;   // SELECT @x = … (변수 대입)

            var names = new List<string>();
            foreach (var element in query.SelectElements)
            {
                var name = element switch
                {
                    SelectScalarExpression { ColumnName: { } alias } => alias.Value,
                    SelectScalarExpression { Expression: ColumnReferenceExpression { MultiPartIdentifier: { } id } } => id.Identifiers[^1].Value,
                    _ => null,
                };
                if (name is null)
                {
                    ResultSets.Add(null);   // 이름 없는 열 · * → 검사할 수 없다
                    return;
                }
                names.Add(name);
            }
            ResultSets.Add(names);
        }

        public override void Visit(DeclareVariableElement node)
        {
            if (node.VariableName.Value.StartsWith("@ERROR_", StringComparison.OrdinalIgnoreCase) && Integer(node.Value) is { } code)
                ReturnCodes.Add(code);
        }

        public override void Visit(ReturnStatement node)
        {
            if (Integer(node.Expression) is { } code) ReturnCodes.Add(code);
        }

        private static int? Integer(ScalarExpression? expression)
            => expression is IntegerLiteral literal && int.TryParse(literal.Value, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    }

    private static string Script(DataTypeReference type)
    {
        new Sql170ScriptGenerator(new SqlScriptGeneratorOptions { KeywordCasing = KeywordCasing.Uppercase }).GenerateScript(type, out var text);
        return text;
    }

    /// <summary>SQL Server 타입 → 논리 타입 (생성기가 다루는 것만).</summary>
    public static LogicalType? MapType(DataTypeReference type)
    {
        if (type is UserDataTypeReference user)
            return user.Name.BaseIdentifier.Value.Equals("sysname", StringComparison.OrdinalIgnoreCase) ? new LogicalType(TypeKind.SysName, Length: LogicalType.SysNameLength) : null;
        if (type is not SqlDataTypeReference sql) return null;

        var args = sql.Parameters.Select(p => p is MaxLiteral ? LogicalType.Max : int.Parse(p.Value, CultureInfo.InvariantCulture)).ToList();
        int? Arg(int i) => i < args.Count ? args[i] : null;

        return sql.SqlDataTypeOption switch
        {
            SqlDataTypeOption.Bit => new LogicalType(TypeKind.Bool),
            SqlDataTypeOption.TinyInt => new LogicalType(TypeKind.UInt8),
            SqlDataTypeOption.SmallInt => new LogicalType(TypeKind.Int16),
            SqlDataTypeOption.Int => new LogicalType(TypeKind.Int32),
            SqlDataTypeOption.BigInt => new LogicalType(TypeKind.Int64),
            SqlDataTypeOption.Real => new LogicalType(TypeKind.Float32),
            SqlDataTypeOption.Float => new LogicalType(Arg(0) is <= 24 ? TypeKind.Float32 : TypeKind.Float64),
            SqlDataTypeOption.Decimal or SqlDataTypeOption.Numeric => new LogicalType(TypeKind.Decimal, Precision: Arg(0) ?? 18, Scale: Arg(1) ?? 0),
            SqlDataTypeOption.NVarChar or SqlDataTypeOption.VarChar or SqlDataTypeOption.NChar or SqlDataTypeOption.Char
                => new LogicalType(TypeKind.String, Length: Arg(0) ?? 1),
            SqlDataTypeOption.DateTime2 => new LogicalType(TypeKind.DateTime, Precision: Arg(0) ?? 7),
            SqlDataTypeOption.DateTime => new LogicalType(TypeKind.DateTime, Precision: 3),
            SqlDataTypeOption.SmallDateTime => new LogicalType(TypeKind.DateTime, Precision: 0),
            SqlDataTypeOption.DateTimeOffset => new LogicalType(TypeKind.DateTimeOffset, Precision: Arg(0) ?? 7),
            SqlDataTypeOption.Date => new LogicalType(TypeKind.Date),
            SqlDataTypeOption.UniqueIdentifier => new LogicalType(TypeKind.Guid),
            SqlDataTypeOption.VarBinary or SqlDataTypeOption.Binary => new LogicalType(TypeKind.Binary, Length: Arg(0) ?? 1),
            _ => null,
        };
    }
}
