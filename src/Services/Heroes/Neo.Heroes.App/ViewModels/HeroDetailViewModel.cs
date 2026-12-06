using System.Collections.ObjectModel;
using Neo.App.Mvvm;
using Neo.Core.Localization;
using Neo.Core.Results;
using Neo.Heroes.App.Api;
using Neo.Heroes.Contracts;

namespace Neo.Heroes.App.ViewModels;

public sealed class HeroDetailViewModel : ViewModelBase
{
    private readonly HeroesApiClient _api;
    private readonly INavigationService _navigation;
    private readonly IDialogService _dialogs;
    private int? _id;
    private string _heroName = string.Empty;
    private string _firstName = string.Empty;
    private string _lastName = string.Empty;
    private ComicDto? _selectedComic;

    public HeroDetailViewModel(HeroesApiClient api, INavigationService navigation, IDialogService dialogs)
    {
        _api = api;
        _navigation = navigation;
        _dialogs = dialogs;

        SaveCommand = new AsyncRelayCommand(() => SaveAsync());
        DeleteCommand = new AsyncRelayCommand(() => DeleteAsync(), () => !IsNew);
    }

    public bool IsNew => _id is null;

    public ObservableCollection<ComicDto> Comics { get; } = new();

    public string HeroName { get => _heroName; set => SetProperty(ref _heroName, value); }
    public string FirstName { get => _firstName; set => SetProperty(ref _firstName, value); }
    public string LastName { get => _lastName; set => SetProperty(ref _lastName, value); }
    public ComicDto? SelectedComic { get => _selectedComic; set => SetProperty(ref _selectedComic, value); }

    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }

    /// <summary>매개변수 "id"(int?) — 없으면 새 히어로.</summary>
    public override async Task OnNavigatedToAsync(IReadOnlyDictionary<string, object?> parameters)
    {
        _id = parameters.TryGetValue("id", out var raw) ? ToInt(raw) : null;
        OnPropertyChanged(nameof(IsNew));
        DeleteCommand.NotifyCanExecuteChanged();
        Title = NeoText.Get(IsNew ? "app.hero.new_title" : "app.hero.edit_title");

        await RunBusyAsync(async () =>
        {
            var comics = await _api.ListComicsAsync();
            if (comics.IsFailure) return Result.Failure(comics.Error);
            Comics.Clear();
            foreach (var c in comics.Value) Comics.Add(c);

            if (_id is not { } id)
            {
                HeroName = FirstName = LastName = string.Empty;
                SelectedComic = Comics.FirstOrDefault();
                return Result.Success();
            }

            var hero = await _api.GetAsync(id);
            if (hero.IsFailure) return Result.Failure(hero.Error);
            HeroName = hero.Value.HeroName;
            FirstName = hero.Value.FirstName;
            LastName = hero.Value.LastName;
            SelectedComic = Comics.FirstOrDefault(c => c.Id == hero.Value.ComicId);
            return Result.Success();
        });
    }

    public Task<Result> SaveAsync() => RunBusyAsync(async () =>
    {
        var request = new SaveHeroRequest
        {
            HeroName = HeroName,
            FirstName = FirstName,
            LastName = LastName,
            ComicId = SelectedComic?.Id ?? 0,
        };

        var result = _id is { } id ? await _api.UpdateAsync(id, request) : await _api.CreateAsync(request);
        if (result.IsFailure) return Result.Failure(result.Error);

        await _navigation.GoBackAsync();
        return Result.Success();
    });

    public async Task<Result> DeleteAsync()
    {
        if (_id is not { } id) return Result.Success();
        if (!await _dialogs.ConfirmAsync(NeoText.Get("app.hero.delete"), NeoText.Get("app.hero.delete_confirm", HeroName), NeoText.Get("neo.dialog.ok"), NeoText.Get("neo.dialog.cancel"))) return Result.Success();

        return await RunBusyAsync(async () =>
        {
            var result = await _api.RemoveAsync(id);
            if (result.IsFailure) return result;
            await _navigation.GoBackAsync();
            return Result.Success();
        });
    }

    private static int? ToInt(object? value) => value switch
    {
        int i => i,
        string s when int.TryParse(s, out var i) => i,
        _ => null,
    };
}
