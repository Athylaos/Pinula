using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinula.Admin.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddImagePrompt : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ImagePrompt",
                table: "Recipes",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "ImagePrompt",
                table: "Recipes");
        }
    }
}
