using FixItHub.Application.Abstractions;
using FixItHub.Application.Models;

namespace FixItHub.Presentation.Client.Services;

/// <summary>
/// Keeps the access and refresh tokens in the platform's SecureStorage (encrypted by the operating system and private to this app).
/// Nothing goes into ordinary Preferences, files or browser localStorage, and tokens are never logged.
/// </summary>
public sealed class MauiSecureTokenStore : ITokenStore
{
    private const string AccessKey = "fixithub.access";
    private const string RefreshKey = "fixithub.refresh";

    public event EventHandler? Changed;

    public async Task<string?> GetAccessTokenAsync() => await ReadAsync(AccessKey);

    public async Task<string?> GetRefreshTokenAsync() => await ReadAsync(RefreshKey);

    public async Task SaveAsync(TokenResponse tokens)
    {
        await SecureStorage.Default.SetAsync(AccessKey, tokens.AccessToken);
        await SecureStorage.Default.SetAsync(RefreshKey, tokens.RefreshToken);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public Task ClearAsync()
    {
        SecureStorage.Default.Remove(AccessKey);
        SecureStorage.Default.Remove(RefreshKey);
        Changed?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    // SecureStorage can fail to decrypt a value (after a reinstall, for example). Treat that as "no session".
    private static async Task<string?> ReadAsync(string key)
    {
        try
        {
            return await SecureStorage.Default.GetAsync(key);
        }
        catch (Exception)
        {
            SecureStorage.Default.Remove(key);
            return null;
        }
    }
}
