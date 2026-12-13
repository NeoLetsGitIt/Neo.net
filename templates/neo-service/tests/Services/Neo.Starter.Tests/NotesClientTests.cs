using Neo.Client;
using Neo.Identity.Contracts;
using Neo.Starter.Client;
using Neo.Starter.Contracts;

namespace Neo.Starter.Tests;

/// <summary>
/// 생성한 C# 클라이언트 (Neo.Starter.Client — model/Starter 의 client 출력) 로 Note API 를 부른다:
/// 회원 세션(토큰) · CRUD · 검색 · ETag/If-Match → 412. Unity · Godot 의 게임 코드도 같은 클라이언트를 쓴다.
/// </summary>
public class NotesClientTests : IClassFixture<StarterFactory>
{
    private const string Password = "Passw0rd!";
    private readonly StarterFactory _factory;

    public NotesClientTests(StarterFactory factory) => _factory = factory;

    private async Task<NeoClient> SignedInAsync()
    {
        var neo = new NeoClient(new NeoClientOptions
        {
            BaseUrl = _factory.Server.BaseAddress,
            HttpMessageHandler = _factory.Server.CreateHandler(),
            AllowReflectionSerialization = false,   // 생성한 소스 생성 컨텍스트만으로 (IL2CPP 와 같은 조건)
        });
        var email = $"client-{Guid.NewGuid():N}@neo.test";
        Assert.True((await neo.Auth.RegisterAsync(new RegisterRequest { Email = email, Password = Password })).IsSuccess);
        Assert.True((await neo.Auth.LoginAsync(email, Password)).IsSuccess);
        return neo;
    }

    [Fact]
    public async Task Crud_search_and_etag_through_the_generated_client()
    {
        using var neo = await SignedInAsync();
        var notes = neo.Notes();
        var title = $"client-{Guid.NewGuid():N}";

        var created = await notes.CreateAsync(new SaveNoteRequest { Title = title });
        Assert.True(created.IsSuccess, created.Error?.ToString());
        Assert.Equal(created.Value.RowVersion, created.Version);

        var page = await notes.ListAsync(q: title);
        Assert.Equal(created.Value.NoteId, Assert.Single(page.Value.Items).NoteId);

        var updated = await notes.UpdateAsync(created.Value.NoteId, new SaveNoteRequest { Title = title + "-2" }, created.Value.RowVersion);
        Assert.True(updated.IsSuccess, updated.Error?.ToString());

        var stale = await notes.UpdateAsync(created.Value.NoteId, new SaveNoteRequest { Title = "lost" }, created.Value.RowVersion);
        Assert.True(stale.Error!.IsVersionMismatch);   // 412

        Assert.True((await notes.DeleteAsync(created.Value.NoteId, updated.Value.RowVersion)).IsSuccess);
        Assert.Equal(404, (await notes.GetAsync(created.Value.NoteId)).Status);
    }

    [Fact]
    public async Task Invalid_input_maps_to_field_errors()
    {
        using var neo = await SignedInAsync();
        var invalid = await neo.Notes().CreateAsync(new SaveNoteRequest { Title = new string('x', 101) });

        Assert.Equal(400, invalid.Status);
        Assert.NotNull(invalid.Error!.Field(nameof(SaveNoteRequest.Title)));
    }
}
