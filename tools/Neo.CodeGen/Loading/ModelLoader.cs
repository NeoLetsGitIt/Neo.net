using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using System.Xml.Schema;
using Neo.CodeGen.Model;
using Neo.CodeGen.Validation;

namespace Neo.CodeGen.Loading;

/// <summary>
/// 모델 폴더의 *.entity.xml 을 읽어 <see cref="EntityModel"/> 을 만든다.
/// 1) XSD 로 구조 검사 → 2) 모델 객체로 변환 (타입 표기 해석 포함). 의미 검사는 <see cref="ModelValidator"/>.
/// 같은 이름의 Domain 이 여러 파일에 있으면 합친다 (schema · errorPrefix 는 같아야 한다).
/// </summary>
public static class ModelLoader
{
    public const string FilePattern = "*.entity.xml";
    public static readonly XNamespace Ns = "urn:neo:entity:1";

    private static readonly Lazy<XmlSchemaSet> Schemas = new(LoadSchemas);

    public static EntityModel Load(string modelDirectory, DiagnosticBag diagnostics)
    {
        var files = Directory.Exists(modelDirectory)
            ? Directory.GetFiles(modelDirectory, FilePattern, SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal).ToArray()
            : [];

        if (files.Length == 0)
        {
            diagnostics.Error(Codes.NoModelFiles, $"모델 파일({FilePattern})이 없습니다: {modelDirectory}", SourceLocation.None);
            return new EntityModel([]);
        }

        var domains = new List<DomainDef>();
        foreach (var file in files)
        {
            var doc = ReadValidated(file, diagnostics);
            if (doc?.Root?.Element(Ns + "Domain") is not { } domainElement) continue;

            var domain = new Reader(DisplayPath(file), diagnostics).Domain(domainElement);
            var existing = domains.FindIndex(d => d.Name == domain.Name);
            if (existing < 0)
            {
                domains.Add(domain);
                continue;
            }

            var prev = domains[existing];
            if (prev.Schema != domain.Schema || prev.ErrorPrefix != domain.ErrorPrefix)
            {
                diagnostics.Error(Codes.DomainMismatch,
                    $"도메인 '{domain.Name}' 의 schema / errorPrefix 가 다른 파일({prev.Location.File})과 다릅니다.", domain.Location);
                continue;
            }

            domains[existing] = prev with
            {
                Description = prev.Description ?? domain.Description,
                Errors = [.. prev.Errors, .. domain.Errors],
                Enums = [.. prev.Enums, .. domain.Enums],
                Entities = [.. prev.Entities, .. domain.Entities],
                Procs = [.. prev.Procs, .. domain.Procs],
            };
        }

        return new EntityModel(domains);
    }

    /// <summary>XSD 검사를 하며 읽는다. 구조 오류가 있으면 null (그 파일은 변환하지 않는다).</summary>
    public static XDocument? ReadValidated(string file, DiagnosticBag diagnostics)
    {
        var display = DisplayPath(file);
        var hasErrors = false;
        var settings = new XmlReaderSettings
        {
            ValidationType = ValidationType.Schema,
            Schemas = Schemas.Value,
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
        };
        settings.ValidationEventHandler += (_, e) =>
        {
            var location = new SourceLocation(display, e.Exception?.LineNumber ?? 0);
            if (e.Severity == XmlSeverityType.Error)
            {
                hasErrors = true;
                diagnostics.Error(Codes.XsdViolation, e.Message, location);
            }
            else
            {
                diagnostics.Warning(Codes.XsdViolation, e.Message, location);
            }
        };

        try
        {
            using var reader = XmlReader.Create(file, settings);
            var doc = XDocument.Load(reader, LoadOptions.SetLineInfo);
            if (doc.Root?.Name != Ns + "Model")
            {
                diagnostics.Error(Codes.XsdViolation, $"루트 요소는 {{{Ns.NamespaceName}}}Model 이어야 합니다.", new SourceLocation(display, 1));
                return null;
            }
            return hasErrors ? null : doc;
        }
        catch (XmlException ex)
        {
            diagnostics.Error(Codes.XmlMalformed, ex.Message, new SourceLocation(display, ex.LineNumber));
            return null;
        }
    }

