using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bepthaymao.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddMenuCategoriesAndStaffRbac : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_users_branch_id",
                table: "users");

            migrationBuilder.AddColumn<long>(
                name: "access_version",
                table: "users",
                type: "bigint",
                nullable: false,
                defaultValue: 1L);

            migrationBuilder.AddColumn<string>(
                name: "display_name",
                table: "users",
                type: "character varying(120)",
                maxLength: 120,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<bool>(
                name: "is_active",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: true);

            migrationBuilder.AddColumn<bool>(
                name: "is_primary_manager",
                table: "users",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "staff_owner_id",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "staff_role_id",
                table: "users",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "category_id",
                table: "dishes",
                type: "uuid",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "menu_categories",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    normalized_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    is_addon = table.Column<bool>(type: "boolean", nullable: false),
                    sort_order = table.Column<int>(type: "integer", nullable: false),
                    is_active = table.Column<bool>(type: "boolean", nullable: false),
                    legacy_category = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_menu_categories", x => x.id);
                    table.UniqueConstraint("ak_menu_categories_owner_id_id", x => new { x.owner_id, x.id });
                    table.ForeignKey(
                        name: "fk_menu_categories_owners_owner_id",
                        column: x => x.owner_id,
                        principalTable: "owners",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "staff_access_audits",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    actor_user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    target_id = table.Column<Guid>(type: "uuid", nullable: false),
                    action = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    before = table.Column<string>(type: "jsonb", nullable: false),
                    after = table.Column<string>(type: "jsonb", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_access_audits", x => x.id);
                });

            migrationBuilder.CreateTable(
                name: "staff_branch_assignments",
                columns: table => new
                {
                    user_id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_branch_assignments", x => new { x.user_id, x.branch_id });
                    table.ForeignKey(
                        name: "fk_staff_branch_assignments_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "fk_staff_branch_assignments_users_user_id",
                        column: x => x.user_id,
                        principalTable: "users",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "staff_roles",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    owner_id = table.Column<Guid>(type: "uuid", nullable: false),
                    name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    normalized_name = table.Column<string>(type: "character varying(120)", maxLength: 120, nullable: false),
                    default_kind = table.Column<string>(type: "character varying(20)", maxLength: 20, nullable: true),
                    permissions = table.Column<string[]>(type: "text[]", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_staff_roles", x => x.id);
                    table.ForeignKey(
                        name: "fk_staff_roles_owners_owner_id",
                        column: x => x.owner_id,
                        principalTable: "owners",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.InsertData(
                table: "roles",
                columns: new[] { "id", "concurrency_stamp", "name", "normalized_name" },
                values: new object[] { new Guid("00000000-0000-0000-0000-000000000004"), "seed-staff-v1", "BranchStaff", "BRANCHSTAFF" });

            migrationBuilder.CreateIndex(
                name: "ix_users_branch_id",
                table: "users",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_users_branch_id_is_primary_manager",
                table: "users",
                columns: new[] { "branch_id", "is_primary_manager" },
                unique: true,
                filter: "is_primary_manager = true");

            migrationBuilder.CreateIndex(
                name: "ix_users_staff_owner_id",
                table: "users",
                column: "staff_owner_id");

            migrationBuilder.CreateIndex(
                name: "ix_users_staff_role_id",
                table: "users",
                column: "staff_role_id");

            migrationBuilder.CreateIndex(
                name: "ix_dishes_owner_id_category_id",
                table: "dishes",
                columns: new[] { "owner_id", "category_id" });

            migrationBuilder.CreateIndex(
                name: "ix_menu_categories_owner_id_is_addon",
                table: "menu_categories",
                columns: new[] { "owner_id", "is_addon" },
                unique: true,
                filter: "is_addon = true");

            migrationBuilder.CreateIndex(
                name: "ix_menu_categories_owner_id_legacy_category",
                table: "menu_categories",
                columns: new[] { "owner_id", "legacy_category" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_menu_categories_owner_id_normalized_name",
                table: "menu_categories",
                columns: new[] { "owner_id", "normalized_name" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_staff_access_audits_owner_id_created_at",
                table: "staff_access_audits",
                columns: new[] { "owner_id", "created_at" });

            migrationBuilder.CreateIndex(
                name: "ix_staff_branch_assignments_branch_id",
                table: "staff_branch_assignments",
                column: "branch_id");

            migrationBuilder.CreateIndex(
                name: "ix_staff_roles_owner_id_default_kind",
                table: "staff_roles",
                columns: new[] { "owner_id", "default_kind" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "ix_staff_roles_owner_id_normalized_name",
                table: "staff_roles",
                columns: new[] { "owner_id", "normalized_name" },
                unique: true);

            migrationBuilder.AddForeignKey(
                name: "fk_dishes_menu_categories_owner_id_category_id",
                table: "dishes",
                columns: new[] { "owner_id", "category_id" },
                principalTable: "menu_categories",
                principalColumns: new[] { "owner_id", "id" },
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_users_owners_staff_owner_id",
                table: "users",
                column: "staff_owner_id",
                principalTable: "owners",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "fk_users_staff_roles_staff_role_id",
                table: "users",
                column: "staff_role_id",
                principalTable: "staff_roles",
                principalColumn: "id",
                onDelete: ReferentialAction.Restrict);

            // Backfill dữ liệu cũ: không xoá hay reset gì, chỉ thêm bản ghi và gán khoá mới.
            migrationBuilder.Sql("""
                INSERT INTO menu_categories (id, owner_id, name, normalized_name, is_addon, sort_order, is_active, legacy_category)
                SELECT gen_random_uuid(), o.id, c.name, upper(c.name), c.is_addon, c.sort_order, true, c.legacy
                FROM owners o
                CROSS JOIN (VALUES
                    ('Xôi mặn', false, 0, 'XoiMan'),
                    ('Xôi ngọt', false, 1, 'XoiNgot'),
                    ('Chay', false, 2, 'Chay'),
                    ('Đồ ăn kèm', true, 3, NULL)) AS c(name, is_addon, sort_order, legacy)
                ON CONFLICT DO NOTHING;

                UPDATE dishes d SET category_id = c.id
                FROM menu_categories c
                WHERE c.owner_id = d.owner_id AND c.legacy_category = d.category AND d.category_id IS NULL;

                INSERT INTO staff_roles (id, owner_id, name, normalized_name, default_kind, permissions)
                SELECT gen_random_uuid(), o.id, r.name, upper(r.name), r.kind, r.permissions
                FROM owners o
                CROSS JOIN (VALUES
                    ('Quản lý', 'manager', ARRAY['branches.read','branches.update','orders.cancel','orders.process','orders.read','reports.read','stock.read','stock.update','telegram.self']),
                    ('Nhân viên', 'employee', ARRAY['orders.process','orders.read','stock.read','stock.update','telegram.self'])) AS r(name, kind, permissions)
                ON CONFLICT DO NOTHING;

                UPDATE users SET display_name = user_name WHERE display_name = '' AND user_name IS NOT NULL;

                UPDATE users u SET staff_owner_id = b.owner_id, is_primary_manager = true,
                    staff_role_id = (SELECT r.id FROM staff_roles r WHERE r.owner_id = b.owner_id AND r.default_kind = 'manager')
                FROM branches b, user_roles ur
                WHERE u.branch_id = b.id AND ur.user_id = u.id AND ur.role_id = '00000000-0000-0000-0000-000000000002';

                INSERT INTO staff_branch_assignments (user_id, branch_id)
                SELECT u.id, u.branch_id FROM users u WHERE u.staff_owner_id IS NOT NULL AND u.branch_id IS NOT NULL
                ON CONFLICT DO NOTHING;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "fk_dishes_menu_categories_owner_id_category_id",
                table: "dishes");

            migrationBuilder.DropForeignKey(
                name: "fk_users_owners_staff_owner_id",
                table: "users");

            migrationBuilder.DropForeignKey(
                name: "fk_users_staff_roles_staff_role_id",
                table: "users");

            migrationBuilder.DropTable(
                name: "menu_categories");

            migrationBuilder.DropTable(
                name: "staff_access_audits");

            migrationBuilder.DropTable(
                name: "staff_branch_assignments");

            migrationBuilder.DropTable(
                name: "staff_roles");

            migrationBuilder.DropIndex(
                name: "ix_users_branch_id",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_users_branch_id_is_primary_manager",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_users_staff_owner_id",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_users_staff_role_id",
                table: "users");

            migrationBuilder.DropIndex(
                name: "ix_dishes_owner_id_category_id",
                table: "dishes");

            migrationBuilder.DeleteData(
                table: "roles",
                keyColumn: "id",
                keyValue: new Guid("00000000-0000-0000-0000-000000000004"));

            migrationBuilder.DropColumn(
                name: "access_version",
                table: "users");

            migrationBuilder.DropColumn(
                name: "display_name",
                table: "users");

            migrationBuilder.DropColumn(
                name: "is_active",
                table: "users");

            migrationBuilder.DropColumn(
                name: "is_primary_manager",
                table: "users");

            migrationBuilder.DropColumn(
                name: "staff_owner_id",
                table: "users");

            migrationBuilder.DropColumn(
                name: "staff_role_id",
                table: "users");

            migrationBuilder.DropColumn(
                name: "category_id",
                table: "dishes");

            migrationBuilder.CreateIndex(
                name: "ix_users_branch_id",
                table: "users",
                column: "branch_id",
                unique: true);
        }
    }
}
