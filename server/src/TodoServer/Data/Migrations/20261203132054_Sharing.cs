using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace TodoServer.Data.Migrations
{
    /// <inheritdoc />
    public partial class Sharing : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "ShareKey",
                table: "Items",
                type: "TEXT",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "SharedFolders",
                columns: table => new
                {
                    Pk = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    OwnerUserPk = table.Column<int>(type: "INTEGER", nullable: false),
                    Token = table.Column<string>(type: "TEXT", nullable: false),
                    IsOpen = table.Column<bool>(type: "INTEGER", nullable: false),
                    CreatedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedFolders", x => x.Pk);
                    table.ForeignKey(
                        name: "FK_SharedFolders_Users_OwnerUserPk",
                        column: x => x.OwnerUserPk,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SharedFolderMembers",
                columns: table => new
                {
                    SharedFolderPk = table.Column<int>(type: "INTEGER", nullable: false),
                    UserPk = table.Column<int>(type: "INTEGER", nullable: false),
                    FolderId = table.Column<string>(type: "TEXT", nullable: false),
                    IsOwner = table.Column<bool>(type: "INTEGER", nullable: false),
                    JoinedUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SharedFolderMembers", x => new { x.SharedFolderPk, x.UserPk });
                    table.ForeignKey(
                        name: "FK_SharedFolderMembers_SharedFolders_SharedFolderPk",
                        column: x => x.SharedFolderPk,
                        principalTable: "SharedFolders",
                        principalColumn: "Pk",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SharedFolderMembers_Users_UserPk",
                        column: x => x.UserPk,
                        principalTable: "Users",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Items_ShareKey",
                table: "Items",
                column: "ShareKey");

            migrationBuilder.CreateIndex(
                name: "IX_SharedFolderMembers_UserPk_FolderId",
                table: "SharedFolderMembers",
                columns: new[] { "UserPk", "FolderId" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SharedFolders_OwnerUserPk",
                table: "SharedFolders",
                column: "OwnerUserPk");

            migrationBuilder.CreateIndex(
                name: "IX_SharedFolders_Token",
                table: "SharedFolders",
                column: "Token",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SharedFolderMembers");

            migrationBuilder.DropTable(
                name: "SharedFolders");

            migrationBuilder.DropIndex(
                name: "IX_Items_ShareKey",
                table: "Items");

            migrationBuilder.DropColumn(
                name: "ShareKey",
                table: "Items");
        }
    }
}
