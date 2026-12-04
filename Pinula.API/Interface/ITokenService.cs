using Pinula.API.Models;

namespace Pinula.API.Interface;

public interface ITokenService
{
    string CreateAccessToken(User user);
}
