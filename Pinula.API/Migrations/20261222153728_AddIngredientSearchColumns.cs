using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinula.API.Migrations
{
    /// <inheritdoc />
    public partial class AddIngredientSearchColumns : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterDatabase()
                .Annotation("Npgsql:PostgresExtension:pg_trgm", ",,")
                .Annotation("Npgsql:PostgresExtension:unaccent", ",,");

            migrationBuilder.Sql("""
                                 CREATE FUNCTION search_normalize(value text) RETURNS text
                                 LANGUAGE sql IMMUTABLE STRICT PARALLEL SAFE
                                 AS $$ SELECT replace(lower(public.unaccent('public.unaccent'::regdictionary, value)), 'yoghurt', 'yogurt') $$;
                                 """);

            migrationBuilder.AddColumn<string>(
                name: "search_cs",
                table: "ingredients",
                type: "text",
                nullable: true,
                computedColumnSql: "search_normalize(coalesce(names ->> 'cs', '') || ' ' || coalesce(names ->> 'cs_alt', '') || ' ' || coalesce(brand, ''))",
                stored: true);

            migrationBuilder.AddColumn<string>(
                name: "search_en",
                table: "ingredients",
                type: "text",
                nullable: true,
                computedColumnSql: "search_normalize(coalesce(names ->> 'en', '') || ' ' || coalesce(brand, ''))",
                stored: true);

            migrationBuilder.CreateIndex(
                name: "ix_ingredients_search_cs",
                table: "ingredients",
                column: "search_cs")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });

            migrationBuilder.CreateIndex(
                name: "ix_ingredients_search_en",
                table: "ingredients",
                column: "search_en")
                .Annotation("Npgsql:IndexMethod", "gin")
                .Annotation("Npgsql:IndexOperators", new[] { "gin_trgm_ops" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_ingredients_search_cs",
                table: "ingredients");

            migrationBuilder.DropIndex(
                name: "ix_ingredients_search_en",
                table: "ingredients");

            migrationBuilder.DropColumn(
                name: "search_cs",
                table: "ingredients");

            migrationBuilder.DropColumn(
                name: "search_en",
                table: "ingredients");

            migrationBuilder.AlterDatabase()
                .OldAnnotation("Npgsql:PostgresExtension:pg_trgm", ",,")
                .OldAnnotation("Npgsql:PostgresExtension:unaccent", ",,");

            migrationBuilder.Sql("DROP FUNCTION search_normalize(text);");
        }
    }
}
