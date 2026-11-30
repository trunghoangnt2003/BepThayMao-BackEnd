using System.Globalization;
using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Bepthaymao.Application.Abstractions.Errors;
using Bepthaymao.Application.Media;
using Bepthaymao.Application.Menu;

namespace Bepthaymao.Infrastructure.Media;

/// <summary>Cấu hình kho ảnh S3 (section <c>Media:S3</c>, ADR-0022).</summary>
public sealed class S3MediaOptions
{
    /// <summary>Địa chỉ api gọi MinIO trong mạng nội bộ, ví dụ <c>http://minio:9000</c>.</summary>
    public string ServiceUrl { get; set; } = string.Empty;

    /// <summary>Gốc trình duyệt dùng; presigned URL ký theo host này nên phải khớp host thật trình duyệt gọi.</summary>
    public string PublicBaseUrl { get; set; } = string.Empty;

    public string AccessKey { get; set; } = string.Empty;
    public string SecretKey { get; set; } = string.Empty;
    public string MediaBucket { get; set; } = "media";
    public string StagingBucket { get; set; } = "staging";
}

/// <summary>Khởi tạo kho ảnh lúc host chạy; Api gọi qua interface này vì lớp lưu trữ là internal.</summary>
public interface IMediaBootstrap
{
    bool IsConfigured { get; }
    Task EnsureBucketsAsync(CancellationToken cancellationToken);
}

internal sealed class S3MediaStorage : IMediaStorage, IMediaBootstrap, IDisposable
{
    private readonly S3MediaOptions _options;
    private readonly TimeProvider _clock;
    // Tạo lười: host vẫn dựng được khi chưa cấu hình Media:S3 (sinh OpenAPI lúc build, test không cần ảnh).
    private readonly Lazy<AmazonS3Client> _internalClient;
    private readonly Lazy<AmazonS3Client> _signerClient;
    private AmazonS3Client _internal => _internalClient.Value;
    private AmazonS3Client _signer => _signerClient.Value;

    public S3MediaStorage(S3MediaOptions options, TimeProvider clock)
    {
        _options = options;
        _clock = clock;
        BasicAWSCredentials credentials = new(options.AccessKey, options.SecretKey);
        _internalClient = new(() => new AmazonS3Client(credentials, Config(options.ServiceUrl)));
        _signerClient = new(() => new AmazonS3Client(credentials, Config(options.PublicBaseUrl)));
    }

