using System.Collections.ObjectModel;
using System.Globalization;
using Neo.AdventureWorks.App.Api;
using Neo.AdventureWorks.Contracts;
using Neo.App.Mvvm;
using Neo.Core.Localization;
using Neo.Core.Results;

namespace Neo.AdventureWorks.App.ViewModels;

/// <summary>하위 카테고리 선택지 — "카테고리 / 하위 카테고리" 로 보인다. Id 가 null 이면 "없음".</summary>
public sealed record SubcategoryOption(int? Id, string Name);

public sealed class ProductDetailViewModel : ViewModelBase
{
    private readonly ProductsApiClient _api;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private int? _id;
    private string _name = string.Empty;
    private string _productNumber = string.Empty;
    private SubcategoryOption? _selectedSubcategory;
    private string? _color;
    private string? _size;
    private decimal _standardCost;
    private decimal _listPrice;
    private short _safetyStockLevel = 100;
    private short _reorderPoint = 75;
    private bool _isDiscontinued;
    private string? _footnote;

    public ProductDetailViewModel(ProductsApiClient api, INavigationService navigation, IDialogService dialogs)
    {
        _api = api;
        _navigation = navigation;
        _dialogs = dialogs;

        SaveCommand = new AsyncRelayCommand(() => SaveAsync());
        DeleteCommand = new AsyncRelayCommand(() => DeleteAsync(), () => !IsNew);
        ToggleSaleCommand = new AsyncRelayCommand(() => ToggleSaleAsync(), () => !IsNew);
    }

    public bool IsNew => _id is null;

    public ObservableCollection<SubcategoryOption> Subcategories { get; } = new();

    public string Name { get => _name; set => SetProperty(ref _name, value); }
    public string ProductNumber { get => _productNumber; set => SetProperty(ref _productNumber, value); }
    public SubcategoryOption? SelectedSubcategory { get => _selectedSubcategory; set => SetProperty(ref _selectedSubcategory, value); }
    public string? Color { get => _color; set => SetProperty(ref _color, value); }
    public string? Size { get => _size; set => SetProperty(ref _size, value); }
    public decimal StandardCost { get => _standardCost; set => SetProperty(ref _standardCost, value); }
    public decimal ListPrice { get => _listPrice; set => SetProperty(ref _listPrice, value); }
    public short SafetyStockLevel { get => _safetyStockLevel; set => SetProperty(ref _safetyStockLevel, value); }
    public short ReorderPoint { get => _reorderPoint; set => SetProperty(ref _reorderPoint, value); }

    public bool IsDiscontinued
    {
        get => _isDiscontinued;
        private set
        {
            if (SetProperty(ref _isDiscontinued, value)) OnPropertyChanged(nameof(ToggleSaleText));
        }
    }

    public string ToggleSaleText => NeoText.Get(IsDiscontinued ? "app.product.resume" : "app.product.discontinue");

    /// <summary>판매 시작일·마지막 수정 시각 (수정 화면에서만).</summary>
    public string? Footnote { get => _footnote; private set => SetProperty(ref _footnote, value); }

    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }
    public AsyncRelayCommand ToggleSaleCommand { get; }

    /// <summary>매개변수 "id"(int?) — 없으면 새 제품.</summary>
    public override async Task OnNavigatedToAsync(IReadOnlyDictionary<string, object?> parameters)
    {
        _id = parameters.TryGetValue("id", out var raw) ? ToInt(raw) : null;
        OnPropertyChanged(nameof(IsNew));
        DeleteCommand.NotifyCanExecuteChanged();
        ToggleSaleCommand.NotifyCanExecuteChanged();
        Title = NeoText.Get(IsNew ? "app.product.new_title" : "app.product.edit_title");

        await RunBusyAsync(async () =>
        {
            var categories = await _api.ListCategoriesAsync();
            if (categories.IsFailure) return Result.Failure(categories.Error);
            Subcategories.Clear();
            Subcategories.Add(new SubcategoryOption(null, NeoText.Get("app.product.no_category")));
            foreach (var c in categories.Value)
                foreach (var s in c.Subcategories)
                    Subcategories.Add(new SubcategoryOption(s.Id, $"{c.Name} / {s.Name}"));

            if (_id is not { } id)
            {
                Apply(null);
                return Result.Success();
            }

            var product = await _api.GetAsync(id);
            if (product.IsFailure) return Result.Failure(product.Error);
            Apply(product.Value);
            return Result.Success();
        });
    }

    public Task<Result> SaveAsync() => RunBusyAsync(async () =>
    {
        var request = new SaveProductRequest
        {
            Name = Name,
            ProductNumber = ProductNumber,
            ProductSubcategoryId = SelectedSubcategory?.Id,
            Color = Color,
            Size = Size,
            StandardCost = StandardCost,
            ListPrice = ListPrice,
            SafetyStockLevel = SafetyStockLevel,
            ReorderPoint = ReorderPoint,
        };

        var result = _id is { } id ? await _api.UpdateAsync(id, request) : await _api.CreateAsync(request);
        if (result.IsFailure) return Result.Failure(result.Error);

        await _navigation.GoBackAsync();
        return Result.Success();
    });

    /// <summary>판매 중단 ↔ 재개. 화면에 머문다.</summary>
    public Task<Result> ToggleSaleAsync() => RunBusyAsync(async () =>
    {
        if (_id is not { } id) return Result.Success();
        var result = IsDiscontinued ? await _api.ResumeAsync(id) : await _api.DiscontinueAsync(id);
        if (result.IsFailure) return Result.Failure(result.Error);
        Apply(result.Value);
        return Result.Success();
    });

    /// <summary>주문·재고 이력이 있는 제품은 서버가 409(product.in_use)로 거절하고, 그 이유가 화면에 보인다.</summary>
    public async Task<Result> DeleteAsync()
    {
        if (_id is not { } id) return Result.Success();
        if (!await _dialogs.ConfirmAsync(NeoText.Get("app.product.delete"), NeoText.Get("app.product.delete_confirm", Name), NeoText.Get("neo.dialog.ok"), NeoText.Get("neo.dialog.cancel"))) return Result.Success();

        return await RunBusyAsync(async () =>
        {
            var result = await _api.RemoveAsync(id);
            if (result.IsFailure) return result;
            await _navigation.GoBackAsync();
            return Result.Success();
        });
    }

    private void Apply(ProductDto? p)
    {
        Name = p?.Name ?? string.Empty;
        ProductNumber = p?.ProductNumber ?? string.Empty;
        SelectedSubcategory = Subcategories.FirstOrDefault(s => s.Id == p?.ProductSubcategoryId) ?? Subcategories.FirstOrDefault();
        Color = p?.Color;
        Size = p?.Size;
        StandardCost = p?.StandardCost ?? 0;
        ListPrice = p?.ListPrice ?? 0;
        SafetyStockLevel = p?.SafetyStockLevel ?? 100;
        ReorderPoint = p?.ReorderPoint ?? 75;
        IsDiscontinued = p?.SellEndDate is not null;
        Footnote = p is null
            ? null
            : NeoText.Get("app.product.selling_since", p.SellStartDate.ToString("d", CultureInfo.CurrentCulture)) + "\n"
              + NeoText.Get("app.product.modified", p.ModifiedDate.ToString("g", CultureInfo.CurrentCulture));
    }

    private static int? ToInt(object? value) => value switch
    {
        int i => i,
        string s when int.TryParse(s, out var i) => i,
        _ => null,
    };
}
