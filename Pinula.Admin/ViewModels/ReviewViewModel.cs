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

namespace Pinula.Admin.ViewModels;

public abstract partial class ReviewViewModel : ViewModelBase
{
    private const int UpcomingCount = 5;

    private readonly IPhotoQueue _queue;
    private readonly LocalPhotos _images;

    private List<QueuedItem> _items = [];
    private List<QueuedItem> _waiting = [];

    protected ReviewLanguage Language { get; }
    public ImageGenerator Generator { get; }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand), nameof(SkipCommand), nameof(NewPhotosCommand),
        nameof(EditPromptCommand), nameof(PreviousCommand), nameof(NextCommand))]
    public partial QueuedItem? Current { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<ReviewPhoto> Photos { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApproveCommand))]
    public partial ReviewPhoto? SelectedPhoto { get; set; }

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
    public partial object? Details { get; set; }

    [ObservableProperty]
    public partial IReadOnlyList<QueuedItem> Upcoming { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UndoSkipCommand))]
    public partial QueuedItem? LastSkipped { get; set; }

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

    protected ReviewViewModel(IPhotoQueue queue, ReviewLanguage language, LocalPhotos images, ImageGenerator generator)
    {
        _queue = queue;
        Language = language;
        _images = images;
        Generator = generator;

        Generator.ImagesChanged += id =>
        {
            CountReadyPhotos();
            if (Current?.Id == id) _ = LoadPhotosAsync();
        };
        Generator.PromptWritten += written =>
        {
            if (_items.Find(item => item.Id == written.Id) is { } item)
                item.ImagePrompt = written.ImagePrompt;
            if (Current?.Id == written.Id) Prompt = written.ImagePrompt;
        };
    }

    protected abstract IOrderedEnumerable<QueuedItem> Sort(IOrderedEnumerable<QueuedItem> items);
    protected abstract Task LoadDetailsAsync();
    protected abstract Task<GeneralResponse> SavePhotoAsync(Guid id, Stream photo, string photoName);

    [RelayCommand]
    private async Task LoadAsync()
    {
        ErrorMessage = null;
        _items = await Task.Run(_queue.GetAllAsync);
        Task details = ShowAsync(Current?.Id);

        CultureInfo loadedLanguage;
        bool synced;
        do
        {
            loadedLanguage = Language.Current;
            synced = await Task.Run(_queue.SyncAsync);
        } while (!Equals(loadedLanguage, Language.Current));

        await details;

        if (synced)
        {
            _items = await Task.Run(_queue.GetAllAsync);
            await ShowAsync(Current?.Id);
        }
        else
        {
            ErrorMessage = "Could not load the queue from the API. Showing the last saved one.";
        }
    }

    [RelayCommand(CanExecute = nameof(CanApprove))]
    private async Task ApproveAsync()
    {
        QueuedItem item = Current!;
        string photo = SelectedPhoto!.Path;
        ErrorMessage = null;

        await using (FileStream stream = File.OpenRead(photo))
        {
            GeneralResponse result = await SavePhotoAsync(item.Id, stream, Path.GetFileName(photo));
            if (!result.Successful)
            {
                ErrorMessage = $"{item.Title} was not approved. {ErrorMessages.For(result)}";
                return;
            }
        }

        await _queue.SetApprovedAsync(item);
        if (_items.Find(saved => saved.Id == item.Id) is { } approved) approved.State = ReviewState.Approved;
        if (LastSkipped?.Id == item.Id) LastSkipped = null;

        _ = ShowAsync(Current?.Id == item.Id ? GetNeighbor(1).Id : Current?.Id);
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

        _items = await Task.Run(_queue.GetAllAsync);
        _ = ShowAsync(null);
    }

    [RelayCommand(CanExecute = nameof(CanReview))]
    private void Previous() => _ = ShowAsync(GetNeighbor(-1).Id);

    [RelayCommand(CanExecute = nameof(CanReview))]
    private void Next() => _ = ShowAsync(GetNeighbor(1).Id);

    private QueuedItem GetNeighbor(int offset)
    {
        int index = _waiting.FindIndex(item => item.Id == Current!.Id);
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
        QueuedItem item = Current!;
        if (!item.IsPromptEdited) await SetPromptAsync(item, null, isEdited: false);
        Generator.Regenerate(item);
    }

    [RelayCommand(CanExecute = nameof(IsNotEditing))]
    private void SelectPhoto(ReviewPhoto photo) => SelectedPhoto = photo;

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
        QueuedItem item = Current!;
        string? edited = string.IsNullOrWhiteSpace(EditedPrompt) ? null : EditedPrompt.Trim();
        IsEditingPrompt = false;

        if (edited != item.ImagePrompt) await SetPromptAsync(item, edited, isEdited: edited is not null);
        Generator.Regenerate(item);
    }

    partial void OnSelectedPhotoChanged(ReviewPhoto? value)
    {
        foreach (ReviewPhoto photo in Photos)
            photo.IsSelected = photo == value;
    }

    private void CountReadyPhotos() => PhotosReadyCount = _waiting.Count(item => _images.IsComplete(item.Id));

    private async Task SetPromptAsync(QueuedItem item, string? prompt, bool isEdited)
    {
        await _queue.SetImagePromptAsync(item, prompt, isEdited);
        if (Current?.Id == item.Id) Prompt = prompt;
    }

    private async Task LoadPhotosAsync()
    {
        Guid? id = Current?.Id;
        IReadOnlyList<string> files = id is null ? [] : _images.GetFiles(id.Value);
        List<ReviewPhoto> photos = await Task.Run(() => files
            .Select((path, index) => new ReviewPhoto(index + 1, path, new Bitmap(path)))
            .ToList());

        IReadOnlyList<ReviewPhoto> unused = photos;
        if (Current?.Id == id && files.SequenceEqual(id is null ? [] : _images.GetFiles(id.Value)))
        {
            string? selected = SelectedPhoto?.Path;
            unused = Photos;
            Photos = photos;
            SelectedPhoto = photos.Find(photo => photo.Path == selected) ?? photos.FirstOrDefault();
        }

        Dispatcher.UIThread.Post(() =>
        {
            foreach (ReviewPhoto photo in unused) photo.Image.Dispose();
        }, DispatcherPriority.Background);
    }

    private async Task SetSkippedAsync(Guid id, DateTime? skippedAt)
    {
        await Task.Run(() => _queue.SetSkippedAsync(id, skippedAt));

        if (_items.Find(item => item.Id == id) is { } item)
            item.SkippedAt = skippedAt;
    }

    private Task ShowAsync(Guid? preferredId)
    {
        Guid? previousId = Current?.Id;
        List<QueuedItem> waiting = Sort(_items
                .Where(item => item.State == ReviewState.Waiting)
                .OrderBy(item => item.SkippedAt ?? DateTime.MinValue))
            .ThenBy(item => item.Title, StringComparer.Create(Language.Current, ignoreCase: true))
            .ToList();

        Current = waiting.Find(item => item.Id == preferredId) ?? waiting.FirstOrDefault();

        int index = Current is null ? 0 : waiting.IndexOf(Current);
        List<QueuedItem> fromCurrent = [.. waiting.Skip(index), .. waiting.Take(index)];
        Upcoming = fromCurrent.Skip(1).Take(UpcomingCount).ToList();
        WaitingCount = waiting.Count;
        TotalCount = _items.Count;
        ApprovedCount = TotalCount - WaitingCount;

        _waiting = waiting;
        CountReadyPhotos();
        Generator.SetQueue(fromCurrent);

        if (Current?.Id != previousId) IsEditingPrompt = false;
        _ = LoadPhotosAsync();
        Prompt = Current?.ImagePrompt;

        return LoadDetailsAsync();
    }
}
