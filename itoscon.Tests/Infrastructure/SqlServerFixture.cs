using itoscon.Data;
using itoscon.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Testcontainers.MsSql;

namespace itoscon.Tests.Infrastructure;

// SQL Server จริง 1 ตัวต่อการรัน test ทั้งหมด (เปิด container ครั้งเดียว ~10–30 วินาที)
// แต่ละ test class ได้ฐานข้อมูลใหม่ของตัวเอง (CreateDatabaseAsync) → ไม่เห็นข้อมูลของกันและกัน
public sealed class SqlServerFixture : IAsyncLifetime
{
    private readonly MsSqlContainer _container = new MsSqlBuilder()
        .WithImage("mcr.microsoft.com/mssql/server:2022-latest")
        .Build();

    public Task InitializeAsync() => _container.StartAsync();

    public async Task DisposeAsync() => await _container.DisposeAsync();

    public string ConnectionString(string database) =>
        new SqlConnectionStringBuilder(_container.GetConnectionString())
        {
            InitialCatalog = database,
            TrustServerCertificate = true,
            MultipleActiveResultSets = true
        }.ConnectionString;

    // สร้างฐานข้อมูลใหม่ด้วย migration จริงทั้งหมด (ทดสอบ migration ไปในตัว)
    public async Task<string> CreateDatabaseAsync()
    {
        var connectionString = ConnectionString("itoscon_test_" + Guid.NewGuid().ToString("N")[..12]);
        await using var db = CreateContext(connectionString);
        await db.Database.MigrateAsync();
        return connectionString;
    }

    public static AppDbContext CreateContext(string connectionString, ICurrentUser? currentUser = null) =>
        new(new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlServer(connectionString, sql => sql.EnableRetryOnFailure())
            .Options, currentUser);
}

// test class ที่ใช้ฐานข้อมูลทั้งหมดอยู่ใน collection นี้ → ใช้ container ร่วมกัน
[CollectionDefinition(Name)]
public sealed class DatabaseCollection : ICollectionFixture<SqlServerFixture>
{
    public const string Name = "Database";
}
