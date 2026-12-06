using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Neo.Core.DependencyInjection;
using Neo.Data.Files.Repositories;
using Neo.Data.Files.Storage;
using Neo.Data.Repositories;

namespace Neo.Data.Files;

public static class FilesServiceCollectionExtensions
{
    /// <summary>범용 파일 저장소(IFileStore)를 등록한다. 업로드 파일, 내보내기 등에 사용.</summary>
    public static IServiceCollection AddNeoFileStore(this IServiceCollection services, Action<FileStoreOptions>? configure = null)
    {
        var options = new FileStoreOptions();
        configure?.Invoke(options);
        services.TryAddSingleton<IFileStore>(_ => new LocalFileStore(options));
        return services;
    }

    /// <summary>JSON/XML 파일을 DB 처럼 쓰는 저장소를 IRepository&lt;,&gt; 로 등록한다.</summary>
    public static IServiceCollection AddNeoFileDatabase(this IServiceCollection services, Action<FileDatabaseOptions>? configure = null)
    {
        var options = new FileDatabaseOptions();
        configure?.Invoke(options);

        services.AddNeoCore();
        services.TryAddSingleton(new FileDatabase(options));
        services.TryAddScoped<FileUnitOfWork>();
        services.TryAddScoped<IUnitOfWork>(sp => sp.GetRequiredService<FileUnitOfWork>());
        services.TryAddScoped(typeof(FileRepository<,>));
        services.TryAddScoped(typeof(IRepository<,>), typeof(FileRepository<,>));
        services.TryAddScoped(typeof(IReadRepository<,>), typeof(FileRepository<,>));
        return services;
    }
}
