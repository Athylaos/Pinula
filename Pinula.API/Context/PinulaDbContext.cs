using System;
using System.Collections.Generic;
using System.Text.Json;
using Pinula.API.Models;
using Pinula.Shared.Constants;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.ChangeTracking.Internal;
using Microsoft.EntityFrameworkCore.Internal;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Pinula.API.Context;

public partial class PinulaDbContext : DbContext
{
    public PinulaDbContext()
    {
    }

    public PinulaDbContext(DbContextOptions<PinulaDbContext> options)
        : base(options)
    {
    }

    public virtual DbSet<Category> Categories { get; set; }

    public virtual DbSet<Comment> Comments { get; set; }

    public virtual DbSet<Ingredient> Ingredients { get; set; }

    public virtual DbSet<IngredientUnit> IngredientUnits { get; set; }

    public virtual DbSet<OffCategoryMapping> OffCategoryMappings { get; set; }

    public virtual DbSet<ShoppingCategory> ShoppingCategories { get; set; }

    public virtual DbSet<Recipe> Recipes { get; set; }

    public virtual DbSet<RecipeIngredient> RecipeIngredients { get; set; }

    public virtual DbSet<RecipeStep> RecipeSteps { get; set; }

    public virtual DbSet<RecipeUser> RecipeUsers { get; set; }

    public virtual DbSet<Unit> Units { get; set; }

    public virtual DbSet<User> Users { get; set; }

    public virtual DbSet<Group> Groups { get; set; }

    public virtual DbSet<MealPlan> MealPlans { get; set; }

    public virtual DbSet<MealPlanIngredient> MealPlanIngredients { get; set; }

    public virtual DbSet<InventoryItem> InventoryItems { get; set; }

    public virtual DbSet<ShoppingListItem> ShoppingListItems { get; set; }

    public virtual DbSet<InventoryMealPlanAllocation> InventoryMealPlanAllocations { get; set; }

    public virtual DbSet<VerificationCode> VerificationCodes { get; set; }

    public static string? SearchNormalize(string? value) =>
        throw new NotSupportedException("This method can only be used in database queries.");

    public static string? Translation(Dictionary<string, string> names, string lang) =>
        throw new NotSupportedException("This method can only be used in database queries.");

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        if (Database.IsNpgsql())
        {
            modelBuilder.HasPostgresExtension("pg_trgm");
            modelBuilder.HasPostgresExtension("unaccent");
            modelBuilder.HasDbFunction(() => SearchNormalize(default)).HasName("search_normalize");
            modelBuilder.HasDbFunction(() => Translation(default!, default!)).HasName("jsonb_extract_path_text").IsBuiltIn()
                .HasParameter("names").HasStoreType("jsonb");
        }

        modelBuilder.Entity<Category>(entity =>
        {
            entity.Property(e => e.Names).HasColumnType("jsonb").IsRequired();
            entity.Property(e => e.PictureUrl).HasDefaultValue("default_category_picture.png");
            entity.Property(e => e.Code).HasMaxLength(CategoryCodes.MaxLength);

            entity.HasIndex(e => e.Code).IsUnique();

            entity.HasOne(d => d.ParentCategory).WithMany(p => p.ChildCategories).HasForeignKey(d => d.ParentCategoryId);
        });

        modelBuilder.Entity<Comment>(entity =>
        {
            entity.Property(e => e.CreatedAt).HasPrecision(0).HasDefaultValueSql("timezone('utc', now())");
            entity.Property(e => e.IsApproved).HasDefaultValue(true);
            entity.Property(e => e.IsDeleted).HasDefaultValue(false);
            entity.Property(e => e.IsEdited).HasDefaultValue(false);

            entity.HasOne(d => d.ParentComment).WithMany(p => p.Replies).HasForeignKey(d => d.ParentCommentId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(d => d.Recipe).WithMany(p => p.Comments).HasForeignKey(d => d.RecipeId).OnDelete(DeleteBehavior.ClientSetNull);
            entity.HasOne(d => d.User).WithMany(p => p.Comments).HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.ClientSetNull);
        });

