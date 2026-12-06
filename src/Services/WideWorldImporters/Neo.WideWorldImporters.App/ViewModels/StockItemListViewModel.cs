using System.Collections.ObjectModel;
using Neo.App.Mvvm;
using Neo.App.Session;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.WideWorldImporters.App.Api;
using Neo.WideWorldImporters.Contracts;

namespace Neo.WideWorldImporters.App.ViewModels;

/// <summary>선택지 (Id 가 null 이면 "전체" 또는 "없음").</summary>
public sealed record LookupOption(int? Id, string Name);

public sealed class StockItemListViewModel : ViewModelBase
{
    private const int PageSize = 30;

    private readonly StockItemsApiClient _api;
    private readonly INavigationService _navigation;
    private readonly IAuthSession _session;
    private string? _searchText;
    private LookupOption? _selectedSupplier;
    private int _page = 1;
    private int _totalPages;
    private long _totalCount;

    public StockItemListViewModel(StockItemsApiClient api, INavigationService navigation, IAuthSession session)
    {
        _api = api;
        _navigation = navigation;
        _session = session;
        Title = NeoText.Get("app.stock.title");

        LoadCommand = new AsyncRelayCommand(() => GoToPageAsync(1));
        PreviousCommand = new AsyncRelayCommand(() => GoToPageAsync(_page - 1), () => _page > 1);
        NextCommand = new AsyncRelayCommand(() => GoToPageAsync(_page + 1), () => _page < _totalPages);
        OpenCommand = new AsyncRelayCommand(p => p is StockItemDto item ? OpenAsync(item.Id) : Task.CompletedTask);
        AddCommand = new AsyncRelayCommand(() => OpenAsync(null));
        LogoutCommand = new AsyncRelayCommand(LogoutAsync);
    }

    public ObservableCollection<StockItemDto> Items { get; } = new();

    public ObservableCollection<LookupOption> Suppliers { get; } = new();

    public string? SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    /// <summary>바꾸면 첫 쪽부터 다시 불러온다.</summary>
    public LookupOption? SelectedSupplier
    {
        get => _selectedSupplier;
        set
        {
            if (SetProperty(ref _selectedSupplier, value) && value is not null && Suppliers.Count > 0)
                _ = GoToPageAsync(1);
        }
    }

    public long TotalCount
    {
        get => _totalCount;
        private set => SetProperty(ref _totalCount, value);
    }

    public string PageText => NeoText.Get("app.stock.count", TotalCount) + (_totalPages > 1 ? $" · {_page} / {_totalPages}" : string.Empty);

    public string? UserName => _session.UserName;

    public AsyncRelayCommand LoadCommand { get; }
    public AsyncRelayCommand PreviousCommand { get; }
    public AsyncRelayCommand NextCommand { get; }
    public AsyncRelayCommand OpenCommand { get; }
    public AsyncRelayCommand AddCommand { get; }
    public AsyncRelayCommand LogoutCommand { get; }

    public override async Task OnNavigatedToAsync(IReadOnlyDictionary<string, object?> parameters)
    {
        if (Suppliers.Count == 0)
        {
            var lookups = await _api.GetLookupsAsync();
            if (lookups.IsSuccess)
            {
                Suppliers.Add(new LookupOption(null, NeoText.Get("app.stock.all_suppliers")));
                foreach (var s in lookups.Value.Suppliers) Suppliers.Add(new LookupOption(s.Id, s.Name));
                _selectedSupplier = Suppliers[0];
                OnPropertyChanged(nameof(SelectedSupplier));
            }
        }

        await GoToPageAsync(_page);
    }

    public Task<Result> GoToPageAsync(int page) => RunBusyAsync(async () =>
    {
        var result = await _api.SearchAsync(SearchText, SelectedSupplier?.Id, Math.Max(1, page), PageSize);
        if (result.IsFailure) return Result.Failure(result.Error);

        Items.Clear();
        foreach (var item in result.Value.Items) Items.Add(item);
        _page = result.Value.Page;
        _totalPages = result.Value.TotalPages;
        TotalCount = result.Value.TotalCount;
        OnPropertyChanged(nameof(PageText));
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        return Result.Success();
    });

    private Task OpenAsync(int? id)
        => _navigation.NavigateToAsync(AppRoutes.StockItemDetail, new Dictionary<string, object?> { ["id"] = id });

    private Task LogoutAsync()
    {
        _session.SignOut();
        return _navigation.NavigateToAsync(AppRoutes.Login);
    }
}
