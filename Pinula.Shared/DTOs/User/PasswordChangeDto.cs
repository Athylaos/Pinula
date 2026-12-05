namespace Pinula.Shared.DTOs
{
    public class PasswordChangeDto
    {
        public string Email { get; set; } = string.Empty;
        public string NewPassword { get; set; } = string.Empty;
        public Guid VerificationToken { get; set; }
    }
}
