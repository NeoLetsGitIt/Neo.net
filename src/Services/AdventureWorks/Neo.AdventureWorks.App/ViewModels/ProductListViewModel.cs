using System.Collections.ObjectModel;
using Neo.AdventureWorks.App.Api;
using Neo.AdventureWorks.Contracts;
using Neo.App.Mvvm;
using Neo.App.Session;
using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.AdventureWorks.App.ViewModels;

/// <summary>카테고리 선택지 (첫 항목 "전체"는 Id 가 null).</summary>
public sealed record CategoryOption(int? Id, string Name);

public sealed class ProductListViewModel : ViewModelBase
{
    private const int PageSize = 30;

    private readonly ProductsApiClient _api;
    private readonly INavigationService _navigation;
    private readonly IAuthSession _session;
    private string? _searchText;
    private CategoryOption? _selectedCategory;
    private int _page = 1;
    private int _totalPages;
    private long _totalCount;

    public ProductListViewModel(ProductsApiClient api, INavigationService navigation, IAuthSession session)
    {
        _api = api;
        _navigation = navigation;
        _session = session;
        Title = NeoText.Get("app.products.title");

        LoadCommand = new AsyncRelayCommand(() => GoToPageAsync(1));
        PreviousCommand = new AsyncRelayCommand(() => GoToPageAsync(_page - 1), () => _page > 1);
        NextCommand = new AsyncRelayCommand(() => GoToPageAsync(_page + 1), () => _page < _totalPages);
        OpenCommand = new AsyncRelayCommand(p => p is ProductDto product ? OpenAsync(product.Id) : Task.CompletedTask);
        AddCommand = new AsyncRelayCommand(() => OpenAsync(null));
        LogoutCommand = new AsyncRelayCommand(LogoutAsync);
    }

    public ObservableCollection<ProductDto> Products { get; } = new();

    public ObservableCollection<CategoryOption> Categories { get; } = new();

    public string? SearchText
    {
        get => _searchText;
        set => SetProperty(ref _searchText, value);
    }

    /// <summary>바꾸면 첫 쪽부터 다시 불러온다.</summary>
    public CategoryOption? SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (SetProperty(ref _selectedCategory, value) && value is not null && Categories.Count > 0)
                _ = GoToPageAsync(1);
        }
    }

    public long TotalCount
    {
        get => _totalCount;
        private set => SetProperty(ref _totalCount, value);
    }

    public string PageText => NeoText.Get("app.products.count", TotalCount) + (_totalPages > 1 ? $" · {_page} / {_totalPages}" : string.Empty);

    public string? UserName => _session.UserName;

    public AsyncRelayCommand LoadCommand { get; }
    public AsyncRelayCommand PreviousCommand { get; }
    public AsyncRelayCommand NextCommand { get; }
    public AsyncRelayCommand OpenCommand { get; }
    public AsyncRelayCommand AddCommand { get; }
    public AsyncRelayCommand LogoutCommand { get; }

    public override async Task OnNavigatedToAsync(IReadOnlyDictionary<string, object?> parameters)
    {
        if (Categories.Count == 0)
        {
            var categories = await _api.ListCategoriesAsync();
            if (categories.IsSuccess)
            {
                Categories.Add(new CategoryOption(null, NeoText.Get("app.products.all_categories")));
                foreach (var c in categories.Value) Categories.Add(new CategoryOption(c.Id, c.Name));
                _selectedCategory = Categories[0];
                OnPropertyChanged(nameof(SelectedCategory));
            }
        }

        await GoToPageAsync(_page);
    }

    public Task<Result> GoToPageAsync(int page) => RunBusyAsync(async () =>
    {
        var result = await _api.SearchAsync(SearchText, SelectedCategory?.Id, Math.Max(1, page), PageSize);
        if (result.IsFailure) return Result.Failure(result.Error);

        Products.Clear();
        foreach (var product in result.Value.Items) Products.Add(product);
        _page = result.Value.Page;
        _totalPages = result.Value.TotalPages;
        TotalCount = result.Value.TotalCount;
        OnPropertyChanged(nameof(PageText));
        PreviousCommand.NotifyCanExecuteChanged();
        NextCommand.NotifyCanExecuteChanged();
        return Result.Success();
    });

    private Task OpenAsync(int? id)
        => _navigation.NavigateToAsync(AppRoutes.ProductDetail, new Dictionary<string, object?> { ["id"] = id });

    private Task LogoutAsync()
    {
        _session.SignOut();
        return _navigation.NavigateToAsync(AppRoutes.Login);
    }
}
