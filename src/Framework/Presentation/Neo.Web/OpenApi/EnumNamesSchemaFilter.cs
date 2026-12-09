using Microsoft.OpenApi.Any;
using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Neo.Web.OpenApi;

/// <summary>
/// 숫자로 주고받는 enum 에 이름을 붙인다 (<c>x-enum-varnames</c>). TS 클라이언트 생성기(orval)가
/// <c>NUMBER_0</c> 대신 <c>Low: 0</c> 처럼 C# 이름으로 상수를 만든다. 값 · JSON 은 그대로 숫자다.
/// </summary>
public sealed class EnumNamesSchemaFilter : ISchemaFilter
{
    public void Apply(OpenApiSchema schema, SchemaFilterContext context)
    {
        var type = Nullable.GetUnderlyingType(context.Type) ?? context.Type;
        if (!type.IsEnum || schema.Enum is not { Count: > 0 }) return;

        var names = new OpenApiArray();
        foreach (var value in schema.Enum)
        {
            // 문자열로 내보내는 enum (JsonStringEnumConverter) 은 이미 이름이다
            if (value is not (OpenApiInteger or OpenApiLong)) return;
            var number = value is OpenApiInteger i ? i.Value : ((OpenApiLong)value).Value;
            var name = Enum.GetName(type, Enum.ToObject(type, number));
            if (name is null) return;
            names.Add(new OpenApiString(name));
        }
        schema.Extensions["x-enum-varnames"] = names;
    }
}
