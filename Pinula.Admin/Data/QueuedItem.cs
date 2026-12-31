using System;

namespace Pinula.Admin.Data;

public abstract class QueuedItem
{
    public Guid Id { get; set; }
    public required string Title { get; set; }
    public ReviewState State { get; set; }
    public DateTime? SkippedAt { get; set; }
    public string? ImagePrompt { get; set; }
    public bool IsPromptEdited { get; set; }
}

public class QueuedRecipe : QueuedItem
{
    public int CookingTime { get; set; }
}

public class QueuedIngredient : QueuedItem
{
    public required string EnglishName { get; set; }
    public required string CzechName { get; set; }
    public required string ShoppingCategory { get; set; }
    public int RecipeCount { get; set; }
    public int Popularity { get; set; }
}

public enum ReviewState
{
    Waiting = 0,
    Approved = 1
}
