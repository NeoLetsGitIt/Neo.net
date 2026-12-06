using Azure;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Data.Files.Storage;

namespace Neo.Data.Files.Azure;

public sealed class AzureBlobOptions
{
    public const string SectionName = "Neo:Storage:AzureBlob";

    /// <summary>스토리지 계정 연결 문자열 (로컬 Azurite: "UseDevelopmentStorage=true").</summary>
    public string ConnectionString { get; set; } = "UseDevelopmentStorage=true";

    public string ContainerName { get; set; } = "files";

    /// <summary>컨테이너 안에서 이 저장소가 사용할 접두 경로 (예: "heroes/"). 비우면 컨테이너 루트.</summary>
    public string? RootPrefix { get; set; }

    public bool CreateContainerIfNotExists { get; set; } = true;
}

/// <summary>Azure Blob Storage 기반 IFileStore. 경로는 blob 이름이 된다.</summary>
public sealed class AzureBlobFileStore : FileStoreBase
{
    private readonly BlobContainerClient _container;
    private readonly string _rootPrefix;
    private readonly Lazy<Task> _ensureContainer;

    public AzureBlobFileStore(AzureBlobOptions options)
        : this(new BlobContainerClient(options.ConnectionString, options.ContainerName), options)
    {
    }

    public AzureBlobFileStore(BlobContainerClient container, AzureBlobOptions options)
    {
        _container = container;
        _rootPrefix = string.IsNullOrWhiteSpace(options.RootPrefix) ? string.Empty : NormalizeKey(options.RootPrefix) + "/";
        _ensureContainer = new Lazy<Task>(() => options.CreateContainerIfNotExists
            ? _container.CreateIfNotExistsAsync()
            : Task.CompletedTask);
    }

    public override async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
    {
        await _ensureContainer.Value.ConfigureAwait(false);
        return (await Blob(path).ExistsAsync(cancellationToken).ConfigureAwait(false)).Value;
    }

    public override async Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default)
    {
        await _ensureContainer.Value.ConfigureAwait(false);
        try
        {
            return await Blob(path).OpenReadAsync(cancellationToken: cancellationToken).ConfigureAwait(false);
        }
        catch (RequestFailedException ex) when (ex.Status == 404)
        {
            return null;
        }
    }

    public override async Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default)
    {
        await _ensureContainer.Value.ConfigureAwait(false);
        await Blob(path).UploadAsync(content, new BlobUploadOptions
        {
            HttpHeaders = new BlobHttpHeaders { ContentType = ContentTypes.FromPath(path) },
        }, cancellationToken).ConfigureAwait(false);
    }

    public override async Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        await _ensureContainer.Value.ConfigureAwait(false);
        return (await Blob(path).DeleteIfExistsAsync(cancellationToken: cancellationToken).ConfigureAwait(false)).Value;
    }

    public override async Task<IReadOnlyList<string>> ListAsync(string? directory = null, string searchPattern = "*", bool recursive = false, CancellationToken cancellationToken = default)
    {
        await _ensureContainer.Value.ConfigureAwait(false);
        var prefix = ListingPrefix(directory);
        var result = new List<string>();

        await foreach (var item in _container.GetBlobsAsync(BlobTraits.None, BlobStates.None, _rootPrefix + prefix, cancellationToken).ConfigureAwait(false))
        {
            var key = item.Name[_rootPrefix.Length..];
            if (MatchesListing(key, prefix, searchPattern, recursive)) result.Add(key);
        }

        return result;
    }

    private BlobClient Blob(string path) => _container.GetBlobClient(_rootPrefix + NormalizeKey(path));
}

public static class AzureBlobExtensions
{
    /// <summary>IFileStore 를 Azure Blob Storage 로 등록(교체)한다.</summary>
    public static IServiceCollection AddNeoAzureBlobFileStore(this IServiceCollection services, Action<AzureBlobOptions> configure)
    {
        var options = new AzureBlobOptions();
        configure(options);
        services.Replace(ServiceDescriptor.Singleton<IFileStore>(_ => new AzureBlobFileStore(options)));
        return services;
    }
}
