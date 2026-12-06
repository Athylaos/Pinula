using BCrypt.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Pinula.API.Context;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Pinula.Shared.Constants;

namespace Pinula.API.Services
{
    public class UserBackendService : IUserBackendService
    {
        private readonly PinulaDbContext _db;
        private readonly ILogger<UserBackendService> _logger;
        private readonly IEmailService _emailService;
        private readonly IImageProcessingService _imageService;
        private readonly ITokenService _tokenService;

        public UserBackendService(
            PinulaDbContext db,
            ILogger<UserBackendService> logger,
            IEmailService emailService,
            IImageProcessingService imageProcessingService,
            ITokenService tokenService)
        {
            _db = db;
            _logger = logger;
            _emailService = emailService;
            _imageService = imageProcessingService;
            _tokenService = tokenService;
        }

        public async Task<bool> VerifyTokenAsync(Guid userId)
        {
            return await _db.Users.AnyAsync(u => u.Id == userId);
        }

        public async Task<bool> CheckEmailAvailableAsync(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return false;
            var cleanEmail = email.Trim().ToLower();
            return !await _db.Users.AnyAsync(u => u.Email == cleanEmail);
        }

        public async Task<GeneralResponse> RegisterAsync(UserRegistrationDto dto)
        {
            if (PasswordValidationError(dto.Password) is { } passwordError) return PasswordErrorResponse<GeneralResponse>(passwordError);

            try
            {
                var cleanEmail = dto.Email.Trim().ToLower();
                if (await _db.Users.AnyAsync(u => u.Email == cleanEmail))
                {
                    return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Email already in use", ErrorCode = ApiErrors.Auth.EmailAlreadyRegistered };
                }

                var verificationCode = await _db.VerificationCodes.FirstOrDefaultAsync(c =>
                    c.Id == dto.VerificationToken && c.IsUsed && c.ExpiresAt > DateTime.UtcNow && c.Email == cleanEmail && c.Type == VerificationCodeType.Registration);

                if (verificationCode is null) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Wrong verification token", ErrorCode = ApiErrors.Verification.TokenInvalid };

                _db.VerificationCodes.Remove(verificationCode);

                var newUser = new User
                {
                    Id = Guid.NewGuid(),
                    Email = cleanEmail,
                    PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.Password),
                    Name = dto.Name,
                    Surname = dto.Surname,
                    UserCreated = DateTime.UtcNow,
                    Role = Roles.User
                };

                _db.Users.Add(newUser);
                await _db.SaveChangesAsync();

                return new GeneralResponse { Successful = true, StatusCode = 201, Id = newUser.Id, Message = "User registered successfully." };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error registering user {Email}", dto.Email);
                return new GeneralResponse { Successful = false, StatusCode = 500, Message = "Registration failed.", ErrorCode = ApiErrors.Http.Server };
            }
        }

        public async Task<LoginResponse> LoginAsync(UserLoginDto dto)
        {
            try
            {
                var user = await _db.Users.FirstOrDefaultAsync(u => u.Email == dto.Email.Trim().ToLower());

                if (user == null || !BCrypt.Net.BCrypt.Verify(dto.Password, user.PasswordHash))
                {
                    return new LoginResponse { Successful = false, StatusCode = 401, Message = "Invalid credentials.", ErrorCode = ApiErrors.Auth.InvalidCredentials };
                }

                var token = _tokenService.CreateAccessToken(user);

                return new LoginResponse
                {
                    Successful = true,
                    StatusCode = 200,
                    Token = token,
                    UserName = user.Name,
                    UserSurname = user.Surname
                };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error logging in user {Email}", dto.Email);
                return new LoginResponse { Successful = false, StatusCode = 500, Message = "Login failed.", ErrorCode = ApiErrors.Http.Server };
            }
        }

        public async Task<UserDisplayDto?> GetMeAsync(Guid userId, string baseUrl)
        {
            var imageBaseUrl = $"{baseUrl}/images/avatars/";

            var userData = await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new UserDisplayDto
            {
                Id = u.Id,
                Name = u.Name,
                Surname = u.Surname,
                Email = u.Email,
                AvatarUrl = $"{imageBaseUrl}{(string.IsNullOrWhiteSpace(u.AvatarUrl) ? ImageConstants.DefaultAvatar : u.AvatarUrl)}",
                UserCreated = u.UserCreated,
                CanComment = u.CanComment,
                CanCreateRecipes = u.CanCreateRecipes,
                Role = u.Role,
            }).FirstOrDefaultAsync();

