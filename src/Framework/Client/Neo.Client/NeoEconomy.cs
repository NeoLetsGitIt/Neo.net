using System.Threading;
using System.Threading.Tasks;
using Neo.Economy.Contracts;

namespace Neo.Client;

/// <summary>
/// 재화 · 아이템 API (서버 Neo.Economy 의 MapNeoEconomyEndpoints). 읽기만 한다 — 재화를 쓰는 일(구매 · 보상)은 게임 서버 API 가 하고,
/// 그 응답의 409 <see cref="ApiError.IsInsufficientBalance"/> · <see cref="ApiError.Shortfall"/> 로 부족을 안내한다.
/// </summary>
public sealed class NeoEconomy
{
    private readonly NeoClient _client;

    internal NeoEconomy(NeoClient client) => _client = client;

    /// <summary>내 재화 · 아이템 (0 인 것은 빠진다).</summary>
    public Task<ApiResult<WalletDto>> GetWalletAsync(CancellationToken cancellationToken = default)
        => _client.GetAsync(EconomyRoutes.MyWallet, NeoClientJsonContext.Default.WalletDto, cancellationToken: cancellationToken);

    /// <summary>내 원장 기록 (최근 것부터). 다음 쪽은 <see cref="LedgerPageDto.NextBefore"/> 를 before 로.</summary>
    public Task<ApiResult<LedgerPageDto>> GetLedgerAsync(long? before = null, int? take = null, CancellationToken cancellationToken = default)
        => _client.GetAsync(EconomyRoutes.LedgerPage(EconomyRoutes.MyLedger, before, take), NeoClientJsonContext.Default.LedgerPageDto, cancellationToken: cancellationToken);
}
