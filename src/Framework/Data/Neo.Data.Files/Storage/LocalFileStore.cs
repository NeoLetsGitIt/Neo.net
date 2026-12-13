using System.IO.Enumeration;
using System.Text;
using Neo.Data.Files.Serialization;
using Neo.Utilities.IO;

namespace Neo.Data.Files.Storage;

/// <summary>
/// 파일 저장소 추상화. 경로는 루트 기준 상대 경로이며 구분자는 '/' 이다.
/// 구현: 로컬 디스크(<see cref="LocalFileStore"/>), Azure Blob(Neo.Data.Files.Azure), S3/MinIO(Neo.Data.Files.S3).
/// </summary>
public interface IFileStore
{
    Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default);

    Task<string?> ReadTextAsync(string path, CancellationToken cancellationToken = default);

    Task WriteTextAsync(string path, string content, CancellationToken cancellationToken = default);

    Task<byte[]?> ReadBytesAsync(string path, CancellationToken cancellationToken = default);

    Task WriteBytesAsync(string path, byte[] content, CancellationToken cancellationToken = default);

    /// <summary>파일을 연다. 없으면 null. 호출자가 Dispose 해야 한다.</summary>
    Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default);

    Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default);

    /// <summary>파일 목록 (루트 기준 상대 경로). searchPattern 은 파일 이름에 대한 '*', '?' 와일드카드.</summary>
    Task<IReadOnlyList<string>> ListAsync(string? directory = null, string searchPattern = "*", bool recursive = false, CancellationToken cancellationToken = default);

    /// <summary>파일을 읽어 역직렬화한다. 형식은 확장자(.json/.xml)로 추론한다.</summary>
    Task<T?> ReadObjectAsync<T>(string path, CancellationToken cancellationToken = default);

    Task WriteObjectAsync<T>(string path, T value, CancellationToken cancellationToken = default);
}

/// <summary>
/// 저장소 구현의 공통 기반. 구현체는 스트림 기반 기본 연산 5개만 구현하면 된다.
/// </summary>
public abstract class FileStoreBase : IFileStore
{
    protected static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    public abstract Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default);

    public abstract Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default);

    public abstract Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default);

    public abstract Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default);

    public abstract Task<IReadOnlyList<string>> ListAsync(string? directory = null, string searchPattern = "*", bool recursive = false, CancellationToken cancellationToken = default);

    public virtual async Task<byte[]?> ReadBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        await using var stream = await OpenReadAsync(path, cancellationToken).ConfigureAwait(false);
        if (stream is null) return null;
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken).ConfigureAwait(false);
        return buffer.ToArray();
    }

    public virtual async Task WriteBytesAsync(string path, byte[] content, CancellationToken cancellationToken = default)
    {
        using var stream = new MemoryStream(content, writable: false);
        await SaveAsync(path, stream, cancellationToken).ConfigureAwait(false);
    }

    public virtual async Task<string?> ReadTextAsync(string path, CancellationToken cancellationToken = default)
    {
        var bytes = await ReadBytesAsync(path, cancellationToken).ConfigureAwait(false);
        return bytes is null ? null : Encoding.UTF8.GetString(bytes).TrimStart('﻿');
    }

    public virtual Task WriteTextAsync(string path, string content, CancellationToken cancellationToken = default)
        => WriteBytesAsync(path, Utf8NoBom.GetBytes(content), cancellationToken);

    public async Task<T?> ReadObjectAsync<T>(string path, CancellationToken cancellationToken = default)
    {
        var text = await ReadTextAsync(path, cancellationToken).ConfigureAwait(false);
        return text is null ? default : DataSerializers.Get(DataSerializers.FromPath(path)).Deserialize<T>(text);
    }

    public Task WriteObjectAsync<T>(string path, T value, CancellationToken cancellationToken = default)
        => WriteTextAsync(path, DataSerializers.Get(DataSerializers.FromPath(path)).Serialize(value), cancellationToken);

    /// <summary>경로를 '/' 구분 상대 경로로 정규화하고 루트 밖으로 나가는 경로("..")를 거부한다.</summary>
    protected static string NormalizeKey(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var segments = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Any(s => s == ".."))
            throw new UnauthorizedAccessException($"저장소 루트 밖의 경로에는 접근할 수 없습니다: {path}");
        return string.Join('/', segments.Where(s => s != "."));
    }

    /// <summary>목록 결과 필터: 디렉터리 범위(재귀 여부)와 파일명 와일드카드.</summary>
    protected static bool MatchesListing(string key, string prefix, string searchPattern, bool recursive)
    {
        var rest = key[prefix.Length..];
        if (!recursive && rest.Contains('/')) return false;
        var fileName = rest[(rest.LastIndexOf('/') + 1)..];
        return FileSystemName.MatchesSimpleExpression(searchPattern, fileName, ignoreCase: true);
    }

    protected static string ListingPrefix(string? directory)
        => string.IsNullOrWhiteSpace(directory) ? string.Empty : NormalizeKey(directory) + "/";
}

