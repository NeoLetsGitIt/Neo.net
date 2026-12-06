using Microsoft.OpenApi.Models;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace Neo.Web.OpenApi;

/// <summary>
/// null 이 될 수 없는 속성(int, string, 레코드 등)을 OpenAPI "required" 로 표시한다.
/// 이렇게 해야 TS 클라이언트 생성기(orval 등)가 <c>heroName: string</c> 처럼 선택적(?)이 아닌 타입을 만든다.
/// (C# 의 string? / int? 는 nullable 로 남는다 — SupportNonNullableReferenceTypes 와 함께 쓴다.)
/// </summary>
public sealed class RequiredPropertiesSchemaFilter : ISchemaFilter
{
    public void Apply(OpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema.Properties is null || schema.Properties.Count == 0) return;

        foreach (var (name, property) in schema.Properties)
        {
            if (!property.Nullable)
                schema.Required.Add(name);
        }
    }
}
