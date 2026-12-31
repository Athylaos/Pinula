using Microsoft.EntityFrameworkCore;

namespace Pinula.Admin.Data;

public class AdminDbContext(DbContextOptions<AdminDbContext> options) : DbContext(options)
{
    public DbSet<QueuedRecipe> Recipes => Set<QueuedRecipe>();
    public DbSet<QueuedIngredient> Ingredients => Set<QueuedIngredient>();
}
