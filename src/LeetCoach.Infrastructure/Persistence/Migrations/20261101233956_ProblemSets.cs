using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace LeetCoach.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class ProblemSets : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ProblemSets",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    Slug = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    Name = table.Column<string>(type: "TEXT", maxLength: 60, nullable: false),
                    Description = table.Column<string>(type: "TEXT", nullable: false),
                    Order = table.Column<int>(type: "INTEGER", nullable: false),
                    IsActive = table.Column<bool>(type: "INTEGER", nullable: false),
                    Verification = table.Column<string>(type: "TEXT", nullable: false),
                    ProblemsPerDay = table.Column<int>(type: "INTEGER", nullable: false),
                    NewPatternsPerDay = table.Column<int>(type: "INTEGER", nullable: false),
                    PracticeDifficulties = table.Column<int>(type: "INTEGER", nullable: false),
                    EasyMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    MediumMinutes = table.Column<int>(type: "INTEGER", nullable: false),
                    HardMinutes = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ProblemSets", x => x.Id);
                });

            // Everything in v1 becomes the Algorithms Problem Set (spec §12.1), keeping the planning settings the user chose,
            // which move from Settings to it. Its id is ProblemSet.AlgorithmsId, the default of Patterns.ProblemSetId.
            migrationBuilder.Sql("""
                INSERT INTO "ProblemSets" ("Id", "Slug", "Name", "Description", "Order", "IsActive", "Verification",
                    "ProblemsPerDay", "NewPatternsPerDay", "PracticeDifficulties", "EasyMinutes", "MediumMinutes", "HardMinutes")
                VALUES (1, 'algorithms', 'Algorithms', 'Data structures and algorithms: recognising which technique solves an unseen problem.',
                    1, 1, 'Algorithmic',
                    COALESCE((SELECT "ProblemsPerDay" FROM "Settings" ORDER BY "Id" LIMIT 1), 3),
                    COALESCE((SELECT "NewPatternsPerDay" FROM "Settings" ORDER BY "Id" LIMIT 1), 1),
                    COALESCE((SELECT "PracticeDifficulties" FROM "Settings" ORDER BY "Id" LIMIT 1), 7),
                    15, 25, 40);
                """);

            migrationBuilder.CreateIndex(
                name: "IX_ProblemSets_Slug",
                table: "ProblemSets",
                column: "Slug",
                unique: true);

            migrationBuilder.AddColumn<int>(
                name: "ProblemSetId",
                table: "Patterns",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.CreateIndex(
                name: "IX_Patterns_ProblemSetId",
                table: "Patterns",
                column: "ProblemSetId");

            migrationBuilder.AddForeignKey(
                name: "FK_Patterns_ProblemSets_ProblemSetId",
                table: "Patterns",
                column: "ProblemSetId",
                principalTable: "ProblemSets",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddColumn<int>(
                name: "AnswerRules",
                table: "Problems",
                type: "INTEGER",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.AddColumn<string>(
                name: "PlainSolution",
                table: "Problems",
                type: "TEXT",
                nullable: true);

            // Dropped only now that their values are in the Algorithms row.
            migrationBuilder.DropColumn(
                name: "NewPatternsPerDay",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "PracticeDifficulties",
                table: "Settings");

            migrationBuilder.DropColumn(
                name: "ProblemsPerDay",
                table: "Settings");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // SQLite rebuilds Patterns (to drop its foreign key) only at the end of the migration, after ProblemSets is
            // dropped, so the drop would break that key. The rebuild switches enforcement back on when it finishes.
            migrationBuilder.Sql("PRAGMA foreign_keys = 0;", suppressTransaction: true);

            migrationBuilder.AddColumn<int>(
                name: "NewPatternsPerDay",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 1);

            migrationBuilder.AddColumn<int>(
                name: "PracticeDifficulties",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 7);

            migrationBuilder.AddColumn<int>(
                name: "ProblemsPerDay",
                table: "Settings",
                type: "INTEGER",
                nullable: false,
                defaultValue: 3);

            // Settings get back the Algorithms Problem Set's planning settings.
            migrationBuilder.Sql("""
                UPDATE "Settings" SET
                    "ProblemsPerDay" = COALESCE((SELECT "ProblemsPerDay" FROM "ProblemSets" WHERE "Id" = 1), 3),
                    "NewPatternsPerDay" = COALESCE((SELECT "NewPatternsPerDay" FROM "ProblemSets" WHERE "Id" = 1), 1),
                    "PracticeDifficulties" = COALESCE((SELECT "PracticeDifficulties" FROM "ProblemSets" WHERE "Id" = 1), 7);
                """);

            migrationBuilder.DropForeignKey(
                name: "FK_Patterns_ProblemSets_ProblemSetId",
                table: "Patterns");

            migrationBuilder.DropIndex(
                name: "IX_Patterns_ProblemSetId",
                table: "Patterns");

            migrationBuilder.DropColumn(
                name: "ProblemSetId",
                table: "Patterns");

            migrationBuilder.DropColumn(
                name: "AnswerRules",
                table: "Problems");

            migrationBuilder.DropColumn(
                name: "PlainSolution",
                table: "Problems");

            migrationBuilder.DropTable(
                name: "ProblemSets");

            migrationBuilder.Sql("PRAGMA foreign_keys = 1;", suppressTransaction: true);
        }
    }
}
