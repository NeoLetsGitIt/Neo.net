#if (useModelProcs)
using System.Data.Common;
#endif
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc.Testing;
#if (useModelProcs)
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
#endif
using Neo.Core.Paging;
#if (useModelProcs)
using Neo.Core.Results;
#endif
using Neo.Identity.Contracts;
#if (useModelProcs)
using Neo.Starter.Application;
#endif
using Neo.Starter.Contracts;

namespace Neo.Starter.Tests;

/// <summary>
/// model/Starter 에서 생성한 Note API (Generated/) 를 실제 파이프라인으로 검증한다.
#if (useModelEf)
/// 저장소도 생성한 EF 저장소 그대로 — SqliteMemory 에 EF 모델로 만든 Note 테이블을 쓴다.
#else
/// 저장소는 가짜 — 생성 저장 프로시저는 SqliteMemory 에서 부를 수 없다 (실제 DB 에 database/Starter 를 배포하면 그대로 동작).
#endif
/// </summary>
public class NotesApiTests : IClassFixture<StarterFactory>
{
    private const string Password = "Passw0rd!";
    private readonly WebApplicationFactory<Program> _factory;

    public NotesApiTests(StarterFactory factory)
    {
#if (useModelEf)
        _factory = factory;
#else
        var repository = new FakeNoteRepository();
        _factory = factory.WithWebHostBuilder(b => b.ConfigureTestServices(s => s.AddSingleton<INoteRepository>(repository)));
#endif
    }

    private async Task<HttpClient> LoggedInClientAsync()
    {
        var client = _factory.CreateClient();
        var email = $"user-{Guid.NewGuid():N}@neo.test";
        await client.PostAsJsonAsync("/" + AccountRoutes.Register, new RegisterRequest { Email = email, Password = Password });
        var token = await (await client.PostAsJsonAsync("/" + AccountRoutes.Token, new LoginRequest { Email = email, Password = Password }))
            .Content.ReadFromJsonAsync<TokenResponse>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token!.AccessToken);
        return client;
    }

    [Fact]
    public async Task Anyone_can_read_but_writing_requires_login()
    {
        var anonymous = _factory.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await anonymous.GetAsync("/" + StarterRoutes.Notes)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.PostAsJsonAsync("/" + StarterRoutes.Notes, new SaveNoteRequest { Title = "x" })).StatusCode);
    }

    [Fact]
    public async Task Create_validate_and_guard_updates_with_etag()
    {
        var client = await LoggedInClientAsync();

        var invalid = await client.PostAsJsonAsync("/" + StarterRoutes.Notes, new SaveNoteRequest { Title = new string('x', 101) });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);   // 길이 검사 (XML 의 string(100))

        var created = await client.PostAsJsonAsync("/" + StarterRoutes.Notes, new SaveNoteRequest { Title = "first" });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var note = (await created.Content.ReadFromJsonAsync<NoteDto>())!;
        var etag = created.Headers.ETag!.ToString();

        // 맞는 If-Match → 200, 이전 ETag 로 다시 → 412 (먼저 바꾼 사람이 있다)
        var title = $"second-{Guid.NewGuid():N}";   // 같은 DB 를 쓰는 다른 테스트와 겹치지 않게
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(client, note.NoteId, etag, title)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await PutAsync(client, note.NoteId, etag, "third")).StatusCode);

        var page = await client.GetFromJsonAsync<PagedResult<NoteDto>>($"/{StarterRoutes.Notes}?q={title}");
        Assert.Equal(title, Assert.Single(page!.Items).Title);
    }

    /// <summary>모델의 액션 (CountNotes → 생성 엔드포인트 · 손코드 StarterActions): 공개 GET, 쿼리 입력 검증 400.</summary>
    [Fact]
    public async Task Count_action_uses_the_generated_endpoint()
    {
        var client = await LoggedInClientAsync();
        var title = $"count-{Guid.NewGuid():N}";
        Assert.Equal(HttpStatusCode.Created, (await client.PostAsJsonAsync("/" + StarterRoutes.Notes, new SaveNoteRequest { Title = title })).StatusCode);

        var anonymous = _factory.CreateClient();
        var count = await anonymous.GetFromJsonAsync<NoteCountDto>($"/{StarterActionRoutes.CountNotes}?q={title}");
        Assert.Equal(1, count!.Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await anonymous.GetAsync($"/{StarterActionRoutes.CountNotes}?q={new string('x', 101)}")).StatusCode);
    }

    [Fact]
    public async Task Delete_checks_etag_then_removes()
    {
        var client = await LoggedInClientAsync();
        var created = await client.PostAsJsonAsync("/" + StarterRoutes.Notes, new SaveNoteRequest { Title = "to delete" });
        var note = (await created.Content.ReadFromJsonAsync<NoteDto>())!;
        var etag = created.Headers.ETag!.ToString();
        Assert.Equal(HttpStatusCode.OK, (await PutAsync(client, note.NoteId, etag, "changed")).StatusCode);

        Assert.Equal(HttpStatusCode.PreconditionFailed, (await DeleteAsync(client, note.NoteId, etag)).StatusCode);   // 바뀌기 전 ETag
        var fresh = await client.GetAsync("/" + StarterRoutes.Note(note.NoteId));
        Assert.Equal(HttpStatusCode.NoContent, (await DeleteAsync(client, note.NoteId, fresh.Headers.ETag!.ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync("/" + StarterRoutes.Note(note.NoteId))).StatusCode);
    }

    private static Task<HttpResponseMessage> PutAsync(HttpClient client, int id, string ifMatch, string title)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/" + StarterRoutes.Note(id)) { Content = JsonContent.Create(new SaveNoteRequest { Title = title }) };
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return client.SendAsync(request);
    }

    private static Task<HttpResponseMessage> DeleteAsync(HttpClient client, int id, string ifMatch)
    {
        var request = new HttpRequestMessage(HttpMethod.Delete, "/" + StarterRoutes.Note(id));
        request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        return client.SendAsync(request);
    }
