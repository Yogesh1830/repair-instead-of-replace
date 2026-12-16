using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace RepairApi.Services;

/// <summary>
/// Provides constant-time admin credential checks and HMAC-SHA256 signed session tokens.
/// </summary>
public class AuthService
{
    private readonly string _username;
    private readonly string _password;
    private readonly string _apiKey;
    private readonly byte[] _signingKey;

    public bool IsPasswordAuthConfigured => !string.IsNullOrWhiteSpace(_password);
    public bool IsApiKeyConfigured => !string.IsNullOrWhiteSpace(_apiKey);
    public bool IsAuthEnabled => IsPasswordAuthConfigured || IsApiKeyConfigured;

    public AuthService()
    {
        _username = Environment.GetEnvironmentVariable("ADMIN_USERNAME") ?? "admin";
        _password = Environment.GetEnvironmentVariable("ADMIN_PASSWORD") ?? string.Empty;
        _apiKey = Environment.GetEnvironmentVariable("ADMIN_API_KEY") ?? string.Empty;

        var configuredSecret = Environment.GetEnvironmentVariable("AUTH_SECRET");
        if (!string.IsNullOrWhiteSpace(configuredSecret))
        {
            _signingKey = SHA256.HashData(Encoding.UTF8.GetBytes(configuredSecret));
        }
        else
        {
            // Ephemeral cryptographically random key per server run when AUTH_SECRET is omitted
            _signingKey = RandomNumberGenerator.GetBytes(32);
        }
    }

    public bool ValidateCredentials(string? username, string? password)
    {
        if (!IsPasswordAuthConfigured || string.IsNullOrWhiteSpace(username) || password is null) return false;
        return FixedTimeEquals(username.Trim(), _username) &&
               FixedTimeEquals(password, _password);
    }

    public string IssueToken(string username)
    {
        var payloadObj = new
        {
            sub = username,
            role = "admin",
            exp = DateTimeOffset.UtcNow.AddHours(8).ToUnixTimeSeconds()
        };
        var payloadJson = JsonSerializer.Serialize(payloadObj);
        var payloadB64 = Base64UrlEncode(Encoding.UTF8.GetBytes(payloadJson));
        var signature = ComputeHmac(payloadB64);
        return $"{payloadB64}.{signature}";
    }

    // Only admin tokens unlock admin endpoints; technician tokens carry role "technician".
    public bool ValidateToken(string? token)
    {
        var claims = ReadClaims(token);
        return claims is not null && claims.Value.Role == "admin";
    }

    public string IssueTechnicianToken(string technicianId)
    {
        var payloadObj = new
        {
            sub = technicianId,
            role = "technician",
            exp = DateTimeOffset.UtcNow.AddHours(12).ToUnixTimeSeconds()
        };
        var payloadB64 = Base64UrlEncode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payloadObj)));
        return $"{payloadB64}.{ComputeHmac(payloadB64)}";
    }

    public bool TryGetTechnicianId(HttpRequest request, out string technicianId)
    {
        technicianId = string.Empty;
        var authHeader = request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(authHeader) ||
            !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;

        var claims = ReadClaims(authHeader["Bearer ".Length..].Trim());
        if (claims is null || claims.Value.Role != "technician" || string.IsNullOrEmpty(claims.Value.Sub)) return false;
        technicianId = claims.Value.Sub;
        return true;
    }

    // Customer sessions last 7 days so people do not have to sign in for every repair request.
    public string IssueCustomerToken(string customerId)
    {
        var payloadObj = new
        {
            sub = customerId,
            role = "customer",
            exp = DateTimeOffset.UtcNow.AddDays(7).ToUnixTimeSeconds()
        };
        var payloadB64 = Base64UrlEncode(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(payloadObj)));
        return $"{payloadB64}.{ComputeHmac(payloadB64)}";
    }

    public bool TryGetCustomerId(HttpRequest request, out string customerId)
    {
        customerId = string.Empty;
        var authHeader = request.Headers.Authorization.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(authHeader) ||
            !authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase)) return false;

        var claims = ReadClaims(authHeader["Bearer ".Length..].Trim());
        if (claims is null || claims.Value.Role != "customer" || string.IsNullOrEmpty(claims.Value.Sub)) return false;
        customerId = claims.Value.Sub;
        return true;
    }

    private (string Role, string Sub)? ReadClaims(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var parts = token.Split('.');
        if (parts.Length != 2) return null;

        var expectedSig = ComputeHmac(parts[0]);
        if (!FixedTimeEquals(parts[1], expectedSig)) return null;

        try
        {
            var payloadBytes = Base64UrlDecode(parts[0]);
            using var doc = JsonDocument.Parse(payloadBytes);
            if (!doc.RootElement.TryGetProperty("exp", out var expEl)) return null;
            if (DateTimeOffset.UtcNow.ToUnixTimeSeconds() > expEl.GetInt64()) return null;
            var role = doc.RootElement.TryGetProperty("role", out var roleEl) ? roleEl.GetString() ?? "" : "";
            var sub = doc.RootElement.TryGetProperty("sub", out var subEl) ? subEl.GetString() ?? "" : "";
            return (role, sub);
        }
        catch
        {
            return null;
        }
    }

    // PBKDF2 password hashing for technician and customer accounts (salt + hash stored as hex)
    public static (string Salt, string Hash) HashPassword(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);
        return (Convert.ToHexString(salt), Convert.ToHexString(hash));
    }

    // Google-created accounts get an unguessable password nobody knows, so only Google sign-in works for them
    public static (string Salt, string Hash) HashRandomPassword() =>
        HashPassword(Convert.ToHexString(RandomNumberGenerator.GetBytes(32)));

    public static bool VerifyPassword(string password, string saltHex, string hashHex)
    {
        var salt = Convert.FromHexString(saltHex);
        var expected = Convert.FromHexString(hashHex);
        var actual = Rfc2898DeriveBytes.Pbkdf2(password, salt, 100_000, HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(actual, expected);
    }

    public bool IsRequestAuthorized(HttpRequest request)
    {
        if (!IsAuthEnabled) return true;

        // 1. Check X-Admin-Key header if ADMIN_API_KEY is configured
        if (IsApiKeyConfigured)
        {
            var providedKey = request.Headers["X-Admin-Key"].FirstOrDefault();
            if (!string.IsNullOrEmpty(providedKey) && FixedTimeEquals(providedKey, _apiKey))
            {
                return true;
            }
        }

        // 2. Check Authorization: Bearer <token>
        var authHeader = request.Headers.Authorization.FirstOrDefault();
        if (!string.IsNullOrWhiteSpace(authHeader) &&
            authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var token = authHeader["Bearer ".Length..].Trim();
            if (ValidateToken(token))
            {
                return true;
            }
        }

        return false;
    }

    private string ComputeHmac(string data)
    {
        using var hmac = new HMACSHA256(_signingKey);
        var hash = hmac.ComputeHash(Encoding.UTF8.GetBytes(data));
        return Base64UrlEncode(hash);
    }

    private static bool FixedTimeEquals(string a, string b)
    {
        var bytesA = Encoding.UTF8.GetBytes(a);
        var bytesB = Encoding.UTF8.GetBytes(b);
        return CryptographicOperations.FixedTimeEquals(bytesA, bytesB);
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string input)
    {
        var padded = input.Replace('-', '+').Replace('_', '/');
        switch (padded.Length % 4)
        {
            case 2: padded += "=="; break;
            case 3: padded += "="; break;
        }
        return Convert.FromBase64String(padded);
    }
}
