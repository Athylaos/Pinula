namespace Pinula.Shared.DTOs;

public class VerificationCodeResponseDto : GeneralResponse
{
    public Guid? VerificationToken { get; set; }
}
