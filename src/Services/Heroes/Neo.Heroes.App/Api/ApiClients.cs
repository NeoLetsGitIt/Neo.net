using Microsoft.Extensions.Logging;
using Neo.Core.Paging;
using Neo.Core.Results;
using Neo.Heroes.Contracts;
using Neo.Identity.Contracts;
using Neo.Network.Http;

namespace Neo.Heroes.App.Api;

/// <summary>Heroes API 클라이언트. 토큰은 BearerTokenHandler 가 IAuthSession 에서 자동으로 붙인다.</summary>
public sealed class HeroesApiClient : ApiClientBase
{
    public HeroesApiClient(HttpClient http, ILogger<HeroesApiClient> logger) : base(http, logger)
    {
    }

    public Task<Result<PagedResult<HeroDto>>> SearchAsync(string? keyword, int page = 1, int size = 20, CancellationToken cancellationToken = default)
        => GetAsync<PagedResult<HeroDto>>($"{HeroRoutes.Heroes}?q={Uri.EscapeDataString(keyword ?? string.Empty)}&page={page}&size={size}", cancellationToken);

    public Task<Result<HeroDto>> GetAsync(int id, CancellationToken cancellationToken = default)
        => GetAsync<HeroDto>(HeroRoutes.Hero(id), cancellationToken);

    public Task<Result<List<ComicDto>>> ListComicsAsync(CancellationToken cancellationToken = default)
        => GetAsync<List<ComicDto>>(HeroRoutes.Comics, cancellationToken);

    public Task<Result<HeroDto>> CreateAsync(SaveHeroRequest request, CancellationToken cancellationToken = default)
        => PostAsync<SaveHeroRequest, HeroDto>(HeroRoutes.Heroes, request, cancellationToken);

    public Task<Result<HeroDto>> UpdateAsync(int id, SaveHeroRequest request, CancellationToken cancellationToken = default)
        => PutAsync<SaveHeroRequest, HeroDto>(HeroRoutes.Hero(id), request, cancellationToken);

    public Task<Result> RemoveAsync(int id, CancellationToken cancellationToken = default)
        => DeleteAsync(HeroRoutes.Hero(id), cancellationToken);
}
