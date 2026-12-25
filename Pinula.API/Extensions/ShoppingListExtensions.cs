using Microsoft.EntityFrameworkCore;

using Pinula.API.Models;

namespace Pinula.API.Extensions;

public static class ShoppingListExtensions
{
    public static void RemoveOrUnlinkFromMeal(this DbSet<ShoppingListItem> shoppingList, IEnumerable<ShoppingListItem> items)
    {
        foreach (var item in items)
        {
            if (item.IsPurchased) item.MealPlanIngredientId = null;
            else shoppingList.Remove(item);
        }
    }
}
