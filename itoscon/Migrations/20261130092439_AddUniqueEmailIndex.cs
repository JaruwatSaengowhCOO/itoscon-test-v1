using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace itoscon.Migrations
{
    /// <inheritdoc />
    public partial class AddUniqueEmailIndex : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // ถ้ามีอีเมลซ้ำอยู่แล้ว CREATE UNIQUE INDEX จะล้มด้วยข้อความที่อ่านยาก
            // จึงเช็คก่อนแล้วหยุดพร้อมบอกว่าต้องแก้อะไร (migration นี้ไม่ลบหรือแก้ข้อมูลให้เอง)
            migrationBuilder.Sql("""
                IF EXISTS (SELECT 1 FROM Contacts GROUP BY Email HAVING COUNT(*) > 1)
                    THROW 50001, N'Contacts มีอีเมลซ้ำ ให้แก้ข้อมูลก่อน: SELECT Email, COUNT(*) FROM Contacts GROUP BY Email HAVING COUNT(*) > 1', 1;
                """);

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_Email",
                table: "Contacts",
                column: "Email",
                unique: true);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Contacts_Email",
                table: "Contacts");
        }
    }
}
