using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gloria.Data.Migrations
{
    /// <inheritdoc />
    public partial class FlashHeadSituations : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<float>(
                name: "BlindSeconds",
                table: "Encounters",
                type: "REAL",
                nullable: false,
                defaultValue: 0f);

            migrationBuilder.AddColumn<bool>(
                name: "Headshot",
                table: "Encounters",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "OpponentSpeedAtStart",
                table: "Encounters",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "PlayerSpeedAtStart",
                table: "Encounters",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "PreAimHeight",
                table: "Encounters",
                type: "REAL",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "HitGroups",
                columns: table => new
                {
                    DemoId = table.Column<int>(type: "INTEGER", nullable: false),
                    SteamId = table.Column<ulong>(type: "INTEGER", nullable: false),
                    Weapon = table.Column<string>(type: "TEXT", maxLength: 32, nullable: false),
                    Shots = table.Column<int>(type: "INTEGER", nullable: false),
                    Head = table.Column<int>(type: "INTEGER", nullable: false),
                    Body = table.Column<int>(type: "INTEGER", nullable: false),
                    Limbs = table.Column<int>(type: "INTEGER", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_HitGroups", x => new { x.DemoId, x.SteamId, x.Weapon });
                    table.ForeignKey(
                        name: "FK_HitGroups_Demos_DemoId",
                        column: x => x.DemoId,
                        principalTable: "Demos",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_HitGroups_SteamId_DemoId",
                table: "HitGroups",
                columns: new[] { "SteamId", "DemoId" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "HitGroups");

            migrationBuilder.DropColumn(
                name: "BlindSeconds",
                table: "Encounters");

            migrationBuilder.DropColumn(
                name: "Headshot",
                table: "Encounters");

            migrationBuilder.DropColumn(
                name: "OpponentSpeedAtStart",
                table: "Encounters");

            migrationBuilder.DropColumn(
                name: "PlayerSpeedAtStart",
                table: "Encounters");

            migrationBuilder.DropColumn(
                name: "PreAimHeight",
                table: "Encounters");
        }
    }
}
