using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace itoscon.Migrations
{
    /// <inheritdoc />
    public partial class AddSalaryHistory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SalaryHistories",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false)
                        .Annotation("SqlServer:Identity", "1, 1"),
                    ContactId = table.Column<int>(type: "int", nullable: false),
                    OldSalary = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    NewSalary = table.Column<decimal>(type: "decimal(18,2)", precision: 18, scale: 2, nullable: true),
                    Source = table.Column<string>(type: "nvarchar(20)", maxLength: 20, nullable: false),
                    Percent = table.Column<decimal>(type: "decimal(9,2)", precision: 9, scale: 2, nullable: true),
                    ChangedBy = table.Column<string>(type: "nvarchar(201)", maxLength: 201, nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()"),
                    UpdatedAt = table.Column<DateTime>(type: "datetime2", nullable: false, defaultValueSql: "SYSUTCDATETIME()")
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SalaryHistories", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SalaryHistories_Contacts_ContactId",
                        column: x => x.ContactId,
                        principalTable: "Contacts",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_SalaryHistories_ContactId_CreatedAt",
                table: "SalaryHistories",
                columns: new[] { "ContactId", "CreatedAt" });

            // เติมยอดตั้งต้นให้คนที่มีเงินเดือนอยู่แล้ว ประวัติจะได้เริ่มจากค่าปัจจุบัน ไม่ใช่ว่างเปล่า
            migrationBuilder.Sql("""
                INSERT INTO SalaryHistories (ContactId, OldSalary, NewSalary, Source)
                SELECT Id, NULL, Salary, 'Initial'
                FROM Contacts
                WHERE Salary IS NOT NULL;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "SalaryHistories");
        }
    }
}
