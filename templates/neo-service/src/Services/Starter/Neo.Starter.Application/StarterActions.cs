using Neo.Core.Paging;
using Neo.Core.Results;
using Neo.Starter.Contracts;

namespace Neo.Starter.Application;

/// <summary>
/// model/Starter 의 액션 구현 (생성 인터페이스 IStarterActions). 경로 · 입력 검증 · 인증 · OpenAPI 는 생성 엔드포인트(MapStarterActions)가 맡고,
/// 여기는 업무만 한다. 현재 사용자가 필요하면 Neo.Core.Abstractions.ICurrentUser 를 주입받는다.
/// </summary>
public sealed class StarterActions(INoteService notes) : IStarterActions
{
    public async Task<Result<NoteCountDto>> CountNotesAsync(NoteCountQuery request, CancellationToken cancellationToken)
        => (await notes.ListAsync(request.Q, new PageRequest(1, 1), cancellationToken)).Map(page => new NoteCountDto(page.TotalCount));
}
