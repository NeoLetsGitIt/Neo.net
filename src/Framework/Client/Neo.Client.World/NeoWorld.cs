using System.Collections.Generic;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Neo.Economy.Contracts;

namespace Neo.Client.World;

/// <summary>
/// 월드(MMORPG 존 서버) 진입점: 캐릭터 API 와 입장. <c>var world = new NeoWorld(neo);</c> →
/// <see cref="ListCharactersAsync"/> · <see cref="CreateCharacterAsync"/> → <see cref="EnterAsync"/> 로 <see cref="WorldConnection"/> 을 받는다.
/// 로그인(<c>neo.Auth</c>)은 먼저 해 둔다 — 게이트웨이 API 는 회원 토큰으로 부른다.
/// </summary>
public sealed class NeoWorld
{
    public NeoWorld(NeoClient client, WorldConnectionOptions? options = null)
    {
        Client = client;
        Options = options ?? new WorldConnectionOptions();
    }

    public NeoClient Client { get; }

    public WorldConnectionOptions Options { get; }

    /// <summary>내 캐릭터 목록.</summary>
    public async Task<ApiResult<IReadOnlyList<WorldCharacterDto>>> ListCharactersAsync(CancellationToken cancellationToken = default)
    {
        var result = await Client.GetAsync(WorldRoutes.Characters, WorldClientJsonContext.Default.ListWorldCharacterDto, cancellationToken: cancellationToken).ConfigureAwait(false);
        return result.IsSuccess
            ? ApiResult<IReadOnlyList<WorldCharacterDto>>.Success(result.Value, result.Status)
            : ApiResult<IReadOnlyList<WorldCharacterDto>>.Failure(result.Error!);
    }

    /// <summary>캐릭터 만들기 — 400(이름 규칙) · 409 <see cref="WorldErrorCodes.NameTaken"/> · <see cref="WorldErrorCodes.CharacterLimit"/>.</summary>
    public Task<ApiResult<WorldCharacterDto>> CreateCharacterAsync(string name, CancellationToken cancellationToken = default)
        => Client.SendAsync(HttpMethod.Post, WorldRoutes.Characters, new CreateWorldCharacterRequest { Name = name },
            WorldClientJsonContext.Default.CreateWorldCharacterRequest, WorldClientJsonContext.Default.WorldCharacterDto, cancellationToken: cancellationToken);

    /// <summary>캐릭터 지우기 — 접속 중이면 409 <see cref="WorldErrorCodes.CharacterOnline"/>.</summary>
    public Task<ApiResult> DeleteCharacterAsync(string characterId, CancellationToken cancellationToken = default)
        => Client.DeleteAsync(WorldRoutes.Character(characterId), cancellationToken: cancellationToken);

    /// <summary>캐릭터의 골드 · 아이템 (원장). 주운 골드는 서버가 묶어서 반영한 뒤에 보인다.</summary>
    public Task<ApiResult<WalletDto>> GetWalletAsync(string characterId, CancellationToken cancellationToken = default)
        => Client.GetAsync(WorldRoutes.Wallet(characterId), WorldClientJsonContext.Default.WalletDto, cancellationToken: cancellationToken);

    /// <summary>입장권만 받는다 (보통은 <see cref="EnterAsync"/> 가 부른다 — 재접속 때도 이것으로 새 티켓을 받는다).</summary>
    public Task<ApiResult<WorldEntryGrantDto>> RequestEntryAsync(string characterId, CancellationToken cancellationToken = default)
        => Client.SendAsync(HttpMethod.Post, WorldRoutes.Enter, new WorldEnterRequestDto { CharacterId = characterId },
            WorldClientJsonContext.Default.WorldEnterRequestDto, WorldClientJsonContext.Default.WorldEntryGrantDto, cancellationToken: cancellationToken);

    /// <summary>
    /// 캐릭터로 월드에 들어간다: 게이트웨이에서 티켓을 받아 존 서버에 붙고 <c>Enter</c> → <c>EnterResult</c> 까지 기다린다.
    /// 실패: 게이트웨이 오류(404 캐릭터 · 503 서버 없음) 또는 <see cref="WorldErrorCodes.EnterRejected"/> · <see cref="WorldErrorCodes.ConnectFailed"/>.
    /// 성공한 연결은 존 이동 · 재접속을 스스로 처리한다 — 끝낼 때 <see cref="WorldConnection.DisposeAsync"/>.
    /// </summary>
    public async Task<ApiResult<WorldConnection>> EnterAsync(string characterId, CancellationToken cancellationToken = default)
    {
        var grant = await RequestEntryAsync(characterId, cancellationToken).ConfigureAwait(false);
        if (grant.IsFailure)
        {
            return ApiResult<WorldConnection>.Failure(grant.Error!);
        }

        var connection = new WorldConnection(this, characterId);
        var error = await connection.StartAsync(grant.Value, cancellationToken).ConfigureAwait(false);
        if (error is not null)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            return ApiResult<WorldConnection>.Failure(error);
        }

        return ApiResult<WorldConnection>.Success(connection);
    }
}
