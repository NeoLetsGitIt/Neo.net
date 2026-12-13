using System.Data.Common;
using Neo.Config.Contracts;
using Neo.Core.Paging;
using Neo.Core.Results;

namespace Neo.Config.Tests;

/// <summary>DB 없는 저장소 (생성 Service · API 를 따로 검증할 때). 호출 횟수를 센다.</summary>
internal sealed class FakeConfigServerRepository : IConfigServerRepository
{
    private readonly List<ConfigServerDto> _rows = [];
    private int _next = 1;

    public int Calls { get; private set; }

    public Task<Result<ConfigServerDto>> GetAsync(int configServerId, DbTransaction? transaction = null, CancellationToken cancellationToken = default)
        => Task.FromResult(Find(configServerId));

    public Task<Result<ConfigServerDto>> GetByHostNameServerTypeAsync(string hostName, byte serverType, DbTransaction? transaction = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        var row = _rows.FirstOrDefault(r => r.HostName == hostName && r.ServerType == serverType);
        return Task.FromResult(row is null ? Result.Failure<ConfigServerDto>(Error.NotFound("not_found", "없음")) : Result.Success(row));
    }

    public Task<Result<PagedResult<ConfigServerDto>>> ListAsync(string? search, PageRequest page, DbTransaction? transaction = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        var rows = _rows.Where(r => search is null || r.HostName.Contains(search, StringComparison.Ordinal)).ToList();
        return Task.FromResult(Result.Success(new PagedResult<ConfigServerDto>(rows.Skip(page.Skip).Take(page.Size).ToList(), page.Page, page.Size, rows.Count)));
    }

    public Task<Result<ConfigServerDto>> InsertAsync(SaveConfigServerRequest request, DbTransaction? transaction = null, CancellationToken cancellationToken = default)
    {
        Calls++;
        var row = new ConfigServerDto(_next++, request.ServerType, request.HostName, request.ServerNo, DateTime.UtcNow, 1);
        _rows.Add(row);
        return Task.FromResult(Result.Success(row));
    }

    public Task<Result<ConfigServerDto>> UpdateAsync(int configServerId, SaveConfigServerRequest request, long? rowVersion = null, DbTransaction? transaction = null, CancellationToken cancellationToken = default)
    {
        var found = Find(configServerId);
        if (found.IsFailure) return Task.FromResult(found);
        if (rowVersion is not null && rowVersion != found.Value.RowVersion) return Task.FromResult(Result.Failure<ConfigServerDto>(Error.VersionMismatch()));
        var row = found.Value with { ServerType = request.ServerType, HostName = request.HostName, ServerNo = request.ServerNo, RowVersion = found.Value.RowVersion + 1 };
        _rows[_rows.IndexOf(found.Value)] = row;
        return Task.FromResult(Result.Success(row));
    }

    public Task<Result> DeleteAsync(int configServerId, long? rowVersion = null, DbTransaction? transaction = null, CancellationToken cancellationToken = default)
    {
        var found = Find(configServerId);
        if (found.IsFailure) return Task.FromResult(Result.Failure(found.Error));
        if (rowVersion is not null && rowVersion != found.Value.RowVersion) return Task.FromResult(Result.Failure(Error.VersionMismatch()));
        _rows.Remove(found.Value);
        return Task.FromResult(Result.Success());
    }

    private Result<ConfigServerDto> Find(int id)
    {
        Calls++;
        var row = _rows.FirstOrDefault(r => r.ConfigServerId == id);
        return row is null ? Result.Failure<ConfigServerDto>(Error.NotFound("not_found", $"ConfigServer({id}) 없음")) : Result.Success(row);
    }
}