        modelBuilder.Entity<Ingredient>(entity =>
        {
            entity.Property(e => e.Names).HasColumnType("jsonb").IsRequired();
            entity.Property(e => e.Brand).HasMaxLength(200);
            entity.Property(e => e.Barcode).HasMaxLength(32);
            entity.Property(e => e.SourceUpdatedAt).HasPrecision(0);

            entity.HasIndex(e => e.Barcode).IsUnique();
            entity.HasIndex(e => e.Type);

            if (Database.IsNpgsql())
            {
                entity.Property(e => e.Allergens).HasDefaultValueSql("'{}'::text[]");
                entity.HasIndex(e => e.Barcode).IsUnique().HasFilter("barcode IS NOT NULL");

                entity.ToTable(t => t.HasCheckConstraint("ck_ingredients_base_has_no_parent", "type <> 0 OR base_ingredient_id IS NULL"));

                entity.Property(e => e.SearchCs).HasComputedColumnSql(
                    "search_normalize(coalesce(names ->> 'cs', '') || ' ' || coalesce(names ->> 'cs_alt', '') || ' ' || coalesce(brand, ''))", stored: true);
                entity.Property(e => e.SearchEn).HasComputedColumnSql(
                    "search_normalize(coalesce(names ->> 'en', '') || ' ' || coalesce(brand, ''))", stored: true);
                entity.HasIndex(e => e.SearchCs).HasMethod("gin").HasOperators("gin_trgm_ops");
                entity.HasIndex(e => e.SearchEn).HasMethod("gin").HasOperators("gin_trgm_ops");
            }

            entity.Property(e => e.IsDeleted).HasDefaultValue(false);
            entity.Property(e => e.IsApproved).HasDefaultValue(true);
            entity.Property(e => e.IngredientCreated).HasPrecision(0).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.Checked).HasDefaultValue(false);

            entity.Property(e => e.EdibleRatio).HasPrecision(4, 2);

            entity.Property(e => e.Calories).HasPrecision(10, 3);
            entity.Property(e => e.Fats).HasPrecision(10, 3);
            entity.Property(e => e.SaturatedFats).HasPrecision(10, 3);
            entity.Property(e => e.Carbohydrates).HasPrecision(10, 3);
            entity.Property(e => e.Sugars).HasPrecision(10, 3);
            entity.Property(e => e.Proteins).HasPrecision(10, 3);
            entity.Property(e => e.Fiber).HasPrecision(10, 3);
            entity.Property(e => e.Salt).HasPrecision(10, 3);

            entity.HasOne(d => d.DefaultUnit).WithMany(p => p.Ingredients).HasForeignKey(d => d.DefaultUnitId).OnDelete(DeleteBehavior.ClientSetNull);
            entity.HasOne(d => d.BaseIngredient).WithMany(p => p.BrandedProducts).HasForeignKey(d => d.BaseIngredientId).OnDelete(DeleteBehavior.ClientSetNull);
            entity.HasOne(d => d.ShoppingCategory).WithMany(p => p.Ingredients).HasForeignKey(d => d.ShoppingCategoryId).OnDelete(DeleteBehavior.ClientSetNull);
            entity.HasOne(d => d.Creator).WithMany(p => p.Ingredients).HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.ClientSetNull);
        });

        modelBuilder.Entity<IngredientUnit>(entity =>
        {
            entity.HasKey(e => new { e.UnitId, e.IngredientId });
            entity.Property(e => e.AmountInGrams).HasPrecision(12, 6);

            entity.HasOne(d => d.Ingredient).WithMany(p => p.IngredientUnits).HasForeignKey(d => d.IngredientId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(d => d.Unit).WithMany(p => p.IngredientUnits).HasForeignKey(d => d.UnitId).OnDelete(DeleteBehavior.ClientSetNull);
        });

        modelBuilder.Entity<OffCategoryMapping>(entity =>
        {
            entity.HasKey(e => e.OffCategoryTag);
            entity.Property(e => e.OffCategoryTag).HasMaxLength(200);
            entity.Property(e => e.IsManual).HasDefaultValue(false);
            entity.Property(e => e.UpdatedAt).HasPrecision(0).HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasOne(d => d.BaseIngredient).WithMany(p => p.OffCategoryMappings).HasForeignKey(d => d.BaseIngredientId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<ShoppingCategory>(entity =>
        {
            entity.Property(e => e.Names).HasColumnType("jsonb").IsRequired();
        });

        modelBuilder.Entity<Recipe>(entity =>
        {
            entity.Property(e => e.Titles).HasColumnType("jsonb").IsRequired();

            entity.Property(e => e.Calories).HasPrecision(10, 3);
            entity.Property(e => e.Carbohydrates).HasPrecision(10, 3);
            entity.Property(e => e.Sugars).HasPrecision(10, 3);
            entity.Property(e => e.Fats).HasPrecision(10, 3);
            entity.Property(e => e.SaturatedFats).HasPrecision(10, 3);
            entity.Property(e => e.Proteins).HasPrecision(10, 3);
            entity.Property(e => e.Fiber).HasPrecision(10, 3);
            entity.Property(e => e.Salt).HasPrecision(10, 3);
            entity.Property(e => e.Rating).HasPrecision(3, 2);
            entity.Property(e => e.RecipeCreated).HasPrecision(0).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.IsApproved).HasDefaultValue(true);
            entity.Property(e => e.IsDeleted).HasDefaultValue(false);
            entity.Property(e => e.Checked).HasDefaultValue(false);
            entity.Property(e => e.IsVegan).HasDefaultValue(false);
            entity.Property(e => e.IsVegetarian).HasDefaultValue(false);
            entity.Property(e => e.IsGlutenFree).HasDefaultValue(false);
            entity.Property(e => e.IsLactoseFree).HasDefaultValue(false);

            entity.HasOne(d => d.ServingUnit).WithMany(p => p.Recipes).HasForeignKey(d => d.ServingUnitId).OnDelete(DeleteBehavior.ClientSetNull);
            entity.HasOne(d => d.User).WithMany(p => p.Recipes).HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.ClientSetNull);

            entity.HasMany(d => d.Categories).WithMany(p => p.Recipes);
        });

        modelBuilder.Entity<RecipeIngredient>(entity =>
        {
            entity.HasKey(e => new { e.RecipeId, e.IngredientId });
            entity.Property(e => e.ConversionFactor).HasPrecision(12, 6);
            entity.Property(e => e.Quantity).HasPrecision(10, 3);

            entity.HasOne(d => d.Ingredient).WithMany(p => p.RecipeIngredients).HasForeignKey(d => d.IngredientId).OnDelete(DeleteBehavior.ClientSetNull);
            entity.HasOne(d => d.Recipe).WithMany(p => p.RecipeIngredients).HasForeignKey(d => d.RecipeId).OnDelete(DeleteBehavior.ClientSetNull);
            entity.HasOne(d => d.Unit).WithMany(p => p.RecipeIngredients).HasForeignKey(d => d.UnitId).OnDelete(DeleteBehavior.ClientSetNull);
        });

        modelBuilder.Entity<RecipeStep>(entity =>
        {
            entity.Property(e => e.Descriptions).HasColumnType("jsonb").IsRequired();
            entity.Property(e => e.StepNumber).HasDefaultValue((short)1);

            entity.HasOne(d => d.Recipe).WithMany(p => p.RecipeSteps).HasForeignKey(d => d.RecipeId).OnDelete(DeleteBehavior.ClientSetNull);
        });

        modelBuilder.Entity<RecipeUser>(entity =>
        {
            entity.HasKey(e => new { e.RecipeId, e.UserId });

            entity.HasOne(d => d.Recipes).WithMany(p => p.RecipeUsers).HasForeignKey(d => d.RecipeId).OnDelete(DeleteBehavior.ClientSetNull);
            entity.HasOne(d => d.Users).WithMany(p => p.RecipeUsers).HasForeignKey(d => d.UserId).OnDelete(DeleteBehavior.ClientSetNull);
        });

        modelBuilder.Entity<Unit>(entity =>
        {
            entity.HasIndex(e => e.Code).IsUnique();
            entity.Property(e => e.Names).HasColumnType("jsonb").IsRequired();
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.HasIndex(e => e.Email).IsUnique();
            entity.Property(e => e.AvatarUrl).HasDefaultValue("default_avatar.png");
            entity.Property(e => e.Role).HasDefaultValue("user");
            entity.Property(e => e.UserCreated).HasPrecision(0).HasDefaultValueSql("CURRENT_TIMESTAMP");
            entity.Property(e => e.CanComment).HasDefaultValue(true);
            entity.Property(e => e.CanCreateRecipes).HasDefaultValue(true);

            entity.HasOne(u => u.Group).WithMany(g => g.Users).HasForeignKey(u => u.GroupId).OnDelete(DeleteBehavior.SetNull);
        });

        modelBuilder.Entity<Group>(entity =>
        {
            entity.Property(g => g.Name).IsRequired().HasMaxLength(100);
            entity.Property(g => g.InviteCode).IsRequired().HasMaxLength(25);
        });

        modelBuilder.Entity<MealPlan>(entity =>
        {
            entity.Property(mp => mp.Date).IsRequired();
            entity.Property(mp => mp.MealType).IsRequired();
            entity.Property(mp => mp.Servings).HasDefaultValue(1);
            entity.Property(mp => mp.IsCooked).HasDefaultValue(false);

            entity.HasOne(mp => mp.Group).WithMany(g => g.MealPlans).HasForeignKey(mp => mp.GroupId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(mp => mp.Recipe).WithMany(r => r.MealPlans).HasForeignKey(mp => mp.RecipeId).OnDelete(DeleteBehavior.Cascade);

            entity.HasMany(mp => mp.Users).WithMany(u => u.MealPlans);
        });

        modelBuilder.Entity<MealPlanIngredient>(entity =>
        {
            entity.HasKey(e => e.Id);
            entity.Property(e => e.ConversionFactor).HasPrecision(12, 6);
            entity.Property(e => e.Quantity).HasPrecision(10, 3);

            entity.HasOne(d => d.Ingredient).WithMany(p => p.MealPlanIngredients).HasForeignKey(d => d.IngredientId).OnDelete(DeleteBehavior.ClientSetNull);
            entity.HasOne(d => d.MealPlan).WithMany(p => p.MealPlanIngredients).HasForeignKey(d => d.MealPlanId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(d => d.Unit).WithMany(p => p.MealPlanIngredients).HasForeignKey(d => d.UnitId).OnDelete(DeleteBehavior.ClientSetNull);
        });

        modelBuilder.Entity<InventoryItem>(entity =>
        {
            entity.Property(e => e.Quantity).HasPrecision(10, 3).IsRequired();
            entity.Property(e => e.QuantityInGrams).HasPrecision(10, 3).IsRequired();
            entity.Property(e => e.SetAsideGrams).HasPrecision(10, 3);

            entity.HasOne(e => e.Group).WithMany(g => g.InventoryItems).HasForeignKey(e => e.GroupId);
            entity.HasOne(e => e.Ingredient).WithMany(i => i.InventoryItems).HasForeignKey(e => e.IngredientId);
            entity.HasOne(e => e.Unit).WithMany(u => u.InventoryItems).HasForeignKey(e => e.UnitId);
        });

        modelBuilder.Entity<ShoppingListItem>(entity =>
        {
            entity.Property(e => e.Quantity).IsRequired();
            entity.Property(e => e.QuantityInGrams).IsRequired();
            entity.Property(e => e.IsPurchased).HasDefaultValue(false);

            entity.HasOne(e => e.Group).WithMany(g => g.ShoppingListItems).HasForeignKey(e => e.GroupId);
            entity.HasOne(e => e.Ingredient).WithMany(i => i.ShoppingListItems).HasForeignKey(e => e.IngredientId);
            entity.HasOne(e => e.Unit).WithMany(u => u.ShoppingListItems).HasForeignKey(e => e.UnitId);
            entity.HasOne(e => e.ShoppingCategory).WithMany(c => c.ShoppingListItems).HasForeignKey(e => e.ShoppingCategoryId);
            entity.HasOne(e => e.MealPlanIngredient).WithOne(m => m.ShoppingListItem).HasForeignKey<ShoppingListItem>(e => e.MealPlanIngredientId).OnDelete(DeleteBehavior.Cascade);
        });

        modelBuilder.Entity<InventoryMealPlanAllocation>(entity =>
        {
            entity.Property(e => e.AllocatedQuantityInGrams).HasPrecision(10, 3).IsRequired();
            entity.Property(e => e.AllocatedAt).HasPrecision(0).HasDefaultValueSql("CURRENT_TIMESTAMP");

            entity.HasIndex(e => new { e.InventoryItemId, e.MealPlanIngredientId }).IsUnique().HasDatabaseName("ix_allocations_inventory_item_meal_plan_ingredient");

            entity.HasOne(e => e.InventoryItem).WithMany(i => i.Allocations).HasForeignKey(e => e.InventoryItemId).OnDelete(DeleteBehavior.Cascade);
            entity.HasOne(e => e.MealPlanIngredient).WithMany(mp => mp.Allocations).HasForeignKey(e => e.MealPlanIngredientId).OnDelete(DeleteBehavior.Cascade);

        });

        modelBuilder.Entity<VerificationCode>(entity =>
        {
            entity.Property(e => e.Email).IsRequired();
            entity.Property(e => e.Code).IsRequired();
            entity.Property(e => e.Type).IsRequired();

            entity.HasOne(e => e.User).WithMany(u => u.VerificationCodes).OnDelete(DeleteBehavior.ClientSetNull);
            entity.HasIndex(e => new { e.Email, e.Code, e.Type, e.IsUsed });
        });

        var dictionaryJsonConverter = new ValueConverter<Dictionary<string, string>, string>(
            v => JsonSerializer.Serialize(v, (JsonSerializerOptions?)null),
            v => JsonSerializer.Deserialize<Dictionary<string, string>>(v, (JsonSerializerOptions?)null) ?? new Dictionary<string, string>()
        );

        if (Database.ProviderName != "Npgsql.EntityFrameworkCore.PostgreSQL")
        {
            foreach (var entityType in modelBuilder.Model.GetEntityTypes())
            {
                foreach (var property in entityType.GetProperties())
                {
                    if (property.ClrType == typeof(Dictionary<string, string>))
                    {
                        property.SetValueConverter(dictionaryJsonConverter);
                        property.SetColumnType("TEXT");
                    }
                }
            }
        }


        OnModelCreatingPartial(modelBuilder);
    }

    partial void OnModelCreatingPartial(ModelBuilder modelBuilder);
}
