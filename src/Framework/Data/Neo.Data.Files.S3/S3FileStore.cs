using System.Net;
using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Data.Files.Storage;

namespace Neo.Data.Files.S3;

public sealed class S3Options
{
    public const string SectionName = "Neo:Storage:S3";

    public string BucketName { get; set; } = "files";

    /// <summary>AWS 리전 (예: "ap-northeast-2"). ServiceUrl 을 쓰면 무시될 수 있다.</summary>
    public string Region { get; set; } = "ap-northeast-2";

    /// <summary>S3 호환 서비스 주소 (MinIO: "http://localhost:9000", NCP: "https://kr.object.ncloudstorage.com"). 비우면 AWS.</summary>
    public string? ServiceUrl { get; set; }

    /// <summary>비우면 AWS 기본 자격 증명 체인(환경 변수, 프로필, IAM 역할)을 사용한다.</summary>
    public string? AccessKey { get; set; }

    public string? SecretKey { get; set; }

    /// <summary>경로 방식 주소 사용 (MinIO 등 S3 호환 서비스는 보통 true).</summary>
    public bool ForcePathStyle { get; set; }

    public string? RootPrefix { get; set; }

    /// <summary>버킷이 없으면 처음 사용할 때 만든다 (로컬 MinIO·개발 환경용. 운영 버킷은 IaC 로 미리 만드는 것을 권장).</summary>
    public bool CreateBucketIfNotExists { get; set; }
}

/// <summary>Amazon S3 / S3 호환 객체 저장소 기반 IFileStore.</summary>
public sealed class S3FileStore : FileStoreBase, IDisposable
{
    private readonly IAmazonS3 _s3;
    private readonly bool _ownsClient;
    private readonly string _bucket;
    private readonly string _rootPrefix;
    private readonly bool _createBucket;
    private readonly object _bucketLock = new();
    private Task? _bucketReady;

    public S3FileStore(S3Options options) : this(CreateClient(options), options, ownsClient: true)
    {
    }

    public S3FileStore(IAmazonS3 s3, S3Options options, bool ownsClient = false)
    {
        _s3 = s3;
        _ownsClient = ownsClient;
        _bucket = options.BucketName;
        _rootPrefix = string.IsNullOrWhiteSpace(options.RootPrefix) ? string.Empty : NormalizeKey(options.RootPrefix) + "/";
        _createBucket = options.CreateBucketIfNotExists;
    }

