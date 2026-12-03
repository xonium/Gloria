using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Gloria.Data.Migrations
{
    /// <inheritdoc />
    public partial class Tracking : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<float>(
                name: "TrackingLag",
                table: "Encounters",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "TrackingOnTarget",
                table: "Encounters",
                type: "REAL",
                nullable: true);

            migrationBuilder.AddColumn<float>(
                name: "TrackingSeconds",
                table: "Encounters",
                type: "REAL",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "TrackingLag",
                table: "Encounters");

            migrationBuilder.DropColumn(
                name: "TrackingOnTarget",
                table: "Encounters");

            migrationBuilder.DropColumn(
                name: "TrackingSeconds",
                table: "Encounters");
        }
    }
}
