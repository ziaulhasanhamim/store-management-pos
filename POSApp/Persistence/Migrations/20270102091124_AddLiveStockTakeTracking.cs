using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace POSApp.Persistence.Migrations;

/// <inheritdoc />
public partial class _20270102091124_AddLiveStockTakeTracking : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<decimal>(
            name: "BaselineCountedQuantity",
            table: "StockTakeItems",
            type: "numeric(18,3)",
            precision: 18,
            scale: 3,
            nullable: true);

        migrationBuilder.AddColumn<decimal>(
            name: "BaselineExpectedQuantity",
            table: "StockTakeItems",
            type: "numeric(18,3)",
            precision: 18,
            scale: 3,
            nullable: true);

        migrationBuilder.AddColumn<DateTimeOffset>(
            name: "CountedAt",
            table: "StockTakeItems",
            type: "timestamp with time zone",
            nullable: true);

        migrationBuilder.AddColumn<int>(
            name: "CountedByUserId",
            table: "StockTakeItems",
            type: "integer",
            nullable: true);

        migrationBuilder.AddColumn<bool>(
            name: "NeedsRecount",
            table: "StockTakeItems",
            type: "boolean",
            nullable: false,
            defaultValue: false);

        migrationBuilder.AddColumn<decimal>(
            name: "PostCountMovementDelta",
            table: "StockTakeItems",
            type: "numeric(18,3)",
            precision: 18,
            scale: 3,
            nullable: false,
            defaultValue: 0m);

        migrationBuilder.AddColumn<string>(
            name: "RecountReason",
            table: "StockTakeItems",
            type: "character varying(500)",
            maxLength: 500,
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "BaselineCountedQuantity",
            table: "StockTakeItems");

        migrationBuilder.DropColumn(
            name: "BaselineExpectedQuantity",
            table: "StockTakeItems");

        migrationBuilder.DropColumn(
            name: "CountedAt",
            table: "StockTakeItems");

        migrationBuilder.DropColumn(
            name: "CountedByUserId",
            table: "StockTakeItems");

        migrationBuilder.DropColumn(
            name: "NeedsRecount",
            table: "StockTakeItems");

        migrationBuilder.DropColumn(
            name: "PostCountMovementDelta",
            table: "StockTakeItems");

        migrationBuilder.DropColumn(
            name: "RecountReason",
            table: "StockTakeItems");
    }
}
