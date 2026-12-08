using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace OnionProcOparetor.Server.Migrations.Exam
{
    /// <inheritdoc />
    public partial class RoundDryRunAndCollectionJob : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<int>(
                name: "CollectionJobId",
                table: "ExamRounds",
                type: "INTEGER",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "LockdownDryRun",
                table: "ExamRounds",
                type: "INTEGER",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "CollectionJobId",
                table: "ExamRounds");

            migrationBuilder.DropColumn(
                name: "LockdownDryRun",
                table: "ExamRounds");
        }
    }
}
