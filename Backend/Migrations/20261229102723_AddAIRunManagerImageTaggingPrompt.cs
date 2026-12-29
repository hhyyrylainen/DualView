using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Backend.Migrations;

/// <inheritdoc />
public partial class _20261229102723_AddAIRunManagerImageTaggingPrompt : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AIRunManagerImageTaggingPrompt",
            table: "AppSettings",
            type: "TEXT",
            maxLength: 10000,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AIRunManagerImageTaggingPrompt",
            table: "AppSettings");
    }
}
