using System.ComponentModel.DataAnnotations;
using itoscon.Services;

namespace itoscon.Models;

// (4.3) หน้าเปลี่ยนรหัสผ่านของตัวเอง
public class ChangePasswordViewModel
{
    [Display(Name = "field.currentPassword")]
    [LRequired(ErrorMessage = "err.currentPasswordRequired")]
    [DataType(DataType.Password)]
    public string CurrentPassword { get; set; } = string.Empty;

    [Display(Name = "field.newPassword")]
    [LRequired(ErrorMessage = "err.passwordRequired")]
    [LStringLength(100, MinimumLength = 6, ErrorMessage = "err.passwordLength")]
    [DataType(DataType.Password)]
    public string NewPassword { get; set; } = string.Empty;

    [Display(Name = "field.confirmPassword")]
    [LRequired(ErrorMessage = "err.confirmPasswordRequired")]
    [LCompare(nameof(NewPassword), ErrorMessage = "err.confirmPasswordMismatch")]
    [DataType(DataType.Password)]
    public string ConfirmPassword { get; set; } = string.Empty;
}
