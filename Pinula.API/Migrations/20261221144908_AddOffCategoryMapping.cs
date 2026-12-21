using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinula.API.Migrations
{
    /// <inheritdoc />
    public partial class AddOffCategoryMapping : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "off_category_mappings",
                columns: table => new
                {
                    off_category_tag = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    base_ingredient_id = table.Column<Guid>(type: "uuid", nullable: false),
                    is_manual = table.Column<bool>(type: "boolean", nullable: false, defaultValue: false),
                    updated_at = table.Column<DateTime>(type: "timestamp(0) with time zone", precision: 0, nullable: false, defaultValueSql: "CURRENT_TIMESTAMP")
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_off_category_mappings", x => x.off_category_tag);
                    table.ForeignKey(
                        name: "fk_off_category_mappings_ingredients_base_ingredient_id",
                        column: x => x.base_ingredient_id,
                        principalTable: "ingredients",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_off_category_mappings_base_ingredient_id",
                table: "off_category_mappings",
                column: "base_ingredient_id");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "off_category_mappings");
        }
    }
}
