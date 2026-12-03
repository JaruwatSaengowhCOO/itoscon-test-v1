using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace itoscon.Migrations
{
    /// <inheritdoc />
    public partial class AddContactIsAdmin : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsAdmin",
                table: "Contacts",
                type: "bit",
                nullable: false,
                defaultValue: false);

            // ให้ระบบมี Admin ทันทีหลังอัปเดต: คนแรกที่ถูกสร้าง (ปกติคือบัญชี InitialAdmin) และยังไม่ถูกลบ
            // ตอนเริ่มโปรแกรม DbInitializer จะตั้งบัญชีตาม InitialAdmin:Email เป็น Admin ซ้ำอีกชั้น
            // ห่อด้วย EXEC เพราะถ้าใช้ dotnet ef migrations script (รวมเป็น batch เดียว)
            // SQL Server จะ compile UPDATE ก่อนคอลัมน์ IsAdmin ถูกสร้าง แล้วฟ้อง Invalid column name
            migrationBuilder.Sql("""
                EXEC(N'UPDATE Contacts SET IsAdmin = 1
                       WHERE Id = (SELECT MIN(Id) FROM Contacts WHERE IsDeleted = 0)');
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "IsAdmin",
                table: "Contacts");
        }
    }
}
