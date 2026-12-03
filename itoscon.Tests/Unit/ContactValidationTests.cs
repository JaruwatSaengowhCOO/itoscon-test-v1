using System.ComponentModel.DataAnnotations;
using itoscon.Models;

namespace itoscon.Tests.Unit;

// (4.4) กฎ validation ของ Contact (DataAnnotations ชุดเดียวกับที่ฟอร์มและการนำเข้า CSV ใช้)
// ตรวจที่ "ชื่อช่อง" ที่ผิด ไม่ตรวจข้อความ (ข้อความขึ้นกับภาษาที่เลือก)
public class ContactValidationTests
{
    private static Contact Valid() => new()
    {
        FirstName = "สมชาย",
        LastName = "ใจดี",
        Phone = "0812345678",
        Email = "somchai@example.com",
        Password = "secret1",
        Salary = 30000m
    };

    private static List<string> InvalidMembers(Contact contact)
    {
        var results = new List<ValidationResult>();
        Validator.TryValidateObject(contact, new ValidationContext(contact), results, validateAllProperties: true);
        return results.SelectMany(r => r.MemberNames).Distinct().ToList(); // ช่องเดียวอาจผิดหลายกฎ
    }

    [Fact]
    public void ValidContact_HasNoErrors()
    {
        Assert.Empty(InvalidMembers(Valid()));
    }

    [Theory]
    [InlineData(nameof(Contact.FirstName))]
    [InlineData(nameof(Contact.LastName))]
    [InlineData(nameof(Contact.Phone))]
    [InlineData(nameof(Contact.Email))]
    [InlineData(nameof(Contact.Password))]
    public void RequiredField_Empty_IsInvalid(string field)
    {
        var contact = Valid();
        typeof(Contact).GetProperty(field)!.SetValue(contact, "");

        Assert.Equal(new[] { field }, InvalidMembers(contact));
    }

    [Fact]
    public void FirstName_Over100Chars_IsInvalid()
    {
        var contact = Valid();
        contact.FirstName = new string('ก', 101);

        Assert.Contains(nameof(Contact.FirstName), InvalidMembers(contact));
    }

    [Theory]
    [InlineData("0812345678", true)]   // มือถือ 10 หลัก
    [InlineData("021234567", true)]    // บ้าน 9 หลัก
    [InlineData("812345678", false)]   // ไม่ขึ้นต้นด้วย 0
    [InlineData("08123", false)]       // สั้นเกิน
    [InlineData("081234567890", false)] // ยาวเกิน
    [InlineData("08-1234-5678", false)] // มีขีด
    [InlineData("08123456ab", false)]   // มีตัวอักษร
    public void Phone_Format(string phone, bool valid)
    {
        var contact = Valid();
        contact.Phone = phone;

        Assert.Equal(valid, !InvalidMembers(contact).Contains(nameof(Contact.Phone)));
    }

    [Theory]
    [InlineData("a@b.co", true)]
    [InlineData("no-at-sign", false)]
    [InlineData("two@@example.com", false)]
    public void Email_Format(string email, bool valid)
    {
        var contact = Valid();
        contact.Email = email;

        Assert.Equal(valid, !InvalidMembers(contact).Contains(nameof(Contact.Email)));
    }

    [Theory]
    [InlineData("12345", false)]  // สั้นกว่า 6
    [InlineData("123456", true)]
    public void Password_MinimumLength(string password, bool valid)
    {
        var contact = Valid();
        contact.Password = password;

        Assert.Equal(valid, !InvalidMembers(contact).Contains(nameof(Contact.Password)));
    }

    [Theory]
    [InlineData(null, true)]            // ไม่บังคับใส่
    [InlineData(0d, true)]
    [InlineData(1_000_000_000d, true)]
    [InlineData(-1d, false)]
    [InlineData(1_000_000_001d, false)]
    public void Salary_Range(double? salary, bool valid)
    {
        var contact = Valid();
        contact.Salary = salary is null ? null : (decimal)salary.Value;

        Assert.Equal(valid, !InvalidMembers(contact).Contains(nameof(Contact.Salary)));
    }
}
