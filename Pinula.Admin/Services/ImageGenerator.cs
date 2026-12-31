using System;
using System.Collections.Generic;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

using CommunityToolkit.Mvvm.ComponentModel;

using Microsoft.Extensions.Logging;

using Pinula.Admin.Data;

namespace Pinula.Admin.Services;

public sealed partial class ImageGenerator(
    ComfyUiClient comfyUi,
    ImagePrompts prompts,
    IPhotoQueue photoQueue,
    LocalPhotos images,
    ILogger<ImageGenerator> logger) : ObservableObject
{
    private const int MaxFailuresInRow = 3;
    private const int PromptBatchSize = 10;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    private readonly List<QueuedItem> _requested = [];
    private readonly HashSet<Guid> _failed = [];
    private IReadOnlyList<QueuedItem> _queue = [];
    private CancellationTokenSource? _generation;
    private Guid? _generatingId;
    private int _failuresInRow;
    private bool _running;

    public event Action<Guid>? ImagesChanged;
    public event Action<QueuedItem>? PromptWritten;

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    public void SetQueue(IReadOnlyList<QueuedItem> items)
    {
        _queue = items;

        for (int i = 0; i < _requested.Count; i++)
            _requested[i] = items.FirstOrDefault(item => item.Id == _requested[i].Id) ?? _requested[i];

        Start();
    }

    public void Regenerate(QueuedItem item)
    {
        if (_generatingId == item.Id) _generation?.Cancel();

        images.Delete(item.Id);
        ImagesChanged?.Invoke(item.Id);

        _requested.RemoveAll(requested => requested.Id == item.Id);
        _requested.Add(item);
        Start();
    }

    public void Cancel()
    {
        IsEnabled = false;
        ErrorMessage = null;
        _requested.Clear();
        _failed.Clear();
        _generation?.Cancel();
    }

    partial void OnIsEnabledChanged(bool value)
    {
        if (!value) return;

        _failed.Clear();
        Start();
    }

    private async void Start()
    {
        if (_running) return;
        _running = true;

        try
        {
            while (GetNext() is { } item)
            {
                if (item.ImagePrompt is null) await WritePromptsAsync();
                else await RunAsync(item, $"Generating {item.Title}", ct => GenerateImageAsync(item, ct));
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Photo generation stopped.");
            Stop($"Photo generation stopped: {ex.Message}");
        }
        finally
        {
            Status = null;
            _running = false;
        }
    }

    private QueuedItem? GetNext()
    {
        _requested.RemoveAll(item => images.IsComplete(item.Id));
        if (_requested.Count > 0) return _requested[0];

        return IsEnabled
            ? _queue.FirstOrDefault(item => !_failed.Contains(item.Id) && !images.IsComplete(item.Id))
            : null;
    }

    private async Task WritePromptsAsync()
    {
        bool requested = _requested.Count > 0;
        List<QueuedItem> batch = (requested ? _requested : _queue)
            .Where(item => item.ImagePrompt is null && !_failed.Contains(item.Id) && !images.IsComplete(item.Id))
            .Take(PromptBatchSize)
            .ToList();

        foreach (QueuedItem item in batch)
        {
            bool written = await RunAsync(item, $"Writing prompt for {item.Title}", ct => WritePromptAsync(item, ct));
            if (!written || requested != _requested.Count > 0 || (!requested && !IsEnabled)) return;
        }
    }

    private async Task WritePromptAsync(QueuedItem item, CancellationToken ct)
    {
        string prompt = await prompts.WriteAsync(item, ct);
        ct.ThrowIfCancellationRequested();

        await photoQueue.SetImagePromptAsync(item, prompt, isEdited: false);
        PromptWritten?.Invoke(item);
    }

    private async Task GenerateImageAsync(QueuedItem item, CancellationToken ct)
    {
        byte[] image = await comfyUi.GenerateImageAsync(prompts.AddStyle(item.ImagePrompt!), ct);
        ct.ThrowIfCancellationRequested();

        await images.SaveAsync(item.Id, image, CancellationToken.None);
        ImagesChanged?.Invoke(item.Id);
    }

    private async Task<bool> RunAsync(QueuedItem item, string status, Func<CancellationToken, Task> action)
    {
        using var generation = new CancellationTokenSource();
        _generation = generation;
        _generatingId = item.Id;
        Status = status;

        try
        {
            await action(generation.Token);
            _failuresInRow = 0;
            ErrorMessage = null;
            return true;
        }
        catch (OperationCanceledException) when (generation.IsCancellationRequested)
        {
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            ErrorMessage = "ComfyUI is not available. Is it running? Trying again every 10 seconds.";
            await Task.Delay(RetryDelay);
        }
        catch (ComfyUiException ex)
        {
            logger.LogWarning(ex, "Generating for item {ItemId} failed.", item.Id);
            _failed.Add(item.Id);
            _requested.RemoveAll(requested => requested.Id == item.Id);

            if (++_failuresInRow >= MaxFailuresInRow) Stop(ex.Message);
            else ErrorMessage = $"{item.Title}: {ex.Message}";
        }
        finally
        {
            _generation = null;
            _generatingId = null;
        }

        return false;
    }

    private void Stop(string message)
    {
        IsEnabled = false;
        _requested.Clear();
        _failuresInRow = 0;
        ErrorMessage = message;
    }
}