    private static string DisplayPath(string file)
    {
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, file);
        return relative.StartsWith("..", StringComparison.Ordinal) ? file : relative;
    }

    private static XmlSchemaSet LoadSchemas()
    {
        using var stream = typeof(ModelLoader).Assembly.GetManifestResourceStream("Neo.CodeGen.Schema.Entity.xsd")
            ?? throw new InvalidOperationException("Entity.xsd 리소스를 찾을 수 없습니다.");
        var set = new XmlSchemaSet { XmlResolver = null };
        set.Add(XmlSchema.Read(stream, null)!);
        set.Compile();
        return set;
    }

    /// <summary>XSD 를 통과한 요소를 모델 객체로 바꾼다.</summary>
    private sealed class Reader(string file, DiagnosticBag diagnostics)
    {
        private SourceLocation Loc(XElement e) => new(file, ((IXmlLineInfo)e).HasLineInfo() ? ((IXmlLineInfo)e).LineNumber : 0);

        private static string? Attr(XElement e, string name) => (string?)e.Attribute(name);

        private static string Req(XElement e, string name) => (string)e.Attribute(name)!;

        private static bool Bool(XElement e, string name, bool fallback = false)
            => e.Attribute(name) is { } a ? XmlConvert.ToBoolean(a.Value) : fallback;

        private static int Int(XElement e, string name) => int.Parse(Req(e, name), CultureInfo.InvariantCulture);

        private static IReadOnlyList<string> List(string? text)
            => text is null ? [] : text.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

        private static Engine ParseEngine(string text) => text switch
        {
            "sqlserver" => Engine.SqlServer,
            "postgresql" => Engine.PostgreSql,
            "mysql" => Engine.MySql,
            "mariadb" => Engine.MariaDb,
            _ => throw new InvalidOperationException($"알 수 없는 엔진: {text}"),   // XSD 가 막는다
        };

        private LogicalType Type(XElement e, string attribute)
        {
            var text = Req(e, attribute);
            var type = LogicalType.TryParse(text, out var error);
            if (type is not null) return type;
            diagnostics.Error(Codes.InvalidType, error!, Loc(e));
            return new LogicalType(TypeKind.String, Length: LogicalType.Max);   // 자리 채움 (오류가 이미 기록됨)
        }

        public DomainDef Domain(XElement e)
        {
            var name = Req(e, "name");
            return new DomainDef(
                name,
                Attr(e, "schema") ?? "dbo",
                Req(e, "errorPrefix"),
                Attr(e, "description"),
                [.. e.Elements(Ns + "Error").Select(Error)],
                [.. e.Elements(Ns + "Enum").Select(Enum)],
                [.. e.Elements(Ns + "Entity").Select(Entity)],
                [.. e.Elements(Ns + "Proc").Select(Proc)],
                Loc(e),
                [.. e.Elements(Ns + "Action").Select(Action)]);
        }

        private ActionDef Action(XElement e)
        {
            var api = Req(e, "api");
            var space = api.IndexOf(' ');
            return new ActionDef(
                Req(e, "name"),
                api[..space],
                api[(space + 1)..].Trim(),
                Access(Attr(e, "access")),
                Attr(e, "description"),
                Attr(e, "idempotency") switch
                {
                    "optional" => IdempotencyMode.Optional,
                    "required" => IdempotencyMode.Required,
                    _ => IdempotencyMode.None,
                },
                Attr(e, "rateLimit"),
                e.Element(Ns + "Input") is { } input ? Shape(input) : null,
                e.Element(Ns + "Output") is { } output ? Shape(output) : null,
                e.Element(Ns + "Returns") is { } returns
                    ? [.. List(Req(returns, "codes")).Select(c => int.Parse(c, CultureInfo.InvariantCulture))]
                    : [],
                Loc(e));
        }

        private ActionShapeDef Shape(XElement e) => new(
            Req(e, "name"),
            Bool(e, "many"),
            [.. e.Elements(Ns + "Field").Select(f => new ActionFieldDef(
                Req(f, "name"),
                Type(f, "type"),
                Bool(f, "nullable"),
                Attr(f, "description"),
                Bool(f, "notBlank"),
                Attr(f, "minLength") is { } minLength ? int.Parse(minLength, CultureInfo.InvariantCulture) : null,
                Attr(f, "min") is { } min ? decimal.Parse(min, CultureInfo.InvariantCulture) : null,
                Attr(f, "max") is { } max ? decimal.Parse(max, CultureInfo.InvariantCulture) : null,
                Loc(f)))],
            Loc(e));

        private ErrorDef Error(XElement e) => new(
            Int(e, "code"),
            System.Enum.Parse<ErrorKind>(Req(e, "kind")),
            Req(e, "key"),
            Attr(e, "description"),
            Loc(e));

        private EnumDef Enum(XElement e) => new(
            Req(e, "name"),
            Type(e, "type"),
            Bool(e, "flags"),
            [.. e.Elements(Ns + "Value").Select(v => new EnumValueDef(
                Req(v, "name"),
                long.Parse(Req(v, "value"), CultureInfo.InvariantCulture),
                Attr(v, "description"),
                Loc(v)))],
            Attr(e, "description"),
            Loc(e));

        private EntityDef Entity(XElement e)
        {
            var procedures = e.Element(Ns + "Procedures");
            var crud = procedures?.Element(Ns + "Crud");
            var list = procedures?.Element(Ns + "List");
            var api = e.Element(Ns + "Api");

            return new EntityDef(
                Int(e, "id"),
                Req(e, "name"),
                Attr(e, "table"),
                Attr(e, "plural"),
                Attr(e, "description"),
                [.. e.Elements(Ns + "Field").Select(Field)],
                [.. e.Elements(Ns + "Unique").Select(u => new UniqueDef(Req(u, "name"), List(Req(u, "fields")), Bool(u, "lookup"), Loc(u)))],
                [.. e.Elements(Ns + "Reference").Select(r => new ReferenceDef(
                    Req(r, "name"),
                    List(Req(r, "fields")),
                    Req(r, "entity"),
                    Attr(r, "onDelete") switch { "cascade" => ReferenceAction.Cascade, "setNull" => ReferenceAction.SetNull, _ => ReferenceAction.Restrict },
                    Loc(r)))],
                [.. e.Elements(Ns + "Index").Select(i => new IndexDef(
                    Req(i, "name"),
                    [.. List(Req(i, "fields")).Select(ParseOrdered).Select(o => new IndexColumn(o.Field, o.Descending))],
                    List(Attr(i, "include")),
                    Loc(i)))],
                [.. e.Elements(Ns + "Check").Select(c => new CheckDef(Req(c, "name"), Expression(c.Elements(Ns + "Expression")), Loc(c)))],
                crud is null ? null : new CrudDef(List(Req(crud, "ops")).Select(System.Enum.Parse<CrudOp>).ToHashSet(), Loc(crud)),
                list is null ? null : new ListDef(
                    List(Attr(list, "search")),
                    [.. List(Attr(list, "sort")).Select(ParseSort)],
                    Loc(list),
                    [.. List(Attr(list, "filter")).Select(ParseFilter)],
                    Attr(list, "options")),
                api is null ? null : new ApiDef(
                    Attr(api, "mode") switch { "crud" => ApiMode.Crud, "readonly" => ApiMode.ReadOnly, _ => ApiMode.None },
                    Attr(api, "route"),
                    Access(Attr(api, "read")),
                    Access(Attr(api, "write")),
                    Loc(api),
                    Attr(api, "ifMatch") == "required"),
                Loc(e));
        }

        private FieldDef Field(XElement e)
        {
            var computed = e.Elements(Ns + "Computed").ToList();
            var identity = Bool(e, "identity");
            var type = Type(e, "type");
            var owner = Bool(e, "owner");
            var api = Attr(e, "api") switch
            {
                "read" => ApiAccess.Read,
                "write" => ApiAccess.Write,
                "read,write" => ApiAccess.ReadWrite,
                "none" => ApiAccess.None,
                _ when owner => ApiAccess.None,   // 소유자 = 호출한 사람 자신 — 응답에 넣지 않는다 (필요하면 api="read")
                _ => identity || computed.Count > 0 || type.Kind == TypeKind.RowVersion ? ApiAccess.Read : ApiAccess.ReadWrite,
            };

            return new FieldDef(
                Int(e, "id"),
                Req(e, "name"),
                type,
                Bool(e, "key"),
                identity,
                Bool(e, "nullable"),
                Attr(e, "default") switch
                {
                    null => null,
                    "now" or "utcnow" => DefaultKeyword.UtcNow,   // 시각은 언제나 UTC
                    "current_user" => DefaultKeyword.CurrentUser,
                    "client_host" => DefaultKeyword.ClientHost,
                    "newid" => DefaultKeyword.NewId,
                    var other => throw new InvalidOperationException($"알 수 없는 기본값: {other}"),
                },
                Attr(e, "defaultValue"),
                Attr(e, "collation") is "binary" ? Collation.Binary : null,
                api,
                Attr(e, "apiName"),
                Attr(e, "csName"),
                Attr(e, "description"),
                computed.Count == 0 ? null : Expression(computed),
                Unique(e.Elements(Ns + "DbType").Select(d => (ParseEngine(Req(d, "engine")), d.Value.Trim(), Loc(d))), "DbType 엔진"),
                Loc(e),
                owner,
                Bool(e, "notBlank"),
                Attr(e, "minLength") is { } minLength ? int.Parse(minLength, System.Globalization.CultureInfo.InvariantCulture) : null);
        }

        /// <summary>키가 겹치면 진단을 남기고 첫 값을 쓴다 (ToDictionary 예외 대신).</summary>
        private Dictionary<TKey, string> Unique<TKey>(IEnumerable<(TKey Key, string Value, SourceLocation Location)> items, string what)
            where TKey : notnull
        {
            var result = new Dictionary<TKey, string>();
            foreach (var (key, value, location) in items)
            {
                if (!result.TryAdd(key, value))
                    diagnostics.Error(Codes.DuplicateName, $"{what} '{key}' 이(가) 두 번 있습니다.", location);
            }
            return result;
        }

        private ExpressionDef Expression(IEnumerable<XElement> elements)
        {
            string? generic = null;
            var perEngine = new Dictionary<Engine, string>();
            foreach (var x in elements)
            {
                var text = NormalizeExpression(x.Value);
                if (Attr(x, "engine") is { } engine)
                {
                    if (!perEngine.TryAdd(ParseEngine(engine), text))
                        diagnostics.Error(Codes.DuplicateName, $"엔진 '{engine}' 식이 두 번 있습니다.", Loc(x));
                }
                else if (generic is null)
                {
                    generic = text;
                }
                else
                {
                    diagnostics.Error(Codes.DuplicateName, "엔진을 지정하지 않은 식이 두 번 있습니다.", Loc(x));
                }
            }
            return new ExpressionDef(generic, perEngine);
        }

        /// <summary>여러 줄 식의 줄 앞 들여쓰기를 한 칸으로 합친다 (XML 들여쓰기가 식에 섞이지 않게).</summary>
        private static string NormalizeExpression(string text)
            => string.Join(' ', text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

        private static (string Field, bool Descending) ParseOrdered(string item)
        {
            var parts = item.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return (parts[0], parts.Length > 1 && parts[1] == "desc");
        }

        /// <summary>정렬 항목: <c>필드 [asc|desc] [nulls first|nulls last]</c>.</summary>
        private static SortColumn ParseSort(string item)
        {
            var parts = item.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var nulls = Array.IndexOf(parts, "nulls");
            bool? nullsFirst = nulls > 0 && nulls + 1 < parts.Length ? parts[nulls + 1] == "first" : null;
            return new SortColumn(parts[0], parts.Length > 1 && parts[1] == "desc", nullsFirst);
        }

        /// <summary>거르기 항목: <c>필드[:연산…]</c> — 연산이 없으면 eq.</summary>
        private static FilterDef ParseFilter(string item)
        {
            var parts = item.Split(':', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var ops = FilterOp.None;
            foreach (var op in parts.Skip(1))
            {
                ops |= op switch
                {
                    "in" => FilterOp.In,
                    "range" => FilterOp.Range,
                    "null" => FilterOp.Null,
                    "exists" => FilterOp.Exists,
                    _ => FilterOp.Eq,
                };
            }
            return new FilterDef(parts[0], ops == FilterOp.None ? FilterOp.Eq : ops);
        }

        private static AccessRule Access(string? text) => text switch
        {
            null => AccessRule.Authenticated,   // 기본값: 로그인 필요 (설정 등 비밀이 섞일 수 있는 API 를 기본으로 막는다)
            "public" => AccessRule.Public,
            "authenticated" => AccessRule.Authenticated,
            _ => new AccessRule("policy", text["policy:".Length..]),
        };

        private ProcDef Proc(XElement e)
        {
            var api = Attr(e, "api");
            var (method, path) = api is null ? (null, null) : (api[..api.IndexOf(' ')], api[(api.IndexOf(' ') + 1)..]);
            var result = e.Element(Ns + "Result");

            return new ProcDef(
                Req(e, "ref"),
                Attr(e, "name"),
                method,
                path,
                Access(Attr(e, "access")),
                Attr(e, "description"),
                [.. e.Elements(Ns + "Bind").Select(b => new BindDef(
                    Req(b, "param"),
                    Req(b, "from") switch { "route" => BindSource.Route, "body" => BindSource.Body, _ => BindSource.Query },
                    Loc(b)))],
                List(Attr(e, "exclude")),
                result is null ? null : new ProcResultDef(
                    Attr(result, "name"),
                    Attr(result, "entity"),
                    Bool(result, "many"),
                    [.. result.Elements(Ns + "Column").Select(c => new ProcColumnDef(
                        Req(c, "name"),
                        Type(c, "type"),
                        Bool(c, "nullable"),
                        Attr(c, "description"),
                        Loc(c)))],
                    Loc(result)),
                e.Element(Ns + "Returns") is { } returns
                    ? [.. List(Req(returns, "codes")).Select(c => int.Parse(c, CultureInfo.InvariantCulture))]
                    : [],
                [.. e.Elements(Ns + "Engine").Select(x => new ProcEngineDef(
                    ParseEngine(Req(x, "engine")),
                    Attr(x, "name"),
                    Attr(x, "result") switch
                    {
                        null => null,
                        "output" => ProcResultShape.Output,
                        "scalar" => ProcResultShape.Scalar,
                        "row" => ProcResultShape.Row,
                        _ => ProcResultShape.Rows,
                    },
                    Unique(List(Attr(x, "map")).Select(m => m.Split('=', 2)).Select(p => (p[0].Trim(), p[1].Trim(), Loc(x))), "map 컬럼"),
                    Loc(x)))],
                Loc(e));
        }
    }
}