public sealed class FileStoreOptions
{
    public string RootPath { get; set; } = "App_Data";
}

/// <summary>로컬 디스크 저장소. 쓰기는 임시 파일 후 교체(원자적)로 처리한다.</summary>
public sealed class LocalFileStore : FileStoreBase
{
    private readonly string _root;

    public LocalFileStore(FileStoreOptions options)
    {
        _root = Path.GetFullPath(options.RootPath);
        Directory.CreateDirectory(_root);
    }

    public string RootPath => _root;

    public override Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
        => Task.FromResult(File.Exists(Resolve(path)));

    public override async Task<string?> ReadTextAsync(string path, CancellationToken cancellationToken = default)
    {
        var full = Resolve(path);
        return File.Exists(full) ? await File.ReadAllTextAsync(full, cancellationToken).ConfigureAwait(false) : null;
    }

    public override Task WriteTextAsync(string path, string content, CancellationToken cancellationToken = default)
        => FileHelper.WriteAllTextAtomicAsync(Resolve(path), content, cancellationToken);

    public override async Task<byte[]?> ReadBytesAsync(string path, CancellationToken cancellationToken = default)
    {
        var full = Resolve(path);
        return File.Exists(full) ? await File.ReadAllBytesAsync(full, cancellationToken).ConfigureAwait(false) : null;
    }

    public override Task WriteBytesAsync(string path, byte[] content, CancellationToken cancellationToken = default)
        => FileHelper.WriteAllBytesAtomicAsync(Resolve(path), content, cancellationToken);

    public override Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default)
    {
        var full = Resolve(path);
        Stream? stream = File.Exists(full)
            ? new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true)
            : null;
        return Task.FromResult(stream);
    }

    public override async Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default)
    {
        var full = Resolve(path);
        FileHelper.EnsureDirectoryForFile(full);
        await using var target = new FileStream(full, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true);
        await content.CopyToAsync(target, cancellationToken).ConfigureAwait(false);
    }

    public override Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        var full = Resolve(path);
        if (!File.Exists(full)) return Task.FromResult(false);
        File.Delete(full);
        return Task.FromResult(true);
    }

    public override Task<IReadOnlyList<string>> ListAsync(string? directory = null, string searchPattern = "*", bool recursive = false, CancellationToken cancellationToken = default)
    {
        var full = directory is null ? _root : Resolve(directory);
        IReadOnlyList<string> files = Directory.Exists(full)
            ? Directory.EnumerateFiles(full, searchPattern, recursive ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly)
                .Select(f => Path.GetRelativePath(_root, f).Replace('\\', '/'))
                .ToList()
            : Array.Empty<string>();
        return Task.FromResult(files);
    }

    /// <summary>루트 밖으로 벗어나는 경로(../ 등)를 차단한다.</summary>
    private string Resolve(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(Path.Combine(_root, path));
        var rootWithSeparator = _root.EndsWith(Path.DirectorySeparatorChar) ? _root : _root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase))
            throw new UnauthorizedAccessException($"저장소 루트 밖의 경로에는 접근할 수 없습니다: {path}");
        return full;
    }
}