    private static AmazonS3Config Config(string serviceUrl) => new()
    {
        ServiceURL = serviceUrl,
        ForcePathStyle = true,
        AuthenticationRegion = "us-east-1",
        UseHttp = serviceUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase),
    };

    /// <summary>Thư mục tạm theo Owner: băm ownerId để key trả cho trình duyệt không lộ ID chủ chuỗi.</summary>
    internal static string OwnerSegment(Guid ownerId) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(ownerId.ToByteArray()))[..32];

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_options.ServiceUrl);

    public Task<PresignedUploadDto> PresignUploadAsync(Guid ownerId, string contentType, CancellationToken cancellationToken) =>
        GuardAsync(() => PresignCoreAsync(ownerId, contentType));

    private async Task<PresignedUploadDto> PresignCoreAsync(Guid ownerId, string contentType)
    {
        string key = $"{OwnerSegment(ownerId)}/{Guid.CreateVersion7():N}";
        DateTime expires = _clock.GetUtcNow().Add(MediaRules.PresignLifetime).UtcDateTime;
        CreatePresignedPostResponse post = await _signer.CreatePresignedPostAsync(new CreatePresignedPostRequest
        {
            BucketName = _options.StagingBucket,
            Key = key,
            Expires = expires,
            Fields = new Dictionary<string, string> { ["Content-Type"] = contentType },
            Conditions =
            [
                S3PostCondition.ExactMatch("Content-Type", contentType),
                S3PostCondition.ContentLengthRange(1, DishImageRules.MaxBytes),
            ],
        });
        string preview = await _signer.GetPreSignedURLAsync(new GetPreSignedUrlRequest
        {
            BucketName = _options.StagingBucket,
            Key = key,
            Verb = HttpVerb.GET,
            Expires = expires,
            Protocol = _options.PublicBaseUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ? Protocol.HTTP : Protocol.HTTPS,
        });
        Dictionary<string, string> fields = new(post.Fields, StringComparer.Ordinal) { ["key"] = key };
        return new(post.Url, fields, preview, key, new DateTimeOffset(expires, TimeSpan.Zero));
    }

    public Task<Stream?> OpenStagedAsync(Guid ownerId, string uploadKey, CancellationToken cancellationToken) =>
        GuardAsync(() => OpenStagedCoreAsync(ownerId, uploadKey, cancellationToken));

    private async Task<Stream?> OpenStagedCoreAsync(Guid ownerId, string uploadKey, CancellationToken cancellationToken)
    {
        if (!uploadKey.StartsWith(OwnerSegment(ownerId) + "/", StringComparison.Ordinal) || uploadKey.Contains("..", StringComparison.Ordinal)) return null;
        try
        {
            GetObjectResponse response = await _internal.GetObjectAsync(_options.StagingBucket, uploadKey, cancellationToken);
            if (response.ContentLength > DishImageRules.MaxBytes)
            {
                response.Dispose();
                throw new PayloadTooLargeException("Ảnh lớn hơn 2 MB. Chọn ảnh nhỏ hơn.");
            }
            return response.ResponseStream;
        }
        catch (AmazonS3Exception error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public Task<string> PublishWebpAsync(MediaKind kind, byte[] webp, CancellationToken cancellationToken) =>
        GuardAsync(() => PublishCoreAsync(kind, webp, cancellationToken));

    private async Task<string> PublishCoreAsync(MediaKind kind, byte[] webp, CancellationToken cancellationToken)
    {
        string key = $"{MediaRules.Folder(kind)}/{Guid.CreateVersion7():N}.webp";
        using MemoryStream body = new(webp, writable: false);
        PutObjectRequest request = new()
        {
            BucketName = _options.MediaBucket,
            Key = key,
            InputStream = body,
            ContentType = "image/webp",
        };
        request.Headers.CacheControl = MediaRules.CacheControl;
        await _internal.PutObjectAsync(request, cancellationToken);
        return "/media/" + key;
    }

    public Task DeleteStagedAsync(string uploadKey, CancellationToken cancellationToken) =>
        GuardAsync(() => _internal.DeleteObjectAsync(_options.StagingBucket, uploadKey, cancellationToken));

    /// <summary>MinIO không phản hồi hoặc lỗi máy chủ: đổi thành 503 với câu tiếng Việt, không lộ chi tiết kho.</summary>
    private static async Task<T> GuardAsync<T>(Func<Task<T>> call)
    {
        try { return await call(); }
        catch (Exception error) when (error is HttpRequestException or TimeoutException
            || (error is AmazonServiceException service && (int)service.StatusCode >= 500))
        {
            throw new ServiceUnavailableException("Kho ảnh tạm thời không phản hồi. Thử lại sau ít phút.", error);
        }
    }

    /// <summary>Tạo bucket, policy đọc công khai cho ảnh và vòng đời 1 ngày cho bucket tạm; chạy lặp lại an toàn.</summary>
    public async Task EnsureBucketsAsync(CancellationToken cancellationToken)
    {
        foreach (string bucket in new[] { _options.MediaBucket, _options.StagingBucket })
        {
            try { await _internal.PutBucketAsync(bucket, cancellationToken); }
            catch (AmazonS3Exception error) when (error.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists") { }
        }
        string media = _options.MediaBucket;
        string policy = string.Create(CultureInfo.InvariantCulture, $$"""
            {"Version":"2012-10-17","Statement":[{"Effect":"Allow","Principal":{"AWS":["*"]},"Action":["s3:GetObject"],
            "Resource":["arn:aws:s3:::{{media}}/mon/*","arn:aws:s3:::{{media}}/banner/*"]}]}
            """);
        await _internal.PutBucketPolicyAsync(media, policy, cancellationToken);
        await _internal.PutLifecycleConfigurationAsync(new PutLifecycleConfigurationRequest
        {
            BucketName = _options.StagingBucket,
            Configuration = new LifecycleConfiguration
            {
                Rules =
                [
                    new LifecycleRule
                    {
                        Id = "expire-staging",
                        Status = LifecycleRuleStatus.Enabled,
                        Filter = new LifecycleFilter { LifecycleFilterPredicate = new LifecyclePrefixPredicate { Prefix = string.Empty } },
                        Expiration = new LifecycleRuleExpiration { Days = 1 },
                    },
                ],
            },
        }, cancellationToken);
    }

    public void Dispose()
    {
        if (_internalClient.IsValueCreated) _internal.Dispose();
        if (_signerClient.IsValueCreated) _signer.Dispose();
    }
}
