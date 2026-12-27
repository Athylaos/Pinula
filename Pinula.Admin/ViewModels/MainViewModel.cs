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
    private readonly ProductsViewModel _products;

    public ReviewLanguage Language { get; }

    public bool IsLoggedIn => CurrentPage is not null && CurrentPage != _login;
    public bool IsRecipesActive => CurrentPage == _recipes;
    public bool IsIngredientsActive => CurrentPage == _ingredients;
    public bool IsProductsActive => CurrentPage == _products;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsLoggedIn))]
    [NotifyPropertyChangedFor(nameof(IsRecipesActive))]
    [NotifyPropertyChangedFor(nameof(IsIngredientsActive))]
    [NotifyPropertyChangedFor(nameof(IsProductsActive))]
    public partial ViewModelBase? CurrentPage { get; set; }

    public MainViewModel(
        IUserApiClient users,
        ILocalStorage storage,
        SessionState session,
        ReviewLanguage language,
        LoginViewModel login,
        RecipesViewModel recipes,
        IngredientsViewModel ingredients,
        ProductsViewModel products)
    {
        _users = users;
        _storage = storage;
        Language = language;
        _login = login;
        _recipes = recipes;
        _ingredients = ingredients;
        _products = products;

        _login.LoggedIn += OpenRecipes;
        Language.PropertyChanged += (_, _) =>
        {
            if (IsLoggedIn) LoadRecipes();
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
            OpenRecipes();
        else if (CurrentPage != _login)
            ShowLogin("Could not restore your session. Is the API running?");
    }

    [RelayCommand]
    private void ShowRecipes() => CurrentPage = _recipes;

    [RelayCommand]
    private void ShowIngredients() => CurrentPage = _ingredients;

    [RelayCommand]
    private void ShowProducts() => CurrentPage = _products;

    [RelayCommand]
    private async Task LogoutAsync()
    {
        await _users.Logout();
        ShowLogin();
    }

    private void OpenRecipes()
    {
        CurrentPage = _recipes;
        LoadRecipes();
    }

    private void LoadRecipes()
    {
        if (_recipes.LoadCommand.CanExecute(null))
            _recipes.LoadCommand.Execute(null);
    }

    private void ShowLogin(string? message = null)
    {
        _login.ErrorMessage = message;
        CurrentPage = _login;
    }
}
