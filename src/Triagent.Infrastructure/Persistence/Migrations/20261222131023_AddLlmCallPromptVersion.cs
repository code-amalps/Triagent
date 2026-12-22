using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Triagent.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class AddLlmCallPromptVersion : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "prompt_version",
                table: "llm_calls",
                type: "text",
                nullable: false,
                defaultValue: "");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "prompt_version",
                table: "llm_calls");
        }
    }
}
