using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnionProcOparetor.Server.Migrations.Exam
{
    /// <inheritdoc />
    public partial class RemoveExamAllowLists : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "AllowedDomains",
                table: "ExamSets");

            migrationBuilder.DropColumn(
                name: "AllowedProcesses",
                table: "ExamSets");

            migrationBuilder.DropColumn(
                name: "AllowedWebPresetIds",
                table: "ExamSets");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "AllowedDomains",
                table: "ExamSets",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "AllowedProcesses",
                table: "ExamSets",
                type: "TEXT",
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "AllowedWebPresetIds",
                table: "ExamSets",
                type: "TEXT",
                nullable: false,
                defaultValue: "");
        }
    }
}
