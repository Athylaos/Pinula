using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.EntityFrameworkCore;

using Pinula.Admin.Data;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Admin.Services;

public sealed class RecipeQueue(IRecipeApiClient api, IDbContextFactory<AdminDbContext> dbFactory)
{
    public async Task<List<QueuedRecipe>> GetAllAsync()
    {
        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        return await db.Recipes.AsNoTracking().ToListAsync();
    }

    public async Task SetSkippedAsync(Guid id, DateTime? skippedAt)
    {
        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        await db.Recipes
            .Where(recipe => recipe.Id == id)
            .ExecuteUpdateAsync(update => update.SetProperty(recipe => recipe.SkippedAt, skippedAt));
    }

    public async Task SetApprovedAsync(QueuedRecipe recipe)
    {
        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        await db.Recipes
            .Where(saved => saved.Id == recipe.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(saved => saved.State, ReviewState.Approved));

        recipe.State = ReviewState.Approved;
    }

    public async Task SetImagePromptAsync(QueuedRecipe recipe, string? prompt, bool isEdited)
    {
        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        await db.Recipes
            .Where(saved => saved.Id == recipe.Id)
            .ExecuteUpdateAsync(update => update
                .SetProperty(saved => saved.ImagePrompt, prompt)
                .SetProperty(saved => saved.IsPromptEdited, isEdited));

        recipe.ImagePrompt = prompt;
        recipe.IsPromptEdited = isEdited;
    }

    public async Task ResetReviewAsync()
    {
        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        await db.Recipes.ExecuteUpdateAsync(update => update
            .SetProperty(recipe => recipe.SkippedAt, (DateTime?)null)
            .SetProperty(recipe => recipe.ImagePrompt, (string?)null)
            .SetProperty(recipe => recipe.IsPromptEdited, false));
    }

    public async Task<bool> SyncAsync()
    {
        List<RecipePreviewDto> remote = await api.GetFilteredRecipePreviewsAsync(
            new RecipeFilterParameters { IncludeUnapproved = true, Amount = int.MaxValue });

        if (remote.Count == 0) return false;

        await using AdminDbContext db = await dbFactory.CreateDbContextAsync();
        Dictionary<Guid, QueuedRecipe> queued = await db.Recipes.ToDictionaryAsync(recipe => recipe.Id);

        foreach (RecipePreviewDto recipe in remote.Where(recipe => !recipe.IsDeleted))
        {
            if (!queued.Remove(recipe.Id, out QueuedRecipe? local))
            {
                if (recipe.IsApproved) continue;

                local = new QueuedRecipe { Id = recipe.Id, Title = recipe.Title };
                db.Recipes.Add(local);
            }

            local.Title = recipe.Title;
            local.CookingTime = recipe.CookingTime;
            local.State = recipe.IsApproved ? ReviewState.Approved : ReviewState.Waiting;
        }
        db.Recipes.RemoveRange(queued.Values);

        await db.SaveChangesAsync();
        return true;
    }
}
