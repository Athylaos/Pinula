using System;
using System.Collections.Generic;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Pinula.API.Migrations
{
    /// <inheritdoc />
    public partial class AddIngredientTypeAndSource : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AlterColumn<bool>(
                name: "is_vegetarian",
                table: "ingredients",
                type: "boolean",
                nullable: true,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldDefaultValue: false);

            migrationBuilder.AlterColumn<bool>(
                name: "is_vegan",
                table: "ingredients",
                type: "boolean",
                nullable: true,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldDefaultValue: false);

            migrationBuilder.AlterColumn<bool>(
                name: "is_lactose_free",
                table: "ingredients",
                type: "boolean",
                nullable: true,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldDefaultValue: false);

            migrationBuilder.AlterColumn<bool>(
                name: "is_gluten_free",
                table: "ingredients",
                type: "boolean",
                nullable: true,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldDefaultValue: false);

            migrationBuilder.AlterColumn<string>(
                name: "barcode",
                table: "ingredients",
                type: "character varying(32)",
                maxLength: 32,
                nullable: true,
                oldClrType: typeof(string),
                oldType: "text",
                oldNullable: true);

            migrationBuilder.AddColumn<List<string>>(
                name: "allergens",
                table: "ingredients",
                type: "text[]",
                nullable: false,
                defaultValueSql: "'{}'::text[]");

            migrationBuilder.AddColumn<string>(
                name: "brand",
                table: "ingredients",
                type: "character varying(200)",
                maxLength: 200,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "popularity",
                table: "ingredients",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<int>(
                name: "source",
                table: "ingredients",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<DateTime>(
                name: "source_updated_at",
                table: "ingredients",
                type: "timestamp(0) with time zone",
                precision: 0,
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "type",
                table: "ingredients",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.Sql("""
                UPDATE ingredients SET type = 1 WHERE base_ingredient_id IS NOT NULL;

                UPDATE ingredients SET source = 2 WHERE barcode ~ '^[0-9]+$';

                UPDATE ingredients SET source = 1
                WHERE barcode IS NULL AND user_id = 'e9b6415d-6b09-48de-86ee-03754dba3ae1';

                UPDATE ingredients SET barcode = NULL WHERE barcode !~ '^[0-9]+$';
                """);

            migrationBuilder.CreateIndex(
                name: "ix_ingredients_barcode",
                table: "ingredients",
                column: "barcode",
                unique: true,
                filter: "barcode IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "ix_ingredients_type",
                table: "ingredients",
                column: "type");

            migrationBuilder.AddCheckConstraint(
                name: "ck_ingredients_base_has_no_parent",
                table: "ingredients",
                sql: "type <> 0 OR base_ingredient_id IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_ingredients_barcode",
                table: "ingredients");

            migrationBuilder.DropIndex(
                name: "ix_ingredients_type",
                table: "ingredients");

            migrationBuilder.DropCheckConstraint(
                name: "ck_ingredients_base_has_no_parent",
                table: "ingredients");

            migrationBuilder.DropColumn(
                name: "allergens",
                table: "ingredients");

            migrationBuilder.DropColumn(
                name: "brand",
                table: "ingredients");

            migrationBuilder.DropColumn(
                name: "popularity",
                table: "ingredients");

            migrationBuilder.DropColumn(
                name: "source",
                table: "ingredients");

            migrationBuilder.DropColumn(
                name: "source_updated_at",
                table: "ingredients");

            migrationBuilder.DropColumn(
                name: "type",
                table: "ingredients");

            migrationBuilder.Sql("""
                UPDATE ingredients SET
                    is_vegan = coalesce(is_vegan, false),
                    is_vegetarian = coalesce(is_vegetarian, false),
                    is_gluten_free = coalesce(is_gluten_free, false),
                    is_lactose_free = coalesce(is_lactose_free, false);
                """);

            migrationBuilder.AlterColumn<bool>(
                name: "is_vegetarian",
                table: "ingredients",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldNullable: true);

            migrationBuilder.AlterColumn<bool>(
                name: "is_vegan",
                table: "ingredients",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldNullable: true);

            migrationBuilder.AlterColumn<bool>(
                name: "is_lactose_free",
                table: "ingredients",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldNullable: true);

            migrationBuilder.AlterColumn<bool>(
                name: "is_gluten_free",
                table: "ingredients",
                type: "boolean",
                nullable: false,
                defaultValue: false,
                oldClrType: typeof(bool),
                oldType: "boolean",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "barcode",
                table: "ingredients",
                type: "text",
                nullable: true,
                oldClrType: typeof(string),
                oldType: "character varying(32)",
                oldMaxLength: 32,
                oldNullable: true);
        }
    }
}
