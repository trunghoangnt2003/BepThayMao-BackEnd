using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bepthaymao.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class SoftDeleteCategoriesRolesAccounts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_staff_roles_owner_id_normalized_name",
                table: "staff_roles");

            migrationBuilder.DropIndex(
                name: "ix_menu_categories_owner_id_normalized_name",
                table: "menu_categories");

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at",
                table: "users",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at",
                table: "staff_roles",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "deleted_at",
                table: "menu_categories",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_staff_roles_owner_id_normalized_name",
                table: "staff_roles",
                columns: new[] { "owner_id", "normalized_name" },
                unique: true,
                filter: "deleted_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_menu_categories_owner_id_normalized_name",
                table: "menu_categories",
                columns: new[] { "owner_id", "normalized_name" },
                unique: true,
                filter: "deleted_at IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_staff_roles_owner_id_normalized_name",
                table: "staff_roles");

            migrationBuilder.DropIndex(
                name: "ix_menu_categories_owner_id_normalized_name",
                table: "menu_categories");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "users");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "staff_roles");

            migrationBuilder.DropColumn(
                name: "deleted_at",
                table: "menu_categories");

            migrationBuilder.CreateIndex(
                name: "ix_staff_roles_owner_id_normalized_name",
                table: "staff_roles",
                columns: new[] { "owner_id", "normalized_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_menu_categories_owner_id_normalized_name",
                table: "menu_categories",
                columns: new[] { "owner_id", "normalized_name" },
                unique: true);
        }
    }
}
