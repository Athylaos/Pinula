using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Pinula.Admin.Data;
using Pinula.Admin.Services;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Admin.ViewModels;

public partial class RecipesViewModel(RecipeQueue queue, IRecipeApiClient api, ReviewLanguage language) : ViewModelBase
{
    private const int UpcomingCount = 5;

    private List<QueuedRecipe> _recipes = [];
    private (Guid Id, CultureInfo Language)? _loadedDetails;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(SkipCommand))]
    public partial QueuedRecipe? Current { get; set; }

    [ObservableProperty]
    public partial RecipeDetailsDto? Details { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<QueuedRecipe> Upcoming { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoSkipCommand))]
    public partial QueuedRecipe? LastSkipped { get; set; }

    [ObservableProperty]
    public partial int WaitingCount { get; set; }

    [ObservableProperty]
    public partial int ApprovedCount { get; set; }

    [ObservableProperty]
    public partial int TotalCount { get; set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; set; }

    private bool CanSkip => Current is not null;
    private bool CanUndoSkip => LastSkipped is not null;

    [RelayCommand]
    private async Task LoadAsync()
    {
        ErrorMessage = null;
        _recipes = await Task.Run(queue.GetAllAsync);
        Task details = ShowAsync(Current?.Id);

        CultureInfo loadedLanguage;
        bool synced;
        do
        {
            loadedLanguage = language.Current;
            synced = await Task.Run(queue.SyncAsync);
        } while (!Equals(loadedLanguage, language.Current));

        await details;

        if (synced)
        {
            _recipes = await Task.Run(queue.GetAllAsync);
            await ShowAsync(Current?.Id);
        }
        else
        {
            ErrorMessage = "Could not load recipes from the API. Showing the last saved queue.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanSkip))]
    private async Task SkipAsync()
    {
        LastSkipped = Current;
        await SetSkippedAsync(Current!.Id, DateTime.UtcNow);
        _ = ShowAsync(null);
    }

    [RelayCommand(CanExecute = nameof(CanUndoSkip))]
    private async Task UndoSkipAsync()
    {
        Guid id = LastSkipped!.Id;
        LastSkipped = null;
        await SetSkippedAsync(id, null);
        _ = ShowAsync(id);
    }

    private async Task SetSkippedAsync(Guid id, DateTime? skippedAt)
    {
        await Task.Run(() => queue.SetSkippedAsync(id, skippedAt));

        if (_recipes.Find(recipe => recipe.Id == id) is { } recipe)
            recipe.SkippedAt = skippedAt;
    }

    private Task ShowAsync(Guid? preferredId)
    {
        List<QueuedRecipe> waiting = _recipes
            .Where(recipe => recipe.State == ReviewState.Waiting)
            .OrderBy(recipe => recipe.SkippedAt ?? DateTime.MinValue)
            .ThenBy(recipe => recipe.CookingTime)
            .ThenBy(recipe => recipe.Title, StringComparer.Create(language.Current, ignoreCase: true))
            .ToList();

        Current = waiting.Find(recipe => recipe.Id == preferredId) ?? waiting.FirstOrDefault();
        Upcoming = waiting.Where(recipe => recipe != Current).Take(UpcomingCount).ToList();
        WaitingCount = waiting.Count;
        TotalCount = _recipes.Count;
        ApprovedCount = TotalCount - WaitingCount;

        return LoadDetailsAsync();
    }

    private async Task LoadDetailsAsync()
    {
        if (Current is null)
        {
            Details = null;
            _loadedDetails = null;
            return;
        }

        (Guid Id, CultureInfo Language) requested = (Current.Id, language.Current);
        if (_loadedDetails == requested) return;

        ErrorMessage = null;
        if (Details?.Id != requested.Id) Details = null;

        RecipeDetailsDto? details = await api.GetRecipeDetailsAsync(requested.Id);
        if (Current?.Id != requested.Id || !Equals(language.Current, requested.Language)) return;

        if (details is null)
        {
            ErrorMessage = "Could not load this recipe from the API.";
            return;
        }

        details.RecipeSteps = details.RecipeSteps.OrderBy(step => step.StepNumber).ToList();
        Details = details;
        _loadedDetails = requested;
    }
}
