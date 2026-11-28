using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karaokay.Migrations.SqlServer
{
    /// <summary>
    /// SQL Server mirror of the PostgreSQL <c>AddRoomQueueSequence</c> migration: persists the
    /// per-room <c>QueueDelta.Sequence</c> so cold-start rehydration resumes above every sequence a
    /// client already observed (docs/ARCHITECTURE.md §5.2).
    /// </summary>
    [DbContext(typeof(Karaokay.Infrastructure.Persistence.KaraokayDbContext))]
    [Migration("20261125160000_AddRoomQueueSequence")]
    public partial class AddRoomQueueSequence : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<long>(
                name: "QueueSequence",
                table: "Rooms",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "QueueSequence",
                table: "Rooms");
        }
    }
}
