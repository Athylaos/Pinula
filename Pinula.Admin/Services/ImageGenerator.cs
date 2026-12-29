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
    RecipeQueue recipeQueue,
    RecipeImages images,
    ILogger<ImageGenerator> logger) : ObservableObject
{
    private const int MaxFailuresInRow = 3;
    private const int PromptBatchSize = 10;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromSeconds(10);

    private readonly List<QueuedRecipe> _requested = [];
    private readonly HashSet<Guid> _failed = [];
    private IReadOnlyList<QueuedRecipe> _queue = [];
    private CancellationTokenSource? _generation;
    private Guid? _generatingId;
    private int _failuresInRow;
    private bool _running;

    public event Action<Guid>? ImagesChanged;
    public event Action<QueuedRecipe>? PromptWritten;

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    [ObservableProperty]
    public partial string? Status { get; private set; }

    [ObservableProperty]
    public partial string? ErrorMessage { get; private set; }

    public void SetQueue(IReadOnlyList<QueuedRecipe> recipes)
    {
        _queue = recipes;

        for (int i = 0; i < _requested.Count; i++)
            _requested[i] = recipes.FirstOrDefault(recipe => recipe.Id == _requested[i].Id) ?? _requested[i];

        Start();
    }

    public void Regenerate(QueuedRecipe recipe)
    {
        if (_generatingId == recipe.Id) _generation?.Cancel();

        images.Delete(recipe.Id);
        ImagesChanged?.Invoke(recipe.Id);

        _requested.RemoveAll(requested => requested.Id == recipe.Id);
        _requested.Add(recipe);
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
            while (GetNext() is { } recipe)
            {
                if (recipe.ImagePrompt is null) await WritePromptsAsync();
                else await RunAsync(recipe, $"Generating {recipe.Title}", ct => GenerateImageAsync(recipe, ct));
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

    private QueuedRecipe? GetNext()
    {
        _requested.RemoveAll(recipe => images.IsComplete(recipe.Id));
        if (_requested.Count > 0) return _requested[0];

        return IsEnabled
            ? _queue.FirstOrDefault(recipe => !_failed.Contains(recipe.Id) && !images.IsComplete(recipe.Id))
            : null;
    }

    private async Task WritePromptsAsync()
    {
        bool requested = _requested.Count > 0;
        List<QueuedRecipe> batch = (requested ? _requested : _queue)
            .Where(recipe => recipe.ImagePrompt is null && !_failed.Contains(recipe.Id) && !images.IsComplete(recipe.Id))
            .Take(PromptBatchSize)
            .ToList();

        foreach (QueuedRecipe recipe in batch)
        {
            bool written = await RunAsync(recipe, $"Writing prompt for {recipe.Title}", ct => WritePromptAsync(recipe, ct));
            if (!written || requested != _requested.Count > 0 || (!requested && !IsEnabled)) return;
        }
    }

    private async Task WritePromptAsync(QueuedRecipe recipe, CancellationToken ct)
    {
        string prompt = await prompts.WriteAsync(recipe.Id, ct);
        ct.ThrowIfCancellationRequested();

        await recipeQueue.SetImagePromptAsync(recipe, prompt, isEdited: false);
        PromptWritten?.Invoke(recipe);
    }

    private async Task GenerateImageAsync(QueuedRecipe recipe, CancellationToken ct)
    {
        byte[] image = await comfyUi.GenerateImageAsync(prompts.AddStyle(recipe.ImagePrompt!), ct);
        ct.ThrowIfCancellationRequested();

        await images.SaveAsync(recipe.Id, image, CancellationToken.None);
        ImagesChanged?.Invoke(recipe.Id);
    }

    private async Task<bool> RunAsync(QueuedRecipe recipe, string status, Func<CancellationToken, Task> action)
    {
        using var generation = new CancellationTokenSource();
        _generation = generation;
        _generatingId = recipe.Id;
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
            logger.LogWarning(ex, "Generating for recipe {RecipeId} failed.", recipe.Id);
            _failed.Add(recipe.Id);
            _requested.RemoveAll(requested => requested.Id == recipe.Id);

            if (++_failuresInRow >= MaxFailuresInRow) Stop(ex.Message);
            else ErrorMessage = $"{recipe.Title}: {ex.Message}";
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
