using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinula.Admin.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddIsPromptEdited : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsPromptEdited",
                table: "Recipes",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsPromptEdited",
                table: "Recipes");
        }
    }
}
