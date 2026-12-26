using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Pinula.Admin.ViewModels;

public partial class MainViewModel : ViewModelBase
{
    private readonly RecipesViewModel _recipes = new();
    private readonly IngredientsViewModel _ingredients = new();

    [ObservableProperty]
    public partial ViewModelBase CurrentPage { get; set; }

    public MainViewModel()
    {
        CurrentPage = _recipes;
    }

    [RelayCommand]
    private void ShowRecipes() => CurrentPage = _recipes;

    [RelayCommand]
    private void ShowIngredients() => CurrentPage = _ingredients;
}
