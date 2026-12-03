using itoscon.Models;
using itoscon.Services;
using itoscon.Tests.Infrastructure;
using Microsoft.EntityFrameworkCore;

namespace itoscon.Tests.Services;

// (4.3) ล็อกบัญชีต่อบัญชี: ผิด 5 ครั้ง → ล็อก 15 นาที
[Collection(DatabaseCollection.Name)]
public class AccountServiceTests(SqlServerFixture sql) : IAsyncLifetime
{
    private string _cs = "";
    private Contact _user = null!;
    private readonly FakeTime _clock = new(new DateTimeOffset(2026, 12, 2, 9, 0, 0, TimeSpan.Zero));

    public async Task InitializeAsync()
    {
        _cs = await sql.CreateDatabaseAsync();
        await using var db = SqlServerFixture.CreateContext(_cs);
        _user = TestData.Person("Login");
        db.Contacts.Add(_user);
        await db.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    private async Task<LoginResult> LoginAsync(string password)
    {
        await using var db = SqlServerFixture.CreateContext(_cs);
        return await new AccountService(db, _clock).CheckPasswordAsync(_user.Email, password);
    }

    private async Task<Contact> ReloadAsync()
    {
        await using var db = SqlServerFixture.CreateContext(_cs);
        return await db.Contacts.AsNoTracking().SingleAsync(c => c.Id == _user.Id);
    }

    [Fact]
    public async Task CorrectPassword_Succeeds()
    {
        Assert.Equal(LoginStatus.Success, (await LoginAsync(TestData.Password)).Status);
    }

    [Fact]
    public async Task UnknownEmail_IsInvalid_NotLocked()
    {
        await using var db = SqlServerFixture.CreateContext(_cs);
        var result = await new AccountService(db, _clock).CheckPasswordAsync("nobody@test.local", "x");
        Assert.Equal(LoginStatus.Invalid, result.Status);
    }

    [Fact]
    public async Task FourFailures_ThenSuccess_ResetsCounter()
    {
        for (var i = 0; i < 4; i++)
            Assert.Equal(LoginStatus.Invalid, (await LoginAsync("wrong")).Status);
        Assert.Equal(4, (await ReloadAsync()).AccessFailedCount);

        Assert.Equal(LoginStatus.Success, (await LoginAsync(TestData.Password)).Status);
        Assert.Equal(0, (await ReloadAsync()).AccessFailedCount);
    }

    [Fact]
    public async Task FifthFailure_LocksFor15Minutes_EvenForCorrectPassword()
    {
        for (var i = 0; i < 4; i++) await LoginAsync("wrong");

        var fifth = await LoginAsync("wrong");
        Assert.Equal(LoginStatus.LockedOut, fifth.Status);
        Assert.Equal(_clock.Now.UtcDateTime.AddMinutes(15), fifth.LockedUntilUtc);

        // ระหว่างล็อก รหัสถูกก็เข้าไม่ได้
        _clock.Advance(TimeSpan.FromMinutes(14));
        Assert.Equal(LoginStatus.LockedOut, (await LoginAsync(TestData.Password)).Status);

        // พ้น 15 นาที เข้าได้ และตัวนับ/เวลาล็อกถูกล้าง
        _clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal(LoginStatus.Success, (await LoginAsync(TestData.Password)).Status);
        var saved = await ReloadAsync();
        Assert.Equal(0, saved.AccessFailedCount);
        Assert.Null(saved.LockoutEnd);
    }

    [Fact]
    public async Task ConcurrentFailures_AreAllCounted()
    {
        // 5 request พร้อมกัน: UPDATE ... SET AccessFailedCount = AccessFailedCount + 1 ฝั่ง SQL ไม่นับตกหล่น
        await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => LoginAsync("wrong")));

        var saved = await ReloadAsync();
        Assert.NotNull(saved.LockoutEnd);
    }

    [Fact]
    public async Task ChangePassword_RequiresCurrentPassword()
    {
        await using (var db = SqlServerFixture.CreateContext(_cs))
        {
            var service = new AccountService(db, _clock);
            Assert.Equal(ChangePasswordStatus.WrongCurrentPassword,
                (await service.ChangePasswordAsync(_user.Id, "wrong", "NewPass1!")).Status);
            Assert.Equal(ChangePasswordStatus.Success,
                (await service.ChangePasswordAsync(_user.Id, TestData.Password, "NewPass1!")).Status);
        }

        Assert.Equal(LoginStatus.Invalid, (await LoginAsync(TestData.Password)).Status);
        Assert.Equal(LoginStatus.Success, (await LoginAsync("NewPass1!")).Status);
    }

    [Fact]
    public async Task ChangePassword_WrongCurrentFiveTimes_LocksAccount()
    {
        await using var db = SqlServerFixture.CreateContext(_cs);
        var service = new AccountService(db, _clock);
        ChangePasswordResult last = null!;
        for (var i = 0; i < 5; i++)
            last = await service.ChangePasswordAsync(_user.Id, "wrong", "NewPass1!");

        Assert.Equal(ChangePasswordStatus.LockedOut, last.Status);
    }
}