#if (useModelProcs)

    /// <summary>메모리 저장소 — 생성 저장소와 같은 규칙 (없으면 NotFound, 버전이 다르면 VersionMismatch).</summary>
    private sealed class FakeNoteRepository : INoteRepository
    {
        private readonly List<NoteDto> _rows = [];
        private int _next = 1;

        public Task<Result<NoteDto>> GetAsync(int noteId, DbTransaction? transaction = null, CancellationToken cancellationToken = default)
            => Task.FromResult(Find(noteId));

        public Task<Result<PagedResult<NoteDto>>> ListAsync(string? search, PageRequest page, DbTransaction? transaction = null, CancellationToken cancellationToken = default)
        {
            var rows = _rows.Where(r => search is null || r.Title.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
            return Task.FromResult(Result.Success(new PagedResult<NoteDto>(rows.Skip(page.Skip).Take(page.Size).ToList(), page.Page, page.Size, rows.Count)));
        }

        public Task<Result<NoteDto>> InsertAsync(SaveNoteRequest request, DbTransaction? transaction = null, CancellationToken cancellationToken = default)
        {
            var row = new NoteDto(_next++, request.Title, request.Body, DateTime.UtcNow, 1);
            _rows.Add(row);
            return Task.FromResult(Result.Success(row));
        }

        public Task<Result<NoteDto>> UpdateAsync(int noteId, SaveNoteRequest request, long? rowVersion = null, DbTransaction? transaction = null, CancellationToken cancellationToken = default)
        {
            var found = Find(noteId);
            if (found.IsFailure) return Task.FromResult(found);
            if (rowVersion is not null && rowVersion != found.Value.RowVersion) return Task.FromResult(Result.Failure<NoteDto>(Error.VersionMismatch()));
            var row = found.Value with { Title = request.Title, Body = request.Body, RowVersion = found.Value.RowVersion + 1 };
            _rows[_rows.IndexOf(found.Value)] = row;
            return Task.FromResult(Result.Success(row));
        }

        public Task<Result> DeleteAsync(int noteId, long? rowVersion = null, DbTransaction? transaction = null, CancellationToken cancellationToken = default)
        {
            var found = Find(noteId);
            if (found.IsFailure) return Task.FromResult(Result.Failure(found.Error));
            if (rowVersion is not null && rowVersion != found.Value.RowVersion) return Task.FromResult(Result.Failure(Error.VersionMismatch()));
            _rows.Remove(found.Value);
            return Task.FromResult(Result.Success());
        }

        private Result<NoteDto> Find(int id)
        {
            var row = _rows.FirstOrDefault(r => r.NoteId == id);
            return row is null ? Result.Failure<NoteDto>(Error.NotFound("not_found", $"Note({id})")) : Result.Success(row);
        }
    }
#endif
}
