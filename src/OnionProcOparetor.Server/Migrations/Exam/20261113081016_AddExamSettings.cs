using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnionProcOparetor.Server.Migrations.Exam
{
    /// <inheritdoc />
    public partial class AddExamSettings : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ExamSettings",
                columns: table => new
                {
                    Id = table.Column<int>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    ForbiddenProcessesJson = table.Column<string>(type: "TEXT", nullable: false),
                    UpdatedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExamSettings", x => x.Id);
                });

            migrationBuilder.InsertData(
                table: "ExamSettings",
                columns: new[] { "Id", "ForbiddenProcessesJson", "UpdatedAt" },
                values: new object[] { 1, "[\"chrome\",\"msedge\",\"firefox\",\"opera\",\"opera_gx\",\"brave\",\"line\",\"linelauncher\",\"discord\",\"messenger\",\"telegram\",\"anydesk\",\"teamviewer\",\"teamviewer_service\",\"tv_w32\",\"tv_x64\",\"rustdesk\",\"remoting_host\",\"remote_assistance_host\",\"chromoting\"]", new DateTime(2026, 11, 13, 0, 0, 0, 0, DateTimeKind.Utc) });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ExamSettings");
        }
    }
}
