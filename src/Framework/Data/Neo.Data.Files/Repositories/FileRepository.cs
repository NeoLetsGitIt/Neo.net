using System.Collections.Concurrent;
using Neo.Core.Abstractions;
using Neo.Core.Domain;
using Neo.Data.Files.Serialization;
using Neo.Data.Files.Storage;
using Neo.Data.Repositories;

namespace Neo.Data.Files.Repositories;

public sealed class FileDatabaseOptions
{
    public string RootPath { get; set; } = "App_Data";

    public DataFormat Format { get; set; } = DataFormat.Json;
}

/// <summary>엔터티 타입 하나를 파일 하나(예: Product.json)에 저장하는 컬렉션. 처음 접근 시 로드된다.</summary>
internal sealed class FileCollection
{
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly Func<string?> _load;
    private readonly Func<string> _serialize;
    private readonly IFileStore _store;

    public FileCollection(string fileName, IFileStore store, Func<string?> load, Func<string> serialize)
    {
        FileName = fileName;
        _store = store;
        _load = load;
        _serialize = serialize;
    }

    public string FileName { get; }

    public object SyncRoot { get; } = new();

    public async Task FlushAsync(CancellationToken cancellationToken)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            string content;
            lock (SyncRoot) content = _serialize();
            await _store.WriteTextAsync(FileName, content, cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public string? Load() => _load();
}

/// <summary>파일 컬렉션 캐시 (싱글턴). 엔터티 타입별로 메모리에 로드된 데이터를 공유한다.</summary>
public sealed class FileDatabase
{
    private readonly ConcurrentDictionary<Type, object> _tables = new();
    private readonly ConcurrentDictionary<Type, FileCollection> _collections = new();
    private readonly IFileStore _store;
    private readonly IDataSerializer _serializer;

    public FileDatabase(FileDatabaseOptions options)
    {
        _store = new LocalFileStore(new FileStoreOptions { RootPath = options.RootPath });
        _serializer = DataSerializers.Get(options.Format);
        Options = options;
    }

    public FileDatabaseOptions Options { get; }

    internal (Dictionary<TKey, TEntity> Table, FileCollection Collection) Get<TEntity, TKey>() where TKey : notnull
    {
        var table = (Dictionary<TKey, TEntity>)_tables.GetOrAdd(typeof(TEntity), _ => new Dictionary<TKey, TEntity>());
        var collection = _collections.GetOrAdd(typeof(TEntity), _ => CreateCollection<TEntity, TKey>(table));
        return (table, collection);
    }

    private FileCollection CreateCollection<TEntity, TKey>(Dictionary<TKey, TEntity> table) where TKey : notnull
    {
        var fileName = typeof(TEntity).Name + _serializer.FileExtension;
        var collection = new FileCollection(
            fileName,
            _store,
            load: () => _store.ReadTextAsync(fileName).GetAwaiter().GetResult(),
            serialize: () => _serializer.Serialize(table.Values.ToList()));

        var content = collection.Load();
        var items = content is null ? null : _serializer.Deserialize<List<TEntity>>(content);
        foreach (var item in items ?? new List<TEntity>())
        {
            if (item is IEntity<TKey> e) table[e.Id] = item;
        }

        return collection;
    }
}

/// <summary>
/// 파일 기반 저장소. 변경은 메모리에 반영되고 <see cref="IUnitOfWork.SaveChangesAsync"/> 시 파일로 기록된다.
/// 소규모 데이터·설정·프로토타입용이며 다중 인스턴스 환경에는 적합하지 않다.
/// </summary>
public class FileRepository<TEntity, TKey> : CollectionRepositoryBase<TEntity, TKey>
    where TEntity : class, IEntity<TKey>
    where TKey : notnull
{
    private readonly Dictionary<TKey, TEntity> _table;
    private readonly FileCollection _collection;

    public FileRepository(FileDatabase database, FileUnitOfWork unitOfWork, IClock clock, ICurrentUser currentUser)
        : base(clock, currentUser)
    {
        (_table, _collection) = database.Get<TEntity, TKey>();
        unitOfWork.Track(_collection);
    }

    protected override IEnumerable<TEntity> Snapshot()
    {
        lock (_collection.SyncRoot) return _table.Values.ToList();
    }

    protected override TEntity? FindRaw(TKey id)
    {
        lock (_collection.SyncRoot) return _table.TryGetValue(id, out var e) ? e : null;
    }

    public override Task AddAsync(TEntity entity, CancellationToken cancellationToken = default)
    {
        lock (_collection.SyncRoot) return base.AddAsync(entity, cancellationToken);
    }

    protected override void Insert(TEntity entity)
    {
        lock (_collection.SyncRoot) _table.Add(entity.Id, entity);
    }

    protected override void Replace(TEntity entity)
    {
        lock (_collection.SyncRoot) _table[entity.Id] = entity;
    }

    protected override void Delete(TEntity entity)
    {
        lock (_collection.SyncRoot) _table.Remove(entity.Id);
    }
}

/// <summary>현재 스코프에서 사용한 파일 컬렉션을 SaveChanges 시 기록한다.</summary>
public sealed class FileUnitOfWork : IUnitOfWork
{
    private readonly HashSet<FileCollection> _tracked = new();

    internal void Track(FileCollection collection)
    {
        lock (_tracked) _tracked.Add(collection);
    }

    public async Task<int> SaveChangesAsync(CancellationToken cancellationToken = default)
    {
        FileCollection[] collections;
        lock (_tracked) collections = _tracked.ToArray();

        foreach (var c in collections)
            await c.FlushAsync(cancellationToken).ConfigureAwait(false);

        return collections.Length;
    }

    public Task<IUnitOfWorkTransaction> BeginTransactionAsync(CancellationToken cancellationToken = default)
        => Task.FromResult<IUnitOfWorkTransaction>(NoOpTransaction.Instance);
}
