using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace itoscon.Migrations
{
    /// <inheritdoc />
    public partial class AddContactSearchIndexes : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateIndex(
                name: "IX_Contacts_IsDeleted_FirstName_LastName",
                table: "Contacts",
                columns: new[] { "IsDeleted", "FirstName", "LastName" });

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_IsDeleted_LastName_FirstName",
                table: "Contacts",
                columns: new[] { "IsDeleted", "LastName", "FirstName" });

            migrationBuilder.CreateIndex(
                name: "IX_Contacts_IsDeleted_Salary",
                table: "Contacts",
                columns: new[] { "IsDeleted", "Salary" });
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropIndex(
                name: "IX_Contacts_IsDeleted_FirstName_LastName",
                table: "Contacts");

            migrationBuilder.DropIndex(
                name: "IX_Contacts_IsDeleted_LastName_FirstName",
                table: "Contacts");

            migrationBuilder.DropIndex(
                name: "IX_Contacts_IsDeleted_Salary",
                table: "Contacts");
        }
    }
}