            if (userData == null) return null;

            userData.PostedRecipes = await _db.Recipes.AsNoTracking().CountAsync(r => r.UserId == userId);
            userData.PostedComments = await _db.Comments.AsNoTracking().CountAsync(c => c.UserId == userId);

            var ratingsQuery = _db.Recipes.AsNoTracking().Where(r => r.UserId == userId);
            userData.AvgRating = await ratingsQuery.AnyAsync() ? await ratingsQuery.AverageAsync(r => r.Rating) ?? 0 : 0;

            return userData;
        }

        public async Task<UserDisplayDto?> GetUserDisplayAsync(Guid userId, string baseUrl)
        {
            var imageBaseUrl = $"{baseUrl}/images/avatars/";

            return await _db.Users.AsNoTracking().Where(u => u.Id == userId).Select(u => new UserDisplayDto
            {
                Id = u.Id,
                Name = u.Name,
                Surname = u.Surname,
                AvatarUrl = $"{imageBaseUrl}{(string.IsNullOrWhiteSpace(u.AvatarUrl) ? ImageConstants.DefaultAvatar : u.AvatarUrl)}",
                UserCreated = u.UserCreated,
                CanComment = u.CanComment,
                CanCreateRecipes = u.CanCreateRecipes,
                Role = u.Role,
            }).FirstOrDefaultAsync();
        }

        public async Task<GeneralResponse> UpdateUserAsync(Guid userId, UserUpdateDto dto, IFormFile? imageFile)
        {
            try
            {
                var dbUser = await _db.Users.FindAsync(userId);
                if (dbUser == null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "User not found", ErrorCode = ApiErrors.Http.NotFound };

                if (imageFile is { Length: > 0 })
                {
                    var uploadResult = await _imageService.SaveImageAsync(
                        imageFile: imageFile,
                        subfolder: "avatars",
                        targetWidth: 600,
                        targetHeight: 600,
                        resizeType: ImageResizeType.Crop,
                        customFileNameWithoutExt: $"{dbUser.Id}_{Guid.NewGuid()}",
                        oldFileName: dbUser.AvatarUrl,
                        defaultFileName: ImageConstants.DefaultAvatar);

                    if (!uploadResult.Successful)
                        return new GeneralResponse { Successful = false, StatusCode = uploadResult.StatusCode, Message = uploadResult.ErrorMessage!, ErrorCode = ImageErrorCode(uploadResult.StatusCode) };

                    dbUser.AvatarUrl = uploadResult.FileName!;
                }

                if (!string.IsNullOrWhiteSpace(dto.Name)) dbUser.Name = dto.Name.Trim();
                if (!string.IsNullOrWhiteSpace(dto.Surname)) dbUser.Surname = dto.Surname.Trim();

                await _db.SaveChangesAsync();
                return new GeneralResponse { Successful = true, StatusCode = 200, Message = "User updated." };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error updating user {UserId}", userId);
                return new GeneralResponse { Successful = false, StatusCode = 500, Message = "Update failed.", ErrorCode = ApiErrors.Http.Server };
            }
        }

        public async Task<GeneralResponse> ChangePasswordAsync(PasswordChangeDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Email) || string.IsNullOrWhiteSpace(dto.NewPassword)) return RequiredFieldsResponse<GeneralResponse>();
            if (PasswordValidationError(dto.NewPassword) is { } passwordError) return PasswordErrorResponse<GeneralResponse>(passwordError);

            try
            {
                var cleanEmail = dto.Email.Trim().ToLower();
                var code = await _db.VerificationCodes.FirstOrDefaultAsync(c =>
                    c.Id == dto.VerificationToken && c.Email == cleanEmail && c.Type == VerificationCodeType.PasswordReset && c.IsUsed && c.ExpiresAt > DateTime.UtcNow);

                if (code is null) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Invalid or expired token.", ErrorCode = ApiErrors.Verification.TokenInvalid };

                var userDb = await _db.Users.FirstOrDefaultAsync(u => u.Email == cleanEmail);
                if (userDb is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "User not found.", ErrorCode = ApiErrors.Http.NotFound };

                userDb.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);
                userDb.SecurityStamp = Guid.NewGuid();
                _db.VerificationCodes.Remove(code);
                await _db.SaveChangesAsync();

                return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Password changed." };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error changing password for {Email}", dto.Email);
                return new GeneralResponse { Successful = false, StatusCode = 500, Message = "Password change failed.", ErrorCode = ApiErrors.Auth.PasswordResetFailed };
            }
        }

        public async Task<List<AdminUserDisplayDto>> AdminGetAllUsersAsync()
        {
            return await _db.Users.AsNoTracking().Select(u => new AdminUserDisplayDto
            {
                Id = u.Id,
                Email = u.Email,
                Name = u.Name,
                Surname = u.Surname,
                Role = u.Role,
                CanComment = u.CanComment,
                CanCreateRecipes = u.CanCreateRecipes,
                UserCreated = u.UserCreated
            }).ToListAsync();
        }

        public async Task<GeneralResponse> AdminChangePasswordAsync(AdminPasswordChangeDto dto)
        {
            if (PasswordValidationError(dto.NewPassword) is { } passwordError) return PasswordErrorResponse<GeneralResponse>(passwordError);

            try
            {
                var userDb = await _db.Users.FirstOrDefaultAsync(u => u.Id == dto.UserId);
                if (userDb is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Not found", ErrorCode = ApiErrors.Http.NotFound };

                userDb.PasswordHash = BCrypt.Net.BCrypt.HashPassword(dto.NewPassword);
                userDb.SecurityStamp = Guid.NewGuid();
                await _db.SaveChangesAsync();

                return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Password changed." };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error admin changing password for {UserId}", dto.UserId);
                return new GeneralResponse { Successful = false, StatusCode = 500, Message = "Error changing password", ErrorCode = ApiErrors.Http.Server };
            }
        }

        public async Task<ToggleBoolResponse> AdminToggleCommentPermissionAsync(Guid userId)
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
            if (user is null) return new ToggleBoolResponse { Successful = false, StatusCode = 404, Message = "Not found", ErrorCode = ApiErrors.Http.NotFound };

            user.CanComment = !user.CanComment;
            await _db.SaveChangesAsync();
            return new ToggleBoolResponse { Successful = true, StatusCode = 200, State = user.CanComment };
        }

        public async Task<ToggleBoolResponse> AdminToggleRecipePermissionAsync(Guid userId)
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
            if (user is null) return new ToggleBoolResponse { Successful = false, StatusCode = 404, Message = "Not found", ErrorCode = ApiErrors.Http.NotFound };

            user.CanCreateRecipes = !user.CanCreateRecipes;
            await _db.SaveChangesAsync();
            return new ToggleBoolResponse { Successful = true, StatusCode = 200, State = user.CanCreateRecipes };
        }

        public async Task<GeneralResponse> SendVerificationCodeAsync(VerificationCodeRequestDto dto, string lang)
        {
            if (string.IsNullOrWhiteSpace(dto.Email)) return RequiredFieldsResponse<GeneralResponse>();

            try
            {
                var cleanEmail = dto.Email.Trim().ToLower();
                var latestCode = await _db.VerificationCodes.Where(c => c.Email == cleanEmail && c.Type == dto.CodeType)
                    .OrderByDescending(c => c.CreatedAt).FirstOrDefaultAsync();

                var resendAllowedAt = latestCode?.CreatedAt.AddSeconds(ValidationRules.VerificationCodeResendSeconds);
                if (resendAllowedAt > DateTime.UtcNow)
                {
                    var wait = (int)Math.Ceiling((resendAllowedAt.Value - DateTime.UtcNow).TotalSeconds);
                    return new GeneralResponse { Successful = false, StatusCode = 429, Message = "Please wait before requesting a new code.", ErrorCode = ApiErrors.Verification.ResendTooSoon, ErrorArgs = [wait.ToString()] };
                }

                var oldCodes = await _db.VerificationCodes.Where(c => c.Email == cleanEmail && c.Type == dto.CodeType).ToListAsync();
                _db.VerificationCodes.RemoveRange(oldCodes);

                var generatedCode = GenerateVerificationCode();

                var verificationCode = new VerificationCode
                {
                    Email = cleanEmail,
                    Code = HashVerificationCode(generatedCode),
                    Type = dto.CodeType,
                    CreatedAt = DateTime.UtcNow,
                    ExpiresAt = DateTime.UtcNow.AddMinutes(15),
                    IsUsed = false,
                    AttemptCount = 0
                };

                _db.VerificationCodes.Add(verificationCode);
                await _db.SaveChangesAsync();

                try
                {
                    await _emailService.SendVerificationCodeAsync(cleanEmail, generatedCode, dto.CodeType, lang);
                }
                catch
                {
                    _db.VerificationCodes.Remove(verificationCode);
                    await _db.SaveChangesAsync();
                    throw;
                }

                return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Code sent." };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error sending verification code to {Email}", dto.Email);
                return new GeneralResponse { Successful = false, StatusCode = 500, Message = "Failed to send code.", ErrorCode = ApiErrors.Http.Server };
            }
        }

        public async Task<VerificationCodeResponseDto> VerifyCodeAsync(VerificationCodeVerifyDto dto)
        {
            if (string.IsNullOrWhiteSpace(dto.Email) || string.IsNullOrWhiteSpace(dto.Code)) return RequiredFieldsResponse<VerificationCodeResponseDto>();

            try
            {
                var cleanEmail = dto.Email.Trim().ToLower();
                var codeRecord = await _db.VerificationCodes
                    .Where(c => c.Email == cleanEmail && c.Type == dto.CodeType && !c.IsUsed)
                    .OrderByDescending(c => c.CreatedAt).FirstOrDefaultAsync();

                if (codeRecord is null) return new VerificationCodeResponseDto { Successful = false, StatusCode = 400, ErrorCode = ApiErrors.Verification.CodeExpired };

                if (codeRecord.AttemptCount >= MaxVerificationAttempts || codeRecord.ExpiresAt < DateTime.UtcNow)
                {
                    codeRecord.IsUsed = true;
                    await _db.SaveChangesAsync();
                    var errorCode = codeRecord.AttemptCount >= MaxVerificationAttempts ? ApiErrors.Verification.TooManyAttempts : ApiErrors.Verification.CodeExpired;
                    return new VerificationCodeResponseDto { Successful = false, StatusCode = 400, ErrorCode = errorCode };
                }

                if (!VerifyCodeHash(codeRecord.Code, dto.Code))
                {
                    codeRecord.AttemptCount++;
                    await _db.SaveChangesAsync();
                    var remainingAttempts = MaxVerificationAttempts - codeRecord.AttemptCount;
                    return new VerificationCodeResponseDto { Successful = false, StatusCode = 400, ErrorCode = ApiErrors.Verification.CodeWrong, ErrorArgs = [remainingAttempts.ToString()] };
                }

                codeRecord.IsUsed = true;
                await _db.SaveChangesAsync();

                return new VerificationCodeResponseDto { Successful = true, StatusCode = 200, VerificationToken = codeRecord.Id };
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error verifying code for {Email}", dto.Email);
                return new VerificationCodeResponseDto { Successful = false, StatusCode = 500, Message = "Error verifying code.", ErrorCode = ApiErrors.Http.Server };
            }
        }

        private const int MaxVerificationAttempts = 5;

        private static string? PasswordValidationError(string? password)
        {
            if ((password?.Length ?? 0) < ValidationRules.PasswordMinLength) return ApiErrors.Validation.PasswordTooShort;
            if (ValidationRules.IsPasswordTooLong(password)) return ApiErrors.Validation.PasswordTooLong;
            return null;
        }

        private static T PasswordErrorResponse<T>(string errorCode) where T : GeneralResponse, new()
        {
            var tooLong = errorCode == ApiErrors.Validation.PasswordTooLong;
            return new()
            {
                StatusCode = 400,
                Message = tooLong ? "Password is too long." : "Password is too short.",
                ErrorCode = errorCode,
                ErrorArgs = [(tooLong ? ValidationRules.PasswordMaxBytes : ValidationRules.PasswordMinLength).ToString()]
            };
        }

        private static T RequiredFieldsResponse<T>() where T : GeneralResponse, new() =>
            new() { StatusCode = 400, Message = "Required fields are missing.", ErrorCode = ApiErrors.Validation.RequiredFields };

        private static string ImageErrorCode(int statusCode) => statusCode switch
        {
            413 => ApiErrors.Image.TooLarge,
            415 => ApiErrors.Image.UnsupportedFormat,
            _ => ApiErrors.Image.Invalid
        };

        private static string GenerateVerificationCode() =>
            RandomNumberGenerator.GetInt32(0, 1000000).ToString("D6");

        private static string HashVerificationCode(string code) =>
            Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(code.Trim())));

        private static bool VerifyCodeHash(string storedHash, string providedCode) =>
            CryptographicOperations.FixedTimeEquals(
                Convert.FromHexString(storedHash),
                SHA256.HashData(Encoding.UTF8.GetBytes(providedCode.Trim())));
    }
}
