using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.EntityFrameworkCore;

using Pinula.Admin.Data;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Admin.Services;

public sealed class RecipeQueue(IRecipeApiClient api, IDbContextFactory<AdminDbContext> dbFactory)
    : PhotoQueue<QueuedRecipe>(dbFactory)
{
    protected override async Task<List<QueuedRecipe>> LoadRemoteAsync()
    {
        List<RecipePreviewDto> recipes = await api.GetFilteredRecipePreviewsAsync(
            new RecipeFilterParameters { IncludeUnapproved = true, Amount = int.MaxValue });

        return recipes.Where(recipe => !recipe.IsDeleted).Select(recipe => new QueuedRecipe
        {
            Id = recipe.Id,
            Title = recipe.Title,
            CookingTime = recipe.CookingTime,
            State = recipe.IsApproved ? ReviewState.Approved : ReviewState.Waiting
        }).ToList();
    }
}
