using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace itoscon.Migrations
{
    /// <inheritdoc />
    public partial class AddSoftDelete : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Contacts_Email",
                table: "Contacts");

            migrationBuilder.AddColumn<DateTime>(
                name: "DeletedAt",
                table: "Contacts",
                type: "datetime2",
                nullable: true);

            migrationBuilder.AddColumn<bool>(
                name: "IsDeleted",
                table: "Contacts",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_Email",
                table: "Contacts",
                column: "Email",
                unique: true,
                filter: "[IsDeleted] = 0");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // ย้อนกลับแล้วคนที่ถูก soft delete จะกลับมาแสดงตามปกติ (ข้อมูลไม่หาย)
            // แต่ถ้ามีคนใหม่ใช้อีเมลเดียวกับคนที่ถูกลบ unique index แบบไม่กรองจะสร้างไม่ได้ จึงหยุดพร้อมบอกวิธีแก้
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM Contacts GROUP BY Email HAVING COUNT(*) > 1)
                    THROW 50002, N'ย้อนกลับไม่ได้: มีอีเมลซ้ำระหว่างคนที่ถูกลบกับคนปัจจุบัน ให้แก้ก่อน: SELECT Email FROM Contacts GROUP BY Email HAVING COUNT(*) > 1', 1;
                """);

            migrationBuilder.DropIndex(
                name: "IX_Contacts_Email",
                table: "Contacts");

            migrationBuilder.DropColumn(
                name: "DeletedAt",
                table: "Contacts");

            migrationBuilder.DropColumn(
                name: "IsDeleted",
                table: "Contacts");

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_Email",
                table: "Contacts",
                column: "Email",
                unique: true);
        }
    }
}
