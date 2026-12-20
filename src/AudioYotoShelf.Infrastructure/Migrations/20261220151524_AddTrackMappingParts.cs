using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace AudioYotoShelf.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class AddTrackMappingParts : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "PartCount",
                table: "TrackMappings",
                type: "integer",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "PartNumber",
                table: "TrackMappings",
                type: "integer",
                nullable: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "PartCount",
                table: "TrackMappings");

            migrationBuilder.DropColumn(
                name: "PartNumber",
                table: "TrackMappings");
        }
    }
}
