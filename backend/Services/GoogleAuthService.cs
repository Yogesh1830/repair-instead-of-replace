using System.Text.Json;

namespace RepairApi.Services;

public record GoogleIdentity(string Email, string Name, string Subject);

/// <summary>
/// Checks a "Sign in with Google" ID token with Google and returns the verified identity.
/// Needs GOOGLE_CLIENT_ID (the OAuth Web client id from Google Cloud Console).
/// </summary>
public class GoogleAuthService
{
    private readonly HttpClient _http;
    private readonly string _clientId;

    public GoogleAuthService(HttpClient http)
    {
        _http = http;
        _clientId = Environment.GetEnvironmentVariable("GOOGLE_CLIENT_ID")?.Trim() ?? string.Empty;
    }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(_clientId);
    public string ClientId => _clientId;

    public async Task<GoogleIdentity?> VerifyAsync(string? idToken)
    {
        if (!IsConfigured || string.IsNullOrWhiteSpace(idToken) || idToken.Length > 4096) return null;

        try
        {
            using var response = await _http.GetAsync(
                "https://oauth2.googleapis.com/tokeninfo?id_token=" + Uri.EscapeDataString(idToken));
            if (!response.IsSuccessStatusCode) return null;

            var json = await response.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            string Read(string name) =>
                root.TryGetProperty(name, out var el) && el.ValueKind == JsonValueKind.String
                    ? el.GetString() ?? string.Empty
                    : string.Empty;

            // The token must be issued by Google, for THIS site's client id, unexpired, with a verified email
            if (Read("aud") != _clientId) return null;
            var issuer = Read("iss");
            if (issuer != "accounts.google.com" && issuer != "https://accounts.google.com") return null;
            if (Read("email_verified") != "true") return null;
            if (!long.TryParse(Read("exp"), out var exp) || exp < DateTimeOffset.UtcNow.ToUnixTimeSeconds()) return null;

            var email = Read("email");
            if (string.IsNullOrWhiteSpace(email)) return null;

            return new GoogleIdentity(email.Trim(), Read("name").Trim(), Read("sub"));
        }
        catch
        {
            return null;
        }
    }
}
