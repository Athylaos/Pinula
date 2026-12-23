using System.Text;

using Pinula.Shared.DTOs;

namespace Pinula.Shared.Constants;

public static class ValidationRules
{
    public const int PasswordMinLength = 6;
    public const int PasswordMaxBytes = 72;
    public const int VerificationCodeResendSeconds = 60;

    private const decimal MaxCaloriesPer100g = 900;
    private const decimal NutritionTolerance = 1;

    public static bool IsPasswordTooLong(string? password) =>
        password is not null && Encoding.UTF8.GetByteCount(password) > PasswordMaxBytes;

    public static string NormalizeBarcode(string barcode)
    {
        var code = barcode.Replace(" ", "");
        return code.Length == 12 ? $"0{code}" : code;
    }

    public static bool IsBarcode(string barcode) =>
        barcode.Length is >= 8 and <= 14 && barcode.All(char.IsAsciiDigit);

    public static bool IsNutritionPlausible(IngredientCreateDto ingredient) =>
        ingredient.Calories <= MaxCaloriesPer100g
        && ingredient.SaturatedFats <= ingredient.Fats + NutritionTolerance
        && ingredient.Sugars <= ingredient.Carbohydrates + NutritionTolerance
        && ingredient.Fats + ingredient.Carbohydrates + ingredient.Proteins + ingredient.Salt <= 100 + NutritionTolerance;
}
