using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Utilities;

namespace ProtoLink.Communicator.Windows.Services;

public interface IAuthService
{
    Task<LoginResult> LoginAsync(string login, string password);
    Task<RegisterResult> RegisterAsync(string email, string password, string lang);
    Task<ChangePasswordResult> ChangePasswordAsync(string currentPassword, string newPassword);
    Task<bool> RefreshTokenAsync();
    Task<TokenRefreshOutcome> RefreshTokenOutcomeAsync();
    void Logout();
    bool IsAuthenticated { get; }
    TokenData? CurrentToken { get; }
}
