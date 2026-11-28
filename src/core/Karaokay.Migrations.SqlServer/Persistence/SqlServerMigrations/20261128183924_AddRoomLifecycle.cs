using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karaokay.Migrations.SqlServer
{
    /// <summary>
    /// SQL Server mirror of the PostgreSQL <c>AddRoomLifecycle</c> migration: only open rooms reserve
    /// their four-letter code, so a closed room's code can be minted again
    /// (docs/ARCHITECTURE.md §7, Slice 6).
    /// </summary>
    [DbContext(typeof(Karaokay.Infrastructure.Persistence.KaraokayDbContext))]
    [Migration("20261128183924_AddRoomLifecycle")]
    public partial class AddRoomLifecycle : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Rooms_Code",
                table: "Rooms");

            migrationBuilder.CreateIndex(
                name: "IX_Rooms_Code",
                table: "Rooms",
                column: "Code",
                unique: true,
                filter: "[ClosedAtUtc] IS NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Rooms_Code",
                table: "Rooms");

            migrationBuilder.CreateIndex(
                name: "IX_Rooms_Code",
                table: "Rooms",
                column: "Code",
                unique: true);
        }
    }
}
