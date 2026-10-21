using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LeetCoach.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class DraftReview : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "BruteForceSolution",
                table: "Problems",
                type: "TEXT",
                nullable: true);

            migrationBuilder.AddColumn<DateTime>(
                name: "ReviewedAt",
                table: "Problems",
                type: "TEXT",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "BruteForceSolution",
                table: "Problems");

            migrationBuilder.DropColumn(
                name: "ReviewedAt",
                table: "Problems");
        }
    }
}
