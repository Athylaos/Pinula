using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinula.API.Migrations
{
    /// <inheritdoc />
    public partial class FixRecipeIngredientConversionFactor : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                UPDATE recipe_ingredients ri
                SET conversion_factor = COALESCE(
                    (SELECT iu.amount_in_grams FROM ingredient_units iu
                     WHERE iu.ingredient_id = ri.ingredient_id AND iu.unit_id = ri.unit_id), 1)
                WHERE ri.conversion_factor = 0;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {

        }
    }
}
