using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Services;

// แปลง error จาก SQL Server ให้อ่านง่ายในโค้ด
public static class DbErrors
{
    // 2601 = ชน unique index, 2627 = ชน unique constraint / primary key
    public static bool IsUniqueViolation(DbUpdateException ex) =>
        ex.InnerException is SqlException { Number: 2601 or 2627 };

    // ชื่อ index ที่ชนอยู่ในข้อความ error เช่น "... unique index 'IX_Contacts_Email' ..."
    public static bool IsUniqueViolation(DbUpdateException ex, string indexName) =>
        IsUniqueViolation(ex) && ex.InnerException!.Message.Contains(indexName, StringComparison.OrdinalIgnoreCase);
}
