using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinula.API.Migrations
{
    /// <inheritdoc />
    public partial class AddSetAsideGrams : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "skipped_grams",
                table: "meal_plan_ingredients");

            migrationBuilder.AddColumn<decimal>(
                name: "set_aside_grams",
                table: "inventory_items",
                type: "numeric(10,3)",
                precision: 10,
                scale: 3,
                nullable: false,
                defaultValue: 0m);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "set_aside_grams",
                table: "inventory_items");

            migrationBuilder.AddColumn<decimal>(
                name: "skipped_grams",
                table: "meal_plan_ingredients",
                type: "numeric(10,3)",
                precision: 10,
                scale: 3,
                nullable: false,
                defaultValue: 0m);
        }
    }
}
