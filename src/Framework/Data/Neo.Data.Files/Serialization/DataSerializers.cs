using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using System.Text.Unicode;
using System.Xml;
using System.Xml.Serialization;

namespace Neo.Data.Files.Serialization;

public enum DataFormat
{
    Json = 0,
    Xml = 1,
}

/// <summary>형식에 독립적인 직렬화기. 파일 저장소/설정/캐시 등에서 공통으로 사용한다.</summary>
public interface IDataSerializer
{
    DataFormat Format { get; }

    string FileExtension { get; }

    string Serialize<T>(T value);

    T? Deserialize<T>(string content);
}

/// <summary>
/// System.Text.Json 직렬화기.
/// 한글을 이스케이프하지 않고, private setter / non-public 기본 생성자를 가진 도메인 엔터티도 처리한다.
/// </summary>
public sealed class JsonDataSerializer : IDataSerializer
{
    public JsonDataSerializer(JsonSerializerOptions? options = null)
    {
        Options = options ?? CreateDefaultOptions();
    }

    public static JsonDataSerializer Default { get; } = new();

    public JsonSerializerOptions Options { get; }

    public DataFormat Format => DataFormat.Json;

    public string FileExtension => ".json";

    public string Serialize<T>(T value) => JsonSerializer.Serialize(value, Options);

    public T? Deserialize<T>(string content) => string.IsNullOrWhiteSpace(content) ? default : JsonSerializer.Deserialize<T>(content, Options);

    public static JsonSerializerOptions CreateDefaultOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.Create(UnicodeRanges.All),
            TypeInfoResolver = new DefaultJsonTypeInfoResolver { Modifiers = { NonPublicMemberModifier.Apply } },
        };
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    /// <summary>non-public setter 와 non-public 기본 생성자를 사용할 수 있게 한다.</summary>
    private static class NonPublicMemberModifier
    {
        public static void Apply(JsonTypeInfo typeInfo)
        {
            if (typeInfo.Kind != JsonTypeInfoKind.Object) return;

            var type = typeInfo.Type;
            if (typeInfo.CreateObject is null && !type.IsAbstract && !type.IsInterface
                && type.GetConstructors(BindingFlags.Instance | BindingFlags.Public).Length == 0)
            {
                var ctor = type.GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, Type.EmptyTypes);
                if (ctor is not null) typeInfo.CreateObject = () => ctor.Invoke(null);
            }

            foreach (var property in typeInfo.Properties)
            {
                if (property.Set is not null || property.AttributeProvider is not PropertyInfo pi) continue;

                var setter = pi.GetSetMethod(nonPublic: true)
                             ?? pi.DeclaringType?.GetProperty(pi.Name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetSetMethod(nonPublic: true);
                if (setter is not null)
                    property.Set = (obj, value) => setter.Invoke(obj, new[] { value });
            }
        }
    }
}

/// <summary>
/// XmlSerializer 기반 직렬화기. public 기본 생성자와 public get/set 속성만 직렬화된다 (POCO/설정 파일용).
/// </summary>
public sealed class XmlDataSerializer : IDataSerializer
{
    private static readonly ConcurrentDictionary<Type, XmlSerializer> Serializers = new();

    private static readonly XmlWriterSettings WriterSettings = new()
    {
        Indent = true,
        Encoding = new UTF8Encoding(false),
        OmitXmlDeclaration = false,
    };

    public static XmlDataSerializer Default { get; } = new();

    public DataFormat Format => DataFormat.Xml;

    public string FileExtension => ".xml";

    public string Serialize<T>(T value)
    {
        var serializer = Serializers.GetOrAdd(typeof(T), t => new XmlSerializer(t));
        var namespaces = new XmlSerializerNamespaces();
        namespaces.Add(string.Empty, string.Empty);

        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, WriterSettings))
        {
            serializer.Serialize(writer, value, namespaces);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    public T? Deserialize<T>(string content)
    {
        if (string.IsNullOrWhiteSpace(content)) return default;
        var serializer = Serializers.GetOrAdd(typeof(T), t => new XmlSerializer(t));
        using var reader = XmlReader.Create(new StringReader(content), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
        return (T?)serializer.Deserialize(reader);
    }
}

public static class DataSerializers
{
    public static IDataSerializer Get(DataFormat format) => format switch
    {
        DataFormat.Json => JsonDataSerializer.Default,
        DataFormat.Xml => XmlDataSerializer.Default,
        _ => throw new ArgumentOutOfRangeException(nameof(format)),
    };

    /// <summary>확장자로 형식을 추론한다 (.json / .xml).</summary>
    public static DataFormat FromPath(string path) => Path.GetExtension(path).ToLowerInvariant() switch
    {
        ".xml" => DataFormat.Xml,
        _ => DataFormat.Json,
    };
}
