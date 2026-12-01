using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bepthaymao.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ReceiptPrinting : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "branch_receipt_printers",
                columns: table => new
                {
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    mode = table.Column<int>(type: "integer", nullable: false),
                    width = table.Column<int>(type: "integer", nullable: false),
                    copy = table.Column<int>(type: "integer", nullable: false),
                    target = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: true),
                    print_on_payment = table.Column<bool>(type: "boolean", nullable: false),
                    key_hash = table.Column<string>(type: "character varying(64)", maxLength: 64, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_branch_receipt_printers", x => x.branch_id);
                    table.ForeignKey(
                        name: "fk_branch_receipt_printers_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "receipt_print_jobs",
                columns: table => new
                {
                    id = table.Column<Guid>(type: "uuid", nullable: false),
                    branch_id = table.Column<Guid>(type: "uuid", nullable: false),
                    payment_event_id = table.Column<Guid>(type: "uuid", nullable: true),
                    mode = table.Column<int>(type: "integer", nullable: false),
                    target = table.Column<string>(type: "character varying(250)", maxLength: 250, nullable: false),
                    content = table.Column<byte[]>(type: "bytea", nullable: false),
                    created_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: false),
                    claimed_at = table.Column<DateTimeOffset>(type: "timestamp with time zone", nullable: true),
                    sent = table.Column<bool>(type: "boolean", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("pk_receipt_print_jobs", x => x.id);
                    table.ForeignKey(
                        name: "fk_receipt_print_jobs_branches_branch_id",
                        column: x => x.branch_id,
                        principalTable: "branches",
                        principalColumn: "id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "ix_receipt_print_jobs_branch_id_created_at",
                table: "receipt_print_jobs",
                columns: new[] { "branch_id", "created_at" },
                filter: "claimed_at IS NULL");

            migrationBuilder.CreateIndex(
                name: "ix_receipt_print_jobs_payment_event_id",
                table: "receipt_print_jobs",
                column: "payment_event_id",
                unique: true,
                filter: "payment_event_id IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "branch_receipt_printers");

            migrationBuilder.DropTable(
                name: "receipt_print_jobs");
        }
    }
}
