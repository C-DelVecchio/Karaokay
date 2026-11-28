using System;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Karaokay.Migrations.SqlServer
{
    /// <summary>
    /// SQL Server mirror of the PostgreSQL <c>Initial</c> migration
    /// (<c>Karaokay.Infrastructure/Persistence/PostgresMigrations/20261125044454_Initial.cs</c>).
    /// Hand-written rather than scaffolded so the history matches the PostgreSQL timeline step for
    /// step; the model snapshot is generated from the final model.
    /// </summary>
    [DbContext(typeof(Karaokay.Infrastructure.Persistence.KaraokayDbContext))]
    [Migration("20261125044454_Initial")]
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "Rooms",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(4)", maxLength: 4, nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    ClosedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    Status = table.Column<int>(type: "int", nullable: false),
                    CurrentQueueItemId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PlaybackStartedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true),
                    PausedAtPositionMs = table.Column<long>(type: "bigint", nullable: false),
                    GuideVocalVolume = table.Column<double>(type: "float", nullable: false),
                    CountdownRemainingBeats = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Rooms", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Songs",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Source = table.Column<int>(type: "int", nullable: false),
                    Title = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: false),
                    Artist = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
                    DurationMs = table.Column<long>(type: "bigint", nullable: false),
                    ThumbnailUrl = table.Column<string>(type: "nvarchar(2048)", maxLength: 2048, nullable: true),
                    VideoId = table.Column<string>(type: "nvarchar(64)", maxLength: 64, nullable: true),
                    Channel = table.Column<string>(type: "nvarchar(512)", maxLength: 512, nullable: true),
                    InstrumentalPath = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: true),
                    VocalsPath = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: true),
                    LyricsPath = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: true),
                    CachePath = table.Column<string>(type: "nvarchar(1024)", maxLength: 1024, nullable: true),
                    FileSizeBytes = table.Column<long>(type: "bigint", nullable: true),
                    IsSyntheticDemo = table.Column<bool>(type: "bit", nullable: false),
                    CreatedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastPlayedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Songs", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "QueueItems",
                columns: table => new
                {
                    Id = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    RoomId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SongId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Position = table.Column<int>(type: "int", nullable: false),
                    RequestedByName = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    SessionTokenId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    RequestedAtUtc = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_QueueItems", x => x.Id);
                    table.ForeignKey(
                        name: "FK_QueueItems_Rooms_RoomId",
                        column: x => x.RoomId,
                        principalTable: "Rooms",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_QueueItems_Songs_SongId",
                        column: x => x.SongId,
                        principalTable: "Songs",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_QueueItems_RoomId_Position",
                table: "QueueItems",
                columns: new[] { "RoomId", "Position" });

            migrationBuilder.CreateIndex(
                name: "IX_QueueItems_SongId",
                table: "QueueItems",
                column: "SongId");

            migrationBuilder.CreateIndex(
                name: "IX_Rooms_Code",
                table: "Rooms",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Rooms_CreatedAtUtc",
                table: "Rooms",
                column: "CreatedAtUtc");

            migrationBuilder.CreateIndex(
                name: "IX_Songs_IsSyntheticDemo",
                table: "Songs",
                column: "IsSyntheticDemo");

            migrationBuilder.CreateIndex(
                name: "IX_Songs_Source",
                table: "Songs",
                column: "Source");

            migrationBuilder.CreateIndex(
                name: "IX_Songs_VideoId",
                table: "Songs",
                column: "VideoId",
                unique: true,
                filter: "[VideoId] IS NOT NULL");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "QueueItems");

            migrationBuilder.DropTable(
                name: "Rooms");

            migrationBuilder.DropTable(
                name: "Songs");
        }
    }
}
