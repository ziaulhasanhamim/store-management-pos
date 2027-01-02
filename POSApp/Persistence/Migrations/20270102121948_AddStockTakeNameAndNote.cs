using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace POSApp.Persistence.Migrations;

/// <inheritdoc />
public partial class _20270102121948_AddStockTakeNameAndNote : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Name",
            table: "StockTakes",
            type: "character varying(160)",
            maxLength: 160,
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "Note",
            table: "StockTakes",
            type: "character varying(2000)",
            maxLength: 2000,
            nullable: false,
            defaultValue: "");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Name",
            table: "StockTakes");

        migrationBuilder.DropColumn(
            name: "Note",
            table: "StockTakes");
    }
}
