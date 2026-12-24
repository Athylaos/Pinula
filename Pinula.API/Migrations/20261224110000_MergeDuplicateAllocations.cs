using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinula.API.Migrations
{
    /// <inheritdoc />
    public partial class MergeDuplicateAllocations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                                 UPDATE inventory_meal_plan_allocations a
                                 SET allocated_quantity_in_grams = d.total
                                 FROM (
                                     SELECT MIN(id::text)::uuid AS id, SUM(allocated_quantity_in_grams) AS total
                                     FROM inventory_meal_plan_allocations
                                     GROUP BY inventory_item_id, meal_plan_ingredient_id
                                     HAVING COUNT(*) > 1
                                 ) d
                                 WHERE a.id = d.id;

                                 DELETE FROM inventory_meal_plan_allocations a
                                 USING inventory_meal_plan_allocations b
                                 WHERE a.inventory_item_id = b.inventory_item_id
                                   AND a.meal_plan_ingredient_id = b.meal_plan_ingredient_id
                                   AND a.id::text > b.id::text;
                                 """);

            migrationBuilder.DropIndex(
                name: "ix_inventory_meal_plan_allocations_inventory_item_id",
                table: "inventory_meal_plan_allocations");

            migrationBuilder.CreateIndex(
                name: "ix_allocations_inventory_item_meal_plan_ingredient",
                table: "inventory_meal_plan_allocations",
                columns: new[] { "inventory_item_id", "meal_plan_ingredient_id" },
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_allocations_inventory_item_meal_plan_ingredient",
                table: "inventory_meal_plan_allocations");

            migrationBuilder.CreateIndex(
                name: "ix_inventory_meal_plan_allocations_inventory_item_id",
                table: "inventory_meal_plan_allocations",
                column: "inventory_item_id");
        }
    }
}
