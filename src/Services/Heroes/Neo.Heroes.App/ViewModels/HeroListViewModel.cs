using System.Collections.ObjectModel;
using Neo.App.Mvvm;
using Neo.App.Session;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Heroes.App.Api;
using Neo.Heroes.Contracts;

namespace Neo.Heroes.App.ViewModels;

public sealed class HeroListViewModel : ViewModelBase
{
    private readonly HeroesApiClient _api;
    private readonly INavigationService _navigation;
    private readonly IAuthSession _session;
    private string? _searchText;
    private long _totalCount;

    public HeroListViewModel(HeroesApiClient api, INavigationService navigation, IAuthSession session)
    {
        _api = api;
        _navigation = navigation;
        _session = session;
        Title = NeoText.Get("app.heroes.title");

        LoadCommand = new AsyncRelayCommand(() => LoadAsync());
        OpenCommand = new AsyncRelayCommand(p => p is HeroDto hero ? OpenAsync(hero.Id) : Task.CompletedTask);
        AddCommand = new AsyncRelayCommand(() => OpenAsync(null));
        LogoutCommand = new AsyncRelayCommand(LogoutAsync);
    }

    public ObservableCollection<HeroDto> Heroes { get; } = new();

    public string? SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    public long TotalCount
    {
        get => _totalCount;
        private set => SetProperty(ref _totalCount, value);
    }

    public string? UserName => _session.UserName;

    public AsyncRelayCommand LoadCommand { get; }
    public AsyncRelayCommand OpenCommand { get; }
    public AsyncRelayCommand AddCommand { get; }
    public AsyncRelayCommand LogoutCommand { get; }

    public override Task OnNavigatedToAsync(IReadOnlyDictionary<string, object?> parameters) => LoadAsync();

    public Task<Result> LoadAsync() => RunBusyAsync(async () =>
    {
        var result = await _api.SearchAsync(SearchText, size: 50);
        if (result.IsFailure) return Result.Failure(result.Error);

        Heroes.Clear();
        foreach (var hero in result.Value.Items) Heroes.Add(hero);
        TotalCount = result.Value.TotalCount;
        return Result.Success();
    });

    private Task OpenAsync(int? id)
        => _navigation.NavigateToAsync(AppRoutes.HeroDetail, new Dictionary<string, object?> { ["id"] = id });

    private Task LogoutAsync()
    {
        _session.SignOut();
        return _navigation.NavigateToAsync(AppRoutes.Login);
    }
}
