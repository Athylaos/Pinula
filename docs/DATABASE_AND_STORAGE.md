# Database and storage

PostgreSQL 16 through EF Core (Npgsql). Uploaded images are stored as WebP files on disk.

---

## Data model

18 entities in `Pinula.API/Models`, in five groups:

| Group | Entities | What they hold |
|---|---|---|
| Users and households | `User`, `Group`, `VerificationCode` | accounts, roles and permissions, households with invite codes, email codes |
| Recipes | `Recipe`, `RecipeStep`, `RecipeIngredient`, `RecipeUser`, `Comment`, `Category` | recipes, steps, ingredients, favourites, comments and ratings, category tree |
| Ingredients | `Ingredient`, `IngredientUnit`, `Unit`, `ShoppingCategory` | nutrition per 100 g, gram conversion per unit, product → base ingredient link, shop sections |
| Meal planning | `MealPlan`, `MealPlanIngredient` | planned meals with their own copy of the ingredient amounts and the people who eat |
| Pantry | `InventoryItem`, `InventoryMealPlanAllocation`, `ShoppingListItem` | stock with expiry dates, reservations for planned meals, shopping list |

![Database schema](images/db_scheme.svg)

Meal plans, pantry and shopping list belong to a `Group` (household), not to a user. Recipes, ingredients and comments belong to the user who created them and become visible to everyone once approved.

---

## Decisions in the schema

* **Names in snake_case:** C# names are mapped to `snake_case` tables and columns by `UseSnakeCaseNamingConvention()`.
* **Translated texts in `jsonb`:** names and titles (`Ingredient.Names`, `Recipe.Titles`, `RecipeStep.Descriptions`, `Category`, `Unit` and `ShoppingCategory` names) are `Dictionary<string, string>` stored as `jsonb`, for example `{"cs": "Mouka", "en": "Flour"}`. The requested language is used first, then English, then a default text. Npgsql translates `Names[lang]` to SQL, so lists read only the one string they need. See [ADR-002](ADR.md#adr-002-postgresql-jsonb-dictionaries-over-normalized-translation-tables).
* **Amounts:** recipe and meal plan ingredients store the quantity in their unit plus the gram conversion at that time (`ConversionFactor`). Pantry items, shopping list items and reservations store grams directly (`QuantityInGrams`). Quantities have 3 decimal places, conversions 6.
* **Soft delete:** recipes, comments and used ingredients have `IsDeleted`, so old meal plans and comments keep working. `IsApproved` and `Checked` are moderation flags.
* **Hierarchies:** `Category.ParentCategoryId` builds the category tree, `Ingredient.BaseIngredientId` links a specific product to its generic ingredient.
* **Recipe categories:** saving a recipe also adds the parents of its categories. Diets with a `Category.Code` (`VEGAN`, `HIGH_PROTEIN`, ...) are assigned from the ingredients and nutrition by `RecipeCalculator`, never picked by the user.
* **One shopping item per meal ingredient:** a unique index on `ShoppingListItem.MealPlanIngredientId`.
* **UTC:** dates coming from the client (such as expiry dates) are stored as UTC.

---

## Reference data

Units and shop sections must exist before ingredients can be created. There is no seeder for them. On staging and production they were inserted with a SQL script or restored from a database dump. Units can also be added later in the admin UI.

Recipe categories and diet codes are in `tools/data-generator/sql/insert_recipe_categories.sql`. After running it, call `POST /script/recalculate-recipes` once to update existing recipes. `POST /script/import-recipes` imports prepared recipes as unapproved.

`NutriDbSeeder` can import ingredients from a JSON file with Czech nutrition data. It is a one-off helper and is not run on startup.

Ingredient details and images can be filled in later with the Python scripts in `tools/data-generator`:

* `enrich_ingredients.py` asks Gemini for translations and nutrition values and sends them to admin endpoints (`/script/...`).
* `generate_images_ingredients.py` generates ingredient images locally with Stable Diffusion XL and uploads them.

Both scripts run on a developer machine, not in the API ([ADR-009](ADR.md#adr-009-python-scripts-for-ai-data-enrichment)).

---

## Images

Uploads go through `ImageProcessingService` (SkiaSharp) and are saved under `wwwroot/images/{recipes,ingredients,categories,avatars}`. In Docker this folder is a volume on the host.

1. **Checks:** at most 5 MB (`413`), a supported image format (`415`), at most 10 000 px per side and 40 Mpx in total.
2. **Resize:** recipes and ingredients to at most 1200 px wide, categories 800 px, avatars cropped to 600 × 600. Smaller images are not enlarged.
3. **WebP:** quality 80 (category icons 100).
4. **Cleanup:** the previous file is deleted when an image is replaced. Default images (`default_*`) are never deleted, and only the file name is used, so a path cannot point outside the folder.

The client shows the same error codes for image errors on every form (`Error.Image.*`).

---

## Migrations

EF Core migrations stored in `Pinula.API/Migrations`. They are not applied on startup; see [Deployment](DEPLOYMENT.md#database-migrations).
