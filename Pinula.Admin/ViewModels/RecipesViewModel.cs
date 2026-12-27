using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Pinula.Admin.Data;
using Pinula.Admin.Services;

namespace Pinula.Admin.ViewModels;

public partial class RecipesViewModel(RecipeQueue queue, ReviewLanguage language) : ViewModelBase
{
    [ObservableProperty]
    public partial IReadOnlyList<QueuedRecipe> Waiting { get; set; } = [];

    [ObservableProperty]
    public partial int ApprovedCount { get; set; }

    [ObservableProperty]
    public partial int TotalCount { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    [RelayCommand]
    private async Task LoadAsync()
    {
        ErrorMessage = null;
        await ShowQueueAsync();

        CultureInfo loadedLanguage;
        bool synced;
        do
        {
            loadedLanguage = language.Current;
            synced = await Task.Run(queue.SyncAsync);
        } while (!Equals(loadedLanguage, language.Current));

        if (synced)
            await ShowQueueAsync();
        else
            ErrorMessage = "Could not load recipes from the API. Showing the last saved queue.";
    }

    private async Task ShowQueueAsync()
    {
        List<QueuedRecipe> recipes = await Task.Run(queue.GetAllAsync);

        Waiting = recipes
            .Where(recipe => recipe.State == ReviewState.Waiting)
            .OrderBy(recipe => recipe.CookingTime)
            .ThenBy(recipe => recipe.Title, StringComparer.Create(language.Current, ignoreCase: true))
            .ToList();
        TotalCount = recipes.Count;
        ApprovedCount = recipes.Count - Waiting.Count;
    }
}
