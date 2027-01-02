using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Triagent.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddJobQueueReplay : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<Guid>(
                name: "execution_id",
                table: "job_queue",
                type: "uuid",
                nullable: true);

            migrationBuilder.AddColumn<DateTimeOffset>(
                name: "last_replay_at",
                table: "job_queue",
                type: "timestamp with time zone",
                nullable: true);

            migrationBuilder.AddColumn<int>(
                name: "max_replays",
                table: "job_queue",
                type: "integer",
                nullable: false,
                defaultValue: 3);

            migrationBuilder.AddColumn<int>(
                name: "replay_count",
                table: "job_queue",
                type: "integer",
                nullable: false,
                defaultValue: 0);

            migrationBuilder.CreateIndex(
                name: "i_x_job_queue_execution_id",
                table: "job_queue",
                column: "execution_id");

            migrationBuilder.CreateIndex(
                name: "i_x_job_queue_tenant_id_status_created_at",
                table: "job_queue",
                columns: new[] { "tenant_id", "status", "created_at" },
                descending: new[] { false, false, true });

            migrationBuilder.AddCheckConstraint(
                name: "ck_job_queue_max_replays",
                table: "job_queue",
                sql: "max_replays BETWEEN 1 AND 20");

            migrationBuilder.AddCheckConstraint(
                name: "ck_job_queue_replay_count",
                table: "job_queue",
                sql: "replay_count >= 0 AND replay_count <= max_replays");

            migrationBuilder.AddForeignKey(
                name: "f_k_job_queue_executions_execution_id",
                table: "job_queue",
                column: "execution_id",
                principalTable: "executions",
                principalColumn: "id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "f_k_job_queue_executions_execution_id",
                table: "job_queue");

            migrationBuilder.DropIndex(
                name: "i_x_job_queue_execution_id",
                table: "job_queue");

            migrationBuilder.DropIndex(
                name: "i_x_job_queue_tenant_id_status_created_at",
                table: "job_queue");

            migrationBuilder.DropCheckConstraint(
                name: "ck_job_queue_max_replays",
                table: "job_queue");

            migrationBuilder.DropCheckConstraint(
                name: "ck_job_queue_replay_count",
                table: "job_queue");

            migrationBuilder.DropColumn(
                name: "execution_id",
                table: "job_queue");

            migrationBuilder.DropColumn(
                name: "last_replay_at",
                table: "job_queue");

            migrationBuilder.DropColumn(
                name: "max_replays",
                table: "job_queue");

            migrationBuilder.DropColumn(
                name: "replay_count",
                table: "job_queue");
        }
    }
}
