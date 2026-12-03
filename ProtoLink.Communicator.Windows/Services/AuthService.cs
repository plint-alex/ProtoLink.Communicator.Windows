using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Microsoft.Extensions.Logging;
using ProtoLink.Communicator.Windows.Models;
using ProtoLink.Communicator.Windows.Services.Messenger;
using ProtoLink.Communicator.Windows.Utilities;
using Newtonsoft.Json;

namespace ProtoLink.Communicator.Windows.Services;

public class AuthService : IAuthService
{
    private readonly HttpClient _httpClient;
    private readonly ITokenService _tokenService;
    private readonly ILogger<AuthService> _logger;
    private TokenData? _currentToken;

    public AuthService(HttpClient httpClient, ITokenService tokenService, ILogger<AuthService> logger)
    {
        _httpClient = httpClient;
        _tokenService = tokenService;
        _logger = logger;
        _currentToken = _tokenService.LoadToken();
    }

    public bool IsAuthenticated => _currentToken != null;
    public TokenData? CurrentToken => _currentToken;

    public async Task<LoginResult> LoginAsync(string login, string password)
    {
        try
        {
            var contract = new LoginContract { Login = login, Password = password };
            var response = await _httpClient.PostAsJsonAsync("api/Authentication/login", contract);
            var responseContent = await response.Content.ReadAsStringAsync();

            if (!response.IsSuccessStatusCode)
            {
                var errorResult = JsonConvert.DeserializeObject<LoginResult>(responseContent);
                return new LoginResult { Error = errorResult?.Error ?? responseContent };
            }

            var result = JsonConvert.DeserializeObject<LoginResult>(responseContent);
            if (result != null && string.IsNullOrEmpty(result.Error))
            {
                _currentToken = new TokenData
                {
                    AccessToken = result.AccessToken,
                    RefreshToken = result.RefreshToken,
                    ExpirationTime = result.ExpirationTime,
                    UserId = result.UserId,
                    Login = result.Login
                };
                _tokenService.SaveToken(_currentToken);
            }
            return result ?? new LoginResult { Error = "Unknown error" };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Login failed for {Login}", login);
            return new LoginResult { Error = ex.Message };
        }
    }

    public async Task<RegisterResult> RegisterAsync(string email, string password, string lang)
    {
        try
        {
            var langQuery = string.IsNullOrWhiteSpace(lang) ? "en-US" : lang.Trim();
            var contract = new RegisterContract { Email = email.Trim(), Password = password };
            var response = await _httpClient.PostAsJsonAsync(
                $"api/Authentication/register?lang={Uri.EscapeDataString(langQuery)}",
                contract);
            var responseContent = await response.Content.ReadAsStringAsync();
            var result = JsonConvert.DeserializeObject<RegisterResult>(responseContent)
                         ?? new RegisterResult { Success = false, Error = "Unknown error" };

            if (!response.IsSuccessStatusCode && result.Success)
            {
                result.Success = false;
                result.Error ??= responseContent;
            }

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Register failed for {Email}", email);
            return new RegisterResult { Success = false, Error = ex.Message };
        }
    }

    public async Task<ChangePasswordResult> ChangePasswordAsync(string currentPassword, string newPassword)
    {
        _currentToken ??= _tokenService.LoadToken();
        if (_currentToken == null || string.IsNullOrWhiteSpace(_currentToken.AccessToken))
            return new ChangePasswordResult { Success = false, Error = "Not signed in." };

        try
        {
            var contract = new ChangePasswordContract
            {
                CurrentPassword = currentPassword,
                NewPassword = newPassword
            };
            using var request = new HttpRequestMessage(HttpMethod.Post, "api/Authentication/changePassword");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _currentToken.AccessToken);
            request.Content = JsonContent.Create(contract);
            var response = await _httpClient.SendAsync(request);
            var responseContent = await response.Content.ReadAsStringAsync();
            var result = JsonConvert.DeserializeObject<ChangePasswordResult>(responseContent)
                         ?? new ChangePasswordResult { Success = false, Error = "Unknown error" };

            if (!response.IsSuccessStatusCode)
            {
                result.Success = false;
                if (string.IsNullOrWhiteSpace(result.Error))
                    result.Error = responseContent;
            }

            return result;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Change password failed");
            return new ChangePasswordResult { Success = false, Error = ex.Message };
        }
    }

    public async Task<bool> RefreshTokenAsync() =>
        await RefreshTokenOutcomeAsync() == TokenRefreshOutcome.Success;

    /// <summary>
    /// Refresh with durability classification — transient failures must not ClearToken.
    /// </summary>
    public async Task<TokenRefreshOutcome> RefreshTokenOutcomeAsync()
    {
        // Prefer in-memory token; fall back to disk (AuthHandler may call us after LoadToken).
        _currentToken ??= _tokenService.LoadToken();
        if (_currentToken?.RefreshToken == null)
            return TokenRefreshOutcome.Rejected;

        var contract = new RefreshTokenContract
        {
            AccessToken = _currentToken.AccessToken,
            RefreshToken = _currentToken.RefreshToken.Value
        };

        try
        {
            var response = await _httpClient.PostAsJsonAsync("api/Authentication/refreshtoken", contract);
            if (!response.IsSuccessStatusCode)
                return AuthSessionDurability.ClassifyRefreshHttpStatus((int)response.StatusCode);

            var responseContent = await response.Content.ReadAsStringAsync();
            if (string.IsNullOrWhiteSpace(responseContent) ||
                string.Equals(responseContent.Trim(), "null", StringComparison.OrdinalIgnoreCase))
                return TokenRefreshOutcome.Rejected;

            var result = JsonConvert.DeserializeObject<RefreshTokenResult>(responseContent);
            if (result != null && !string.IsNullOrEmpty(result.AccessToken))
            {
                _currentToken.AccessToken = result.AccessToken;
                _currentToken.RefreshToken = result.RefreshToken;
                _currentToken.ExpirationTime = result.ExpirationTime;
                _tokenService.SaveToken(_currentToken);
                return TokenRefreshOutcome.Success;
            }

            return TokenRefreshOutcome.Rejected;
        }
        catch (Exception ex) when (ApiExceptionHelper.IsExpectedConnectivityFailure(ex))
        {
            _logger.LogWarning(ex, "Token refresh transient failure — keeping durable session");
            return TokenRefreshOutcome.TransientFailure;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Token refresh failed — treating as transient to preserve token.dat");
            return TokenRefreshOutcome.TransientFailure;
        }
    }

    public void Logout()
    {
        _currentToken = null;
        _tokenService.ClearToken();
        // Messenger media: in-memory thumbs only — clear private chat cache on sign-out.
        MessengerThumbnailCache.Shared.Clear();
    }
}
