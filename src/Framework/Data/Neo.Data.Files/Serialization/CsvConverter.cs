using System.Globalization;
using System.Reflection;
using System.Text;
using Neo.Utilities.Conversion;

namespace Neo.Data.Files.Serialization;

/// <summary>
/// 간단한 CSV 변환기 (RFC 4180: 따옴표, 이스케이프된 따옴표, 필드 내 줄바꿈 지원).
/// 첫 행은 헤더이며 public 속성 이름과 대소문자 무시로 매핑된다.
/// </summary>
public static class CsvConverter
{
    public static string Write<T>(IEnumerable<T> rows, char delimiter = ',')
    {
        var properties = GetProperties(typeof(T)).Where(p => p.CanRead).ToArray();
        var sb = new StringBuilder();

        sb.AppendJoin(delimiter, properties.Select(p => Escape(p.Name, delimiter))).Append("\r\n");
        foreach (var row in rows)
        {
            sb.AppendJoin(delimiter, properties.Select(p => Escape(Format(p.GetValue(row)), delimiter))).Append("\r\n");
        }

        return sb.ToString();
    }

    public static List<T> Read<T>(string csv, char delimiter = ',') where T : new()
    {
        var records = Parse(csv, delimiter);
        var result = new List<T>();
        if (records.Count == 0) return result;

        var properties = GetProperties(typeof(T)).Where(p => p.CanWrite).ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        var header = records[0];

        foreach (var record in records.Skip(1))
        {
            if (record.Count == 1 && record[0].Length == 0) continue; // 빈 줄
            var item = new T();
            for (var i = 0; i < header.Count && i < record.Count; i++)
            {
                if (properties.TryGetValue(header[i].Trim(), out var property))
                    property.SetValue(item, SafeConvert.ChangeType(record[i], property.PropertyType));
            }

            result.Add(item);
        }

        return result;
    }

    /// <summary>CSV 를 행/열 문자열 목록으로 파싱한다.</summary>
    public static List<List<string>> Parse(string csv, char delimiter = ',')
    {
        var records = new List<List<string>>();
        var record = new List<string>();
        var field = new StringBuilder();
        var inQuotes = false;
        var start = csv.Length > 0 && csv[0] == '﻿' ? 1 : 0; // BOM

        for (var i = start; i < csv.Length; i++)
        {
            var c = csv[i];
            if (inQuotes)
            {
                if (c == '"')
                {
                    if (i + 1 < csv.Length && csv[i + 1] == '"')
                    {
                        field.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    field.Append(c);
                }
            }
            else if (c == '"')
            {
                inQuotes = true;
            }
            else if (c == delimiter)
            {
                record.Add(field.ToString());
                field.Clear();
            }
            else if (c == '\r' || c == '\n')
            {
                if (c == '\r' && i + 1 < csv.Length && csv[i + 1] == '\n') i++;
                record.Add(field.ToString());
                field.Clear();
                records.Add(record);
                record = new List<string>();
            }
            else
            {
                field.Append(c);
            }
        }

        if (field.Length > 0 || record.Count > 0)
        {
            record.Add(field.ToString());
            records.Add(record);
        }

        return records;
    }

    private static PropertyInfo[] GetProperties(Type type)
        => type.GetProperties(BindingFlags.Instance | BindingFlags.Public)
            .Where(p => p.GetIndexParameters().Length == 0)
            .ToArray();

    private static string Format(object? value) => value switch
    {
        null => string.Empty,
        DateTime dt => dt.ToString("O", CultureInfo.InvariantCulture),
        DateTimeOffset dto => dto.ToString("O", CultureInfo.InvariantCulture),
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? string.Empty,
    };

    private static string Escape(string value, char delimiter)
        => value.IndexOfAny(new[] { delimiter, '"', '\r', '\n' }) >= 0
            ? "\"" + value.Replace("\"", "\"\"") + "\""
            : value;
}
