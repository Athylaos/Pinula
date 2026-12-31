using System.Threading.Tasks;

using Avalonia.Threading;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Pinula.Admin.Services;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Admin.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly IUserApiClient _users;
    private readonly ILocalStorage _storage;
    private readonly LoginViewModel _login;
    private readonly RecipesViewModel _recipes;
    private readonly IngredientsViewModel _ingredients;

    public ReviewLanguage Language { get; }

    public bool IsLoggedIn => CurrentPage is not null && CurrentPage != _login;
    public bool IsRecipesActive => CurrentPage == _recipes;
    public bool IsIngredientsActive => CurrentPage == _ingredients;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoggedIn))]
    [NotifyPropertyChangedFor(nameof(IsRecipesActive))]
    [NotifyPropertyChangedFor(nameof(IsIngredientsActive))]
    public partial ViewModelBase? CurrentPage { get; set; }

    public MainViewModel(
        IUserApiClient users,
        ILocalStorage storage,
        SessionState session,
        ReviewLanguage language,
        LoginViewModel login,
        RecipesViewModel recipes,
        IngredientsViewModel ingredients)
    {
        _users = users;
        _storage = storage;
        Language = language;
        _login = login;
        _recipes = recipes;
        _ingredients = ingredients;

        _login.LoggedIn += ShowRecipes;
        AllowOnlyOneGenerator(_recipes.Generator, _ingredients.Generator);
        Language.PropertyChanged += (_, _) =>
        {
            if (CurrentPage is ReviewViewModel page) Load(page);
        };
        // the request may have come from a background thread
        session.Expired += () => Dispatcher.UIThread.Post(() => ShowLogin("Your session has expired. Sign in again."));
    }

    public async Task InitializeAsync()
    {
        await Language.LoadAsync();

        if (string.IsNullOrEmpty(await _storage.GetTokenAsync()))
        {
            ShowLogin();
            return;
        }

        UserDisplayDto? user = await _users.GetCurrentUserAsync();
        if (user?.Role == Roles.Admin)
            ShowRecipes();
        else if (CurrentPage != _login)
            ShowLogin("Could not restore your session. Is the API running?");
    }

    [RelayCommand]
    private void ShowRecipes() => Open(_recipes);

    [RelayCommand]
    private void ShowIngredients() => Open(_ingredients);

    [RelayCommand]
    private async Task LogoutAsync()
    {
        await _users.Logout();
        ShowLogin();
    }

    private void Open(ReviewViewModel page)
    {
        if (CurrentPage == page) return;

        CurrentPage = page;
        Load(page);
    }

    private static void Load(ReviewViewModel page)
    {
        if (page.LoadCommand.CanExecute(null))
            page.LoadCommand.Execute(null);
    }

    // switching between the two queues would make ComfyUI reload the models all the time
    private static void AllowOnlyOneGenerator(ImageGenerator first, ImageGenerator second)
    {
        first.PropertyChanged += (_, _) =>
        {
            if (first.IsEnabled) second.IsEnabled = false;
        };
        second.PropertyChanged += (_, _) =>
        {
            if (second.IsEnabled) first.IsEnabled = false;
        };
    }

    private void ShowLogin(string? message = null)
    {
        _login.ErrorMessage = message;
        CurrentPage = _login;
    }
}
