using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

using Avalonia.Media.Imaging;
using Avalonia.Threading;

using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

using Pinula.Admin.Data;
using Pinula.Admin.Services;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Admin.ViewModels;

public partial class RecipesViewModel : ViewModelBase
{
    private const int UpcomingCount = 5;

    private readonly RecipeQueue _queue;
    private readonly IRecipeApiClient _api;
    private readonly ReviewLanguage _language;
    private readonly RecipeImages _images;

    private List<QueuedRecipe> _recipes = [];
    private List<QueuedRecipe> _waiting = [];
    private (Guid Id, CultureInfo Language)? _loadedDetails;

    public ImageGenerator Generator { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand), nameof(SkipCommand), nameof(NewPhotosCommand),
        nameof(EditPromptCommand), nameof(PreviousCommand), nameof(NextCommand))]
    public partial QueuedRecipe? Current { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<RecipePhoto> Photos { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand))]
    public partial RecipePhoto? SelectedPhoto { get; set; }

    [ObservableProperty]
    public partial int PhotosReadyCount { get; set; }

    [ObservableProperty]
    public partial string? Prompt { get; set; }

    [ObservableProperty]
    public partial string? EditedPrompt { get; set; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand), nameof(SkipCommand), nameof(UndoSkipCommand),
        nameof(NewPhotosCommand), nameof(EditPromptCommand), nameof(ToggleGeneratorCommand),
        nameof(SelectPhotoCommand), nameof(PreviousCommand), nameof(NextCommand))]
    public partial bool IsEditingPrompt { get; set; }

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

    private bool IsNotEditing => !IsEditingPrompt;
    private bool CanReview => Current is not null && IsNotEditing;
    private bool CanApprove => CanReview && SelectedPhoto is not null
                                         && _images.GetFiles(Current!.Id).Contains(SelectedPhoto.Path);
    private bool CanUndoSkip => LastSkipped is not null && IsNotEditing;

    public RecipesViewModel(
        RecipeQueue queue,
        IRecipeApiClient api,
        ReviewLanguage language,
        RecipeImages images,
        ImageGenerator generator)
    {
        _queue = queue;
        _api = api;
        _language = language;
        _images = images;
        Generator = generator;

        Generator.ImagesChanged += id =>
        {
            CountReadyPhotos();
            if (Current?.Id == id) _ = LoadPhotosAsync();
        };
        Generator.PromptWritten += written =>
        {
            if (_recipes.Find(recipe => recipe.Id == written.Id) is { } recipe)
                recipe.ImagePrompt = written.ImagePrompt;
            if (Current?.Id == written.Id) Prompt = written.ImagePrompt;
        };
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        ErrorMessage = null;
        _recipes = await Task.Run(_queue.GetAllAsync);
        Task details = ShowAsync(Current?.Id);

        CultureInfo loadedLanguage;
        bool synced;
        do
        {
            loadedLanguage = _language.Current;
            synced = await Task.Run(_queue.SyncAsync);
        } while (!Equals(loadedLanguage, _language.Current));

        await details;

        if (synced)
        {
            _recipes = await Task.Run(_queue.GetAllAsync);
            await ShowAsync(Current?.Id);
        }
        else
        {
            ErrorMessage = "Could not load recipes from the API. Showing the last saved _queue.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanApprove))]
    private async Task ApproveAsync()
    {
        QueuedRecipe recipe = Current!;
        string photo = SelectedPhoto!.Path;
        ErrorMessage = null;

        await using (FileStream stream = File.OpenRead(photo))
        {
            GeneralResponse result = await _api.AdminPublishRecipeAsync(recipe.Id, stream, Path.GetFileName(photo), "image/jpeg");
            if (!result.Successful)
            {
                ErrorMessage = $"{recipe.Title} was not approved. {ErrorMessages.For(result)}";
                return;
            }
        }

        await _queue.SetApprovedAsync(recipe);
        if (_recipes.Find(saved => saved.Id == recipe.Id) is { } approved) approved.State = ReviewState.Approved;
        if (LastSkipped?.Id == recipe.Id) LastSkipped = null;

        _ = ShowAsync(Current?.Id == recipe.Id ? GetNeighbor(1).Id : Current?.Id);
    }

    [RelayCommand(CanExecute = nameof(CanReview))]
    private async Task SkipAsync()
    {
        Guid nextId = GetNeighbor(1).Id;
        LastSkipped = Current;
        await SetSkippedAsync(Current!.Id, DateTime.UtcNow);
        _ = ShowAsync(nextId);
    }

    [RelayCommand]
    private async Task ResetAsync()
    {
        IsEditingPrompt = false;
        LastSkipped = null;
        Generator.Cancel();
        _images.DeleteAll();
        await Task.Run(_queue.ResetReviewAsync);

        _recipes = await Task.Run(_queue.GetAllAsync);
        _ = ShowAsync(null);
    }

    [RelayCommand(CanExecute = nameof(CanReview))]
    private void Previous() => _ = ShowAsync(GetNeighbor(-1).Id);

    [RelayCommand(CanExecute = nameof(CanReview))]
    private void Next() => _ = ShowAsync(GetNeighbor(1).Id);

    private QueuedRecipe GetNeighbor(int offset)
    {
        int index = _waiting.FindIndex(recipe => recipe.Id == Current!.Id);
        return _waiting[(index + offset + _waiting.Count) % _waiting.Count];
    }

    [RelayCommand(CanExecute = nameof(CanUndoSkip))]
    private async Task UndoSkipAsync()
    {
        Guid id = LastSkipped!.Id;
        LastSkipped = null;
        await SetSkippedAsync(id, null);
        _ = ShowAsync(id);
    }

    [RelayCommand(CanExecute = nameof(IsNotEditing))]
    private void ToggleGenerator() => Generator.IsEnabled = !Generator.IsEnabled;

    [RelayCommand(CanExecute = nameof(CanReview))]
    private async Task NewPhotosAsync()
    {
        QueuedRecipe recipe = Current!;
        if (!recipe.IsPromptEdited) await SetPromptAsync(recipe, null, isEdited: false);
        Generator.Regenerate(recipe);
    }

    [RelayCommand(CanExecute = nameof(IsNotEditing))]
    private void SelectPhoto(RecipePhoto photo) => SelectedPhoto = photo;

    [RelayCommand(CanExecute = nameof(CanReview))]
    private void EditPrompt()
    {
        EditedPrompt = Prompt;
        IsEditingPrompt = true;
    }

    [RelayCommand]
    private void CancelPrompt() => IsEditingPrompt = false;

    [RelayCommand]
    private async Task SavePromptAsync()
    {
        QueuedRecipe recipe = Current!;
        string? edited = string.IsNullOrWhiteSpace(EditedPrompt) ? null : EditedPrompt.Trim();
        IsEditingPrompt = false;

        if (edited != recipe.ImagePrompt) await SetPromptAsync(recipe, edited, isEdited: edited is not null);
        Generator.Regenerate(recipe);
    }

    partial void OnSelectedPhotoChanged(RecipePhoto? value)
    {
        foreach (RecipePhoto photo in Photos)
            photo.IsSelected = photo == value;
    }

    private void CountReadyPhotos() => PhotosReadyCount = _waiting.Count(recipe => _images.IsComplete(recipe.Id));

    private async Task SetPromptAsync(QueuedRecipe recipe, string? prompt, bool isEdited)
    {
        await _queue.SetImagePromptAsync(recipe, prompt, isEdited);
        if (Current?.Id == recipe.Id) Prompt = prompt;
    }

    private async Task LoadPhotosAsync()
    {
        Guid? id = Current?.Id;
        IReadOnlyList<string> files = id is null ? [] : _images.GetFiles(id.Value);
        List<RecipePhoto> photos = await Task.Run(() => files
            .Select((path, index) => new RecipePhoto(index + 1, path, new Bitmap(path)))
            .ToList());

        IReadOnlyList<RecipePhoto> unused = photos;
        if (Current?.Id == id && files.SequenceEqual(id is null ? [] : _images.GetFiles(id.Value)))
        {
            string? selected = SelectedPhoto?.Path;
            unused = Photos;
            Photos = photos;
            SelectedPhoto = photos.Find(photo => photo.Path == selected) ?? photos.FirstOrDefault();
        }

        Dispatcher.UIThread.Post(() =>
        {
            foreach (RecipePhoto photo in unused) photo.Image.Dispose();
        }, DispatcherPriority.Background);
    }

    private async Task SetSkippedAsync(Guid id, DateTime? skippedAt)
    {
        await Task.Run(() => _queue.SetSkippedAsync(id, skippedAt));

        if (_recipes.Find(recipe => recipe.Id == id) is { } recipe)
            recipe.SkippedAt = skippedAt;
    }

    private Task ShowAsync(Guid? preferredId)
    {
        Guid? previousId = Current?.Id;
        List<QueuedRecipe> waiting = _recipes
            .Where(recipe => recipe.State == ReviewState.Waiting)
            .OrderBy(recipe => recipe.SkippedAt ?? DateTime.MinValue)
            .ThenBy(recipe => recipe.CookingTime)
            .ThenBy(recipe => recipe.Title, StringComparer.Create(_language.Current, ignoreCase: true))
            .ToList();

        Current = waiting.Find(recipe => recipe.Id == preferredId) ?? waiting.FirstOrDefault();

        int index = Current is null ? 0 : waiting.IndexOf(Current);
        List<QueuedRecipe> fromCurrent = [.. waiting.Skip(index), .. waiting.Take(index)];
        Upcoming = fromCurrent.Skip(1).Take(UpcomingCount).ToList();
        WaitingCount = waiting.Count;
        TotalCount = _recipes.Count;
        ApprovedCount = TotalCount - WaitingCount;

        _waiting = waiting;
        CountReadyPhotos();
        Generator.SetQueue(fromCurrent);

        if (Current?.Id != previousId) IsEditingPrompt = false;
        _ = LoadPhotosAsync();
        Prompt = Current?.ImagePrompt;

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

        (Guid Id, CultureInfo Language) requested = (Current.Id, _language.Current);
        if (_loadedDetails == requested) return;

        ErrorMessage = null;
        if (Details?.Id != requested.Id) Details = null;

        RecipeDetailsDto? details = await _api.GetRecipeDetailsAsync(requested.Id);
        if (Current?.Id != requested.Id || !Equals(_language.Current, requested.Language)) return;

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
