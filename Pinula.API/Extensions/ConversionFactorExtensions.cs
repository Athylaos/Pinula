using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;

namespace Pinula.API.Extensions;

public static class ConversionFactorExtensions
{
    public static async Task<Dictionary<(Guid IngredientId, Guid UnitId), decimal>> GetConversionFactorsAsync(this PinulaDbContext db, IReadOnlyCollection<(Guid IngredientId, Guid UnitId)> pairs)
    {
        var ingredientIds = pairs.Select(p => p.IngredientId).Distinct().ToList();
        var unitIds = pairs.Select(p => p.UnitId).Distinct().ToList();

        return await db.IngredientUnits
            .AsNoTracking()
            .Where(iu => ingredientIds.Contains(iu.IngredientId) && unitIds.Contains(iu.UnitId))
            .ToDictionaryAsync(iu => (iu.IngredientId, iu.UnitId), iu => iu.AmountInGrams);
    }
}
