using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Logging.Abstractions;
using Neo.App.Account;
using Neo.App.Mvvm;
using Neo.App.Session;
using Neo.App.Settings;
using Neo.Heroes.App.Api;
using Neo.Heroes.App.ViewModels;
using Neo.Network.Http;

namespace Neo.Heroes.Tests;

/// <summary>
/// MAUI 앱이 쓰는 ViewModel 을 실제 서버(WebApplicationFactory)에 붙여 검증한다.
/// UI 없이 로그인 → 목록 → 등록 → 수정 → 삭제 흐름을 확인할 수 있다.
/// </summary>
public class HeroesAppViewModelTests : IClassFixture<HeroesFactory>
{
    private readonly HeroesFactory _factory;

    public HeroesAppViewModelTests(HeroesFactory factory)
    {
        _factory = factory;
    }

    private sealed class FakeNavigation : INavigationService
    {
        public List<string> Routes { get; } = new();
        public int BackCount { get; private set; }

        public Task NavigateToAsync(string route, IReadOnlyDictionary<string, object?>? parameters = null)
        {
            Routes.Add(route);
            return Task.CompletedTask;
        }

        public Task GoBackAsync()
        {
            BackCount++;
            return Task.CompletedTask;
        }
    }

    private sealed class AlwaysYesDialogs : IDialogService
    {
        public Task AlertAsync(string title, string message, string ok = "확인") => Task.CompletedTask;
        public Task<bool> ConfirmAsync(string title, string message, string ok = "확인", string cancel = "취소") => Task.FromResult(true);
        public Task ToastAsync(string message) => Task.CompletedTask;
    }

    [Fact]
    public async Task Login_list_create_update_delete_through_view_models()
    {
        var session = new AuthSession();
        var navigation = new FakeNavigation();
        var settings = new JsonFileSettingsStore(Path.Combine(Path.GetTempPath(), "neo-tests", Guid.NewGuid().ToString("N"), "settings.json"));

        var accounts = new AccountApiClient(_factory.CreateDefaultClient(), NullLogger<AccountApiClient>.Instance);
        var heroes = new HeroesApiClient(_factory.CreateDefaultClient(new BearerTokenHandler(session)), NullLogger<HeroesApiClient>.Instance);

        // 가입 + 로그인
        var login = new LoginViewModel(accounts, session, navigation, settings, new NeoAppAccountOptions { HomeRoute = AppRoutes.Heroes })
        {
            Email = $"app-{Guid.NewGuid():N}@neo.test",
            Password = "Passw0rd!",
        };
        Assert.True(login.RegisterCommand.CanExecute(null));
        var signedIn = await login.RegisterAsync();

        Assert.True(signedIn.IsSuccess, login.ErrorMessage);
        Assert.True(session.IsAuthenticated);
        Assert.Equal(AppRoutes.Heroes, navigation.Routes[^1]);
        Assert.Equal(login.Email, settings.Get<string>("login.last-email"));

        // 목록
        var list = new HeroListViewModel(heroes, navigation, session);
        await list.OnNavigatedToAsync(new Dictionary<string, object?>());
        Assert.Contains(list.Heroes, h => h.HeroName == "Batman");

        // 등록
        var detail = new HeroDetailViewModel(heroes, navigation, new AlwaysYesDialogs());
        await detail.OnNavigatedToAsync(new Dictionary<string, object?>());
        Assert.True(detail.IsNew);
        Assert.NotEmpty(detail.Comics);

        var name = "App-" + Guid.NewGuid().ToString("N")[..6];
        detail.HeroName = name;
        detail.SelectedComic = detail.Comics.First(c => c.Name == "Marvel");
        Assert.True((await detail.SaveAsync()).IsSuccess, detail.ErrorMessage);

        list.SearchText = name;
        await list.LoadAsync();
        var created = Assert.Single(list.Heroes);
        Assert.Equal("Marvel", created.ComicName);

        // 수정
        var edit = new HeroDetailViewModel(heroes, navigation, new AlwaysYesDialogs());
        await edit.OnNavigatedToAsync(new Dictionary<string, object?> { ["id"] = created.Id.ToString() });
        Assert.False(edit.IsNew);
        Assert.Equal(name, edit.HeroName);
        edit.FirstName = "수정됨";
        Assert.True((await edit.SaveAsync()).IsSuccess, edit.ErrorMessage);

        // 검증 오류는 ErrorMessage 로 표시
        edit.HeroName = string.Empty;
        Assert.True((await edit.SaveAsync()).IsFailure);
        Assert.True(edit.HasError);

        // 삭제
        edit.HeroName = name;
        Assert.True((await edit.DeleteAsync()).IsSuccess, edit.ErrorMessage);
        await list.LoadAsync();
        Assert.Empty(list.Heroes);
    }

    [Fact]
    public async Task Writes_fail_with_unauthorized_when_session_is_empty()
    {
        var heroes = new HeroesApiClient(_factory.CreateDefaultClient(new BearerTokenHandler(new AuthSession())), NullLogger<HeroesApiClient>.Instance);
        var result = await heroes.CreateAsync(new Neo.Heroes.Contracts.SaveHeroRequest { HeroName = "nope", ComicId = 1 });

        Assert.True(result.IsFailure);
        Assert.Equal(Neo.Core.Results.ErrorType.Unauthorized, result.Error.Type);
    }
}
