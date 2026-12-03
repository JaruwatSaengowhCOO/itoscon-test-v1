using itoscon.Models;
using itoscon.Services;
using Microsoft.AspNetCore.Identity;

namespace itoscon.Tests.Infrastructure;

public static class TestData
{
    public const string Password = "Passw0rd!";
    private static readonly PasswordHasher<Contact> Hasher = new();
    private static int _counter;

    // พนักงานที่ผ่าน validation ทุกข้อ (เบอร์/อีเมลไม่ซ้ำกันทุกครั้งที่เรียก)
    public static Contact Person(string firstName = "Test", decimal? salary = null, bool admin = false,
        int? managerId = null, string password = Password)
    {
        var n = Interlocked.Increment(ref _counter);
        var contact = new Contact
        {
            FirstName = firstName,
            LastName = $"Person{n}",
            Phone = $"08{n:00000000}",
            Email = $"{firstName.ToLowerInvariant()}{n}@test.local",
            Salary = salary,
            IsAdmin = admin,
            ManagerId = managerId
        };
        contact.Password = Hasher.HashPassword(contact, password);
        return contact;
    }
}

// ข้อความคืนเป็น key ตรง ๆ → assert ได้แน่นอนไม่ขึ้นกับภาษา
public sealed class KeyText : IStaticText
{
    public string this[string key] => key;
}

// เลื่อนเวลาเองได้ (ทดสอบล็อก 15 นาทีโดยไม่ต้องรอจริง)
public sealed class FakeTime(DateTimeOffset start) : TimeProvider
{
    public DateTimeOffset Now { get; private set; } = start;
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan by) => Now += by;
}

public sealed class FixedUser(string? name) : ICurrentUser
{
    public string? Name => name;
}
