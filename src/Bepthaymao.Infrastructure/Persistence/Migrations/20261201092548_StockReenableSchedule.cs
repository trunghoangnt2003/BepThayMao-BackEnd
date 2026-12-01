using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Bepthaymao.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class StockReenableSchedule : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "reenable_at",
                table: "branch_dishes",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.CreateIndex(
                name: "ix_branch_dishes_reenable_at",
                table: "branch_dishes",
                column: "reenable_at",
                filter: "reenable_at IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "ix_branch_dishes_reenable_at",
                table: "branch_dishes");

            migrationBuilder.DropColumn(
                name: "reenable_at",
                table: "branch_dishes");
        }
    }
}
