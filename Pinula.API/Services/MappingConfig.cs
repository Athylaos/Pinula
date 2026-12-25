using Mapster;

using Pinula.API.Models;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;

namespace Pinula.API.Services;

public class MappingConfig : IRegister
{
    public static string GetBaseUrl()
    {
        if (MapContext.Current != null &&
            MapContext.Current.Parameters.TryGetValue("baseUrl", out var urlObj) &&
            urlObj is string baseUrl && !string.IsNullOrWhiteSpace(baseUrl))
        {
            return baseUrl;
        }

        return string.Empty;
    }

    private static void SetDefaultUnitConversion(Ingredient? ingredient, IngredientPreviewDto? preview)
    {
        if (ingredient is null || preview?.DefaultUnit is null) return;

        preview.DefaultUnit.ConversionFactor = ingredient.IngredientUnits
            .FirstOrDefault(u => u.UnitId == ingredient.DefaultUnitId)?.AmountInGrams ?? 0;
    }

    public static string GetLanguageCode()
    {
        if (MapContext.Current != null &&
            MapContext.Current.Parameters.TryGetValue("lang", out var langObj) &&
            langObj is string lang && !string.IsNullOrWhiteSpace(lang))
        {
            return lang;
        }

        return "en";
    }

    public void Register(TypeAdapterConfig config)
    {
        config.NewConfig<DateTime, DateOnly>()
            .MapWith(src => DateOnly.FromDateTime(src));

        config.NewConfig<DateTime?, DateOnly?>()
            .MapWith(src => src.HasValue ? DateOnly.FromDateTime(src.Value) : null);

        config.NewConfig<DateOnly, DateTime>()
            .MapWith(src => src.ToDateTime(TimeOnly.MinValue));

        config.NewConfig<DateOnly?, DateTime?>()
            .MapWith(src => src.HasValue ? src.Value.ToDateTime(TimeOnly.MinValue) : null);


        #region Category

        config.NewConfig<Category, CategoryDisplayDto>()
            .Map(d => d.Name,
                src => HelperFunctions.GetLocalizedName(src.Names, GetLanguageCode()))
            .Map(d => d.PictureUrl,
                src => HelperFunctions.GetImageUrl(GetBaseUrl(), HelperFunctions.ImageCategory.Categories,
                    src.PictureUrl))
            .PreserveReference(true)
            .MaxDepth(20);

        #endregion

        #region Comment

        config.NewConfig<Comment, CommentDisplayDto>()
            .Map(d => d.UserName,
                src => src.User.Name)
            .Map(d => d.UserSurname,
                src => src.User.Surname);

        #endregion

        #region Ingredient

        config.NewConfig<ShoppingCategory, ShoppingCategoryDisplayDto>()
            .Map(d => d.Name,
                src => HelperFunctions.GetLocalizedName(src.Names, GetLanguageCode()));

        config.NewConfig<Ingredient, AdminIngredientDisplayDto>()
            .Map(d => d.UserEmail,
                src => src.Creator.Email)
            .Map(d => d.ImageUrl,
                src => HelperFunctions.GetImageUrl(GetBaseUrl(), HelperFunctions.ImageCategory.Ingredients,
                    src.ImageUrl))
            .Map(d => d.AdditionalUnits,
                src => src.IngredientUnits)
            .MaxDepth(3);

        config.NewConfig<Ingredient, AdminIngredientPreviewDto>()
            .Map(d => d.ImageUrl,
                src => HelperFunctions.GetImageUrl(GetBaseUrl(), HelperFunctions.ImageCategory.Ingredients,
                    src.ImageUrl));


        config.NewConfig<Ingredient, IngredientPreviewDto>()
            .Map(d => d.Name,
                src => HelperFunctions.GetLocalizedName(src.Names, GetLanguageCode()))
            .Map(d => d.ImageUrl,
                src => HelperFunctions.GetImageUrl(GetBaseUrl(), HelperFunctions.ImageCategory.Ingredients,
                    src.ImageUrl))
            .Map(d => d.SelectedUnit,
                src => src.DefaultUnit)
            .MaxDepth(2);

        config.NewConfig<IngredientUnit, IngredientUnitPreviewDto>()
            .Map(d => d.Unit,
                src => src.Unit)
            .MaxDepth(2);


        #endregion

        #region Inventory

        config.NewConfig<InventoryMealPlanAllocation, AllocationDisplayDto>()
            .Map(d => d.Grams, src => src.AllocatedQuantityInGrams)
            .Map(d => d.MealPlanId, src => src.MealPlanIngredient.MealPlanId)
            .Map(d => d.RecipeName,
                src => HelperFunctions.GetLocalizedName(src.MealPlanIngredient.MealPlan.Recipe.Titles, GetLanguageCode()))
            .Map(d => d.Date, src => DateOnly.FromDateTime(src.MealPlanIngredient.MealPlan.Date))
            .Map(d => d.MealType, src => src.MealPlanIngredient.MealPlan.MealType);

        config.NewConfig<InventoryItem, InventoryItemDisplayDto>()
            .Map(d => d.Allocations,
                src => src.Allocations.OrderBy(a => a.MealPlanIngredient.MealPlan.Date).ThenBy(a => a.MealPlanIngredient.MealPlan.MealType))
            .Map(d => d.ShoppingCategory,
                src => src.Ingredient != null ? (src.Ingredient.BaseIngredient ?? src.Ingredient).ShoppingCategory : null)
            .Map(d => d.BaseIngredient,
                src => src.Ingredient != null ? src.Ingredient.BaseIngredient : null)
            .Map(d => d.AllocatedQuantityInGrams,
                src => src.Allocations != null ? src.Allocations.Sum(a => a.AllocatedQuantityInGrams) : 0)
            .AfterMapping((src, dest) =>
            {
                if (dest.Unit != null && src.Ingredient?.IngredientUnits != null)
                {
                    var matchingUnit = src.Ingredient.IngredientUnits
                        .FirstOrDefault(iu => iu != null && iu.UnitId == src.UnitId);

                    dest.Unit.ConversionFactor = matchingUnit?.AmountInGrams ?? 1;
                }

                SetDefaultUnitConversion(src.Ingredient, dest.Ingredient);
                SetDefaultUnitConversion(src.Ingredient?.BaseIngredient, dest.BaseIngredient);
            });

        config.NewConfig<ShoppingListItem, ShoppingItemDisplayDto>()
            .Map(d => d.BaseIngredient,
                src => src.Ingredient.BaseIngredient)
            .Map(d => d.ShoppingCategory,
                src => src.Ingredient.BaseIngredient != null ? src.Ingredient.BaseIngredient.ShoppingCategory : src.ShoppingCategory ?? src.Ingredient.ShoppingCategory)
            .Map(d => d.RecipeAllocationName,
                src => src.MealPlanIngredientId.HasValue ? HelperFunctions.GetLocalizedName(src.MealPlanIngredient.MealPlan.Recipe.Titles, GetLanguageCode()) : string.Empty)
            .Map(d => d.MealPlanDate,
                src => src.MealPlanIngredient.MealPlan.Date)
            .AfterMapping((src, dest) =>
            {
                SetDefaultUnitConversion(src.Ingredient, dest.Ingredient);
                SetDefaultUnitConversion(src.Ingredient.BaseIngredient, dest.BaseIngredient);
            });

        #endregion

        #region MealPlan

        config.NewConfig<MealPlan, MealPlanPreviewDto>()
            .Map(d => d.RecipeName,
                src => HelperFunctions.GetLocalizedName(src.Recipe.Titles, GetLanguageCode()))
            .Map(d => d.RecipePhotoUrl,
                src => HelperFunctions.GetImageUrl(GetBaseUrl(), HelperFunctions.ImageCategory.Recipes, src.Recipe.PhotoUrl))
            .Map(d => d.Ingredients,
                src => src.MealPlanIngredients)
            .Map(d => d.UsersPreviews,
                src => src.Users)
            .MaxDepth(2);

        config.NewConfig<MealPlanIngredient, RecipeIngredientPreviewDto>()
            .Map(d => d.IngredientName, src =>
                src.Ingredient != null && src.Ingredient.Names != null ? HelperFunctions.GetLocalizedName(src.Ingredient.Names, GetLanguageCode()) : string.Empty)
            .Map(d => d.Brand, src =>
                src.Ingredient != null ? src.Ingredient.Brand : null)
            .Map(d => d.UnitName, src =>
                src.Unit != null && src.Unit.Names != null ? HelperFunctions.GetLocalizedName(src.Unit.Names, GetLanguageCode()) : string.Empty)
            .Map(d => d.UnitCode, src =>
                src.Unit != null ? src.Unit.Code : string.Empty);

        #endregion

        #region Recipe

        config.NewConfig<Recipe, RecipeDetailsDto>()
            .PreserveReference(true)
            .Map(d => d.Title,
                src => HelperFunctions.GetLocalizedName(src.Titles, GetLanguageCode()))
            .Map(d => d.PhotoUrl,
                src => HelperFunctions.GetImageUrl(GetBaseUrl(), HelperFunctions.ImageCategory.Recipes,
                    src.PhotoUrl))
            .Map(d => d.Difficulty,
                src => (DifficultyLevel)src.Difficulty)
            .Map(d => d.UserName,
                src => src.User != null ? src.User.Name : string.Empty)
            .Map(d => d.UserSurname,
                src => src.User != null ? src.User.Surname : string.Empty)
            .MaxDepth(2);

        config.NewConfig<RecipeIngredient, RecipeIngredientPreviewDto>()
            .PreserveReference(true)
            .Map(d => d.IngredientName,
                src => HelperFunctions.GetLocalizedName(src.Ingredient.Names, GetLanguageCode()))
            .Map(d => d.Brand,
                src => src.Ingredient.Brand)
            .Map(d => d.UnitName,
                src => HelperFunctions.GetLocalizedName(src.Unit.Names, GetLanguageCode()))
            .Map(d => d.UnitCode,
                src => src.Unit.Code);

        config.NewConfig<Recipe, RecipePreviewDto>()
            .Map(d => d.Title,
                src => HelperFunctions.GetLocalizedName(src.Titles, GetLanguageCode()))
            .Map(d => d.PhotoUrl,
                src => HelperFunctions.GetImageUrl(GetBaseUrl(), HelperFunctions.ImageCategory.Recipes, src.PhotoUrl));

        config.NewConfig<RecipeStep, RecipeStepDisplayDto>()
            .Map(d => d.Description,
                src => HelperFunctions.GetLocalizedName(src.Descriptions, GetLanguageCode()));

        #endregion

        #region Unit

        config.NewConfig<Unit, UnitPreviewDto>()
            .Map(d => d.Name,
                src => HelperFunctions.GetLocalizedName(src.Names, GetLanguageCode()));

        config.NewConfig<IngredientUnit, UnitPreviewDto>()
            .Map(d => d.Id,
                src => src.UnitId)
            .Map(d => d.Name,
                src => HelperFunctions.GetLocalizedName(src.Unit.Names, GetLanguageCode()))
            .Map(d => d.Code,
                src => src.Unit.Code)
            .Map(d => d.ConversionFactor,
                src => src.AmountInGrams);

        #endregion

        #region User

        config.NewConfig<User, AdminUserDisplayDto>()
            .Map(d => d.AvatarUrl,
                src => HelperFunctions.GetImageUrl(GetBaseUrl(), HelperFunctions.ImageCategory.Users, src.AvatarUrl));

        config.NewConfig<User, UserDisplayDto>()
            .Map(d => d.AvatarUrl,
                src => HelperFunctions.GetImageUrl(GetBaseUrl(), HelperFunctions.ImageCategory.Users, src.AvatarUrl));

        #endregion

    }
}
