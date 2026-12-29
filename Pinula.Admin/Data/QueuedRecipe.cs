using System;

namespace Pinula.Admin.Data;

public class QueuedRecipe
{
    public Guid Id { get; set; }
    public required string Title { get; set; }
    public int CookingTime { get; set; }
    public ReviewState State { get; set; }
    public DateTime? SkippedAt { get; set; }
    public string? ImagePrompt { get; set; }
    public bool IsPromptEdited { get; set; }
}

public enum ReviewState
{
    Waiting = 0,
    Approved = 1
}
