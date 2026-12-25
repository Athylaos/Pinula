namespace Pinula.Shared.Constants;

public static class CategoryCodes
{
    public const int MaxLength = 50;

    public const string Diets = "DIETS";

    public const string Vegetarian = "VEGETARIAN";
    public const string Vegan = "VEGAN";
    public const string HighProtein = "HIGH_PROTEIN";
    public const string GlutenFree = "GLUTEN_FREE";
    public const string LactoseFree = "LACTOSE_FREE";
    public const string LowCarb = "LOW_CARB";

    private static readonly HashSet<string> AssignedDiets = [Vegetarian, Vegan, HighProtein, GlutenFree, LactoseFree, LowCarb];

    public static bool IsAssignedDiet(string? code) => code is not null && AssignedDiets.Contains(code);
}
