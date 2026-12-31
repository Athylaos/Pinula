using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.EntityFrameworkCore;

using Pinula.Admin.Data;

namespace Pinula.Admin.Services;

public interface IPhotoQueue
{
    Task<List<QueuedItem>> GetAllAsync();
    Task SetSkippedAsync(Guid id, DateTime? skippedAt);
    Task SetApprovedAsync(QueuedItem item);
    Task SetImagePromptAsync(QueuedItem item, string? prompt, bool isEdited);
    Task ResetReviewAsync();
    Task<bool> SyncAsync();
}

public abstract class PhotoQueue<T>(IDbContextFactory<AdminDbContext> dbFactory) : IPhotoQueue where T : QueuedItem
{
    protected abstract Task<List<T>> LoadRemoteAsync();

    public async Task<List<QueuedItem>> GetAllAsync()
    {
        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        return [.. await db.Set<T>().AsNoTracking().ToListAsync()];
    }

    public async Task SetSkippedAsync(Guid id, DateTime? skippedAt)
    {
        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        await db.Set<T>()
            .Where(item => item.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(item => item.SkippedAt, skippedAt));
    }

    public async Task SetApprovedAsync(QueuedItem item)
    {
        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        await db.Set<T>()
            .Where(saved => saved.Id == item.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(saved => saved.State, ReviewState.Approved));

        item.State = ReviewState.Approved;
    }

    public async Task SetImagePromptAsync(QueuedItem item, string? prompt, bool isEdited)
    {
        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        await db.Set<T>()
            .Where(saved => saved.Id == item.Id)
            .ExecuteUpdateAsync(update => update
                .SetProperty(saved => saved.ImagePrompt, prompt)
                .SetProperty(saved => saved.IsPromptEdited, isEdited));

        item.ImagePrompt = prompt;
        item.IsPromptEdited = isEdited;
    }

    public async Task ResetReviewAsync()
    {
        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        await db.Set<T>().ExecuteUpdateAsync(update => update
            .SetProperty(item => item.SkippedAt, (DateTime?)null)
            .SetProperty(item => item.ImagePrompt, (string?)null)
            .SetProperty(item => item.IsPromptEdited, false));
    }

    public async Task<bool> SyncAsync()
    {
        List<T> remote = await LoadRemoteAsync();
        if (remote.Count == 0) return false;

        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        Dictionary<Guid, T> queued = await db.Set<T>().ToDictionaryAsync(item => item.Id);

        foreach (T item in remote)
        {
            if (queued.Remove(item.Id, out T? local))
            {
                item.SkippedAt = local.SkippedAt;
                item.ImagePrompt = local.ImagePrompt;
                item.IsPromptEdited = local.IsPromptEdited;
                db.Entry(local).CurrentValues.SetValues(item);
            }
            else if (item.State == ReviewState.Waiting)
            {
                db.Add(item);
            }
        }
        db.RemoveRange(queued.Values);

        await db.SaveChangesAsync();
        return true;
    }
}
