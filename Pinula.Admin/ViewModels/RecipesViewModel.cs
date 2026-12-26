using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Pinula.Admin.ViewModels;

public partial class RecipesViewModel : ViewModelBase
{
    [ObservableProperty]
    public partial string RecipeTitle { get; set; } = "Recipe title";

    [ObservableProperty] public partial int CheckedRecipesCount { get; set; } = 0;

    [RelayCommand]
    public void CheckRecipe()
    {
        CheckedRecipesCount++;
    }

}