    public override async Task<bool> ExistsAsync(string path, CancellationToken cancellationToken = default)
    {
        await EnsureBucketAsync().ConfigureAwait(false);
        try
        {
            await _s3.GetObjectMetadataAsync(_bucket, Key(path), cancellationToken).ConfigureAwait(false);
            return true;
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public override async Task<Stream?> OpenReadAsync(string path, CancellationToken cancellationToken = default)
    {
        await EnsureBucketAsync().ConfigureAwait(false);
        try
        {
            var response = await _s3.GetObjectAsync(_bucket, Key(path), cancellationToken).ConfigureAwait(false);
            return new ResponseStream(response);
        }
        catch (AmazonS3Exception ex) when (ex.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public override async Task SaveAsync(string path, Stream content, CancellationToken cancellationToken = default)
    {
        await EnsureBucketAsync().ConfigureAwait(false);
        await _s3.PutObjectAsync(new PutObjectRequest
        {
            BucketName = _bucket,
            Key = Key(path),
            InputStream = content,
            AutoCloseStream = false,
            ContentType = ContentTypes.FromPath(path),
        }, cancellationToken).ConfigureAwait(false);
    }

    public override async Task<bool> DeleteAsync(string path, CancellationToken cancellationToken = default)
    {
        if (!await ExistsAsync(path, cancellationToken).ConfigureAwait(false)) return false;
        await _s3.DeleteObjectAsync(_bucket, Key(path), cancellationToken).ConfigureAwait(false);
        return true;
    }

    public override async Task<IReadOnlyList<string>> ListAsync(string? directory = null, string searchPattern = "*", bool recursive = false, CancellationToken cancellationToken = default)
    {
        await EnsureBucketAsync().ConfigureAwait(false);
        var prefix = ListingPrefix(directory);
        var result = new List<string>();
        var request = new ListObjectsV2Request { BucketName = _bucket, Prefix = _rootPrefix + prefix };

        ListObjectsV2Response response;
        do
        {
            response = await _s3.ListObjectsV2Async(request, cancellationToken).ConfigureAwait(false);
            foreach (var obj in response.S3Objects ?? new List<S3Object>())
            {
                var key = obj.Key[_rootPrefix.Length..];
                if (MatchesListing(key, prefix, searchPattern, recursive)) result.Add(key);
            }

            request.ContinuationToken = response.NextContinuationToken;
        }
        while (response.IsTruncated == true);

        return result;
    }

    /// <summary>
    /// 브라우저/앱이 서버를 거치지 않고 직접 내려받을 수 있는 임시 URL (대용량 다운로드에 유용).
    /// 서비스 주소가 http 면(로컬 MinIO 등) URL 도 http 다 — AWS SDK 는 따로 정하지 않으면 https 로 서명한다.
    /// </summary>
    public string GetPreSignedDownloadUrl(string path, TimeSpan validFor)
        => _s3.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = _bucket,
            Key = Key(path),
            Verb = HttpVerb.GET,
            Expires = DateTime.UtcNow.Add(validFor),
            Protocol = _s3.Config.ServiceURL?.StartsWith("http://", StringComparison.OrdinalIgnoreCase) == true ? Protocol.HTTP : Protocol.HTTPS,
        });

    public void Dispose()
    {
        if (_ownsClient) _s3.Dispose();
    }

    private Task EnsureBucketAsync()
    {
        if (!_createBucket) return Task.CompletedTask;
        lock (_bucketLock) return _bucketReady ??= CreateBucketAsync();
    }

    private async Task CreateBucketAsync()
    {
        try
        {
            await _s3.PutBucketAsync(new PutBucketRequest { BucketName = _bucket }).ConfigureAwait(false);
        }
        catch (AmazonS3Exception ex) when (ex.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
        {
        }
        catch
        {
            lock (_bucketLock) _bucketReady = null; // 일시적 실패면 다음 호출에서 다시 시도
            throw;
        }
    }

    private string Key(string path) => _rootPrefix + NormalizeKey(path);

    private static IAmazonS3 CreateClient(S3Options options)
    {
        var config = new AmazonS3Config { ForcePathStyle = options.ForcePathStyle };
        if (!string.IsNullOrWhiteSpace(options.ServiceUrl))
        {
            config.ServiceURL = options.ServiceUrl;
            config.AuthenticationRegion = options.Region;
        }
        else
        {
            config.RegionEndpoint = RegionEndpoint.GetBySystemName(options.Region);
        }

        return string.IsNullOrWhiteSpace(options.AccessKey)
            ? new AmazonS3Client(config)
            : new AmazonS3Client(new BasicAWSCredentials(options.AccessKey, options.SecretKey), config);
    }

    /// <summary>스트림을 닫을 때 응답 객체도 함께 해제한다.</summary>
    private sealed class ResponseStream : Stream
    {
        private readonly GetObjectResponse _response;
        private readonly Stream _inner;

        public ResponseStream(GetObjectResponse response)
        {
            _response = response;
            _inner = response.ResponseStream;
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => _inner.Length;
        public override long Position { get => _inner.Position; set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => _inner.Read(buffer, offset, count);
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => _inner.ReadAsync(buffer, cancellationToken);
        public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) => _inner.ReadAsync(buffer, offset, count, cancellationToken);
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) _response.Dispose();
            base.Dispose(disposing);
        }
    }
}

public static class S3Extensions
{
    /// <summary>IFileStore 를 S3(또는 S3 호환 저장소)로 등록(교체)한다.</summary>
    public static IServiceCollection AddNeoS3FileStore(this IServiceCollection services, Action<S3Options> configure)
    {
        var options = new S3Options();
        configure(options);
        services.Replace(ServiceDescriptor.Singleton<IFileStore>(_ => new S3FileStore(options)));
        return services;
    }
}
