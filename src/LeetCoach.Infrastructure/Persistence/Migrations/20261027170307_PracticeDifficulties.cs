using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LeetCoach.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class PracticeDifficulties : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Saved settings predate the choice, so they keep practising every difficulty (Difficulties.All).
            migrationBuilder.AddColumn<int>(
                name: "PracticeDifficulties",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 7);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PracticeDifficulties",
                table: "Settings");
        }
    }
}
