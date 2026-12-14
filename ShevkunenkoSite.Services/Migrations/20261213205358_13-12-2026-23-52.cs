using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ShevkunenkoSite.Services.Migrations;

/// <inheritdoc />
public partial class _20261213205358_131220262352 : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "PagePathNickName5",
            table: "PageInfo",
            type: "nvarchar(max)",
            nullable: false,
            defaultValue: "");

        migrationBuilder.AddColumn<string>(
            name: "PagePathNickName6",
            table: "PageInfo",
            type: "nvarchar(max)",
            nullable: false,
            defaultValue: "");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "PagePathNickName5",
            table: "PageInfo");

        migrationBuilder.DropColumn(
            name: "PagePathNickName6",
            table: "PageInfo");
    }
}
