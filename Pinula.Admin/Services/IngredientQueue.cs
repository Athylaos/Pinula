using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.EntityFrameworkCore;

using Pinula.Admin.Data;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Admin.Services;

public sealed class IngredientQueue(IIngredientApiClient api, ReviewLanguage language, IDbContextFactory<AdminDbContext> dbFactory)
    : PhotoQueue<QueuedIngredient>(dbFactory)
{
    protected override async Task<List<QueuedIngredient>> LoadRemoteAsync()
    {
        string current = language.Current.TwoLetterISOLanguageName;
        List<AdminIngredientPhotoDto> ingredients = await api.AdminGetBasePhotosAsync();

        return ingredients.Select(ingredient => new QueuedIngredient
        {
            Id = ingredient.Id,
            Title = GetName(ingredient, current),
            EnglishName = GetName(ingredient, "en"),
            CzechName = GetName(ingredient, "cs"),
            ShoppingCategory = ingredient.ShoppingCategory,
            RecipeCount = ingredient.RecipeCount,
            Popularity = ingredient.Popularity,
            State = ingredient.HasNewPhoto ? ReviewState.Approved : ReviewState.Waiting
        }).ToList();
    }

    private static string GetName(AdminIngredientPhotoDto ingredient, string language) =>
        ingredient.Names.GetValueOrDefault(language) is { Length: > 0 } name
            ? name
            : ingredient.Names.Values.FirstOrDefault(other => other.Length > 0) ?? "Ingredient";
}
