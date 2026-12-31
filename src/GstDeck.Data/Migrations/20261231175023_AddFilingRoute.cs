using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace GstDeck.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddFilingRoute : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // Clients from before this version use the GST portal until someone changes it.
            migrationBuilder.AddColumn<string>(
                name: "FilingRoute",
                table: "Clients",
                type: "TEXT",
                maxLength: 30,
                nullable: false,
                defaultValue: "GstPortal");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "FilingRoute",
                table: "Clients");
        }
    }
}
