using System.Text;

namespace Pinula.Shared.Constants;

public static class ValidationRules
{
    public const int PasswordMinLength = 6;
    public const int PasswordMaxBytes = 72;
    public const int VerificationCodeResendSeconds = 60;

    public static bool IsPasswordTooLong(string? password) =>
        password is not null && Encoding.UTF8.GetByteCount(password) > PasswordMaxBytes;

    public static bool IsBarcode(string barcode) =>
        barcode.Length is >= 8 and <= 14 && barcode.All(char.IsAsciiDigit);
}
