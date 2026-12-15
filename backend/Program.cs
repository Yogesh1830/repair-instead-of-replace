using System.Net.Mail;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.FileProviders;
using RepairApi.Database;
using RepairApi.Models;
using RepairApi.Services;

// 1. Load backend/.env configuration before building the web app
var cwd = Directory.GetCurrentDirectory();
var backendDir = File.Exists(Path.Combine(cwd, "RepairApi.csproj"))
    ? cwd
    : Directory.Exists(Path.Combine(cwd, "backend")) && File.Exists(Path.Combine(cwd, "backend", "RepairApi.csproj"))
        ? Path.Combine(cwd, "backend")
        : cwd;
EnvLoader.Load(Path.Combine(backendDir, ".env"));

var port = Environment.GetEnvironmentVariable("PORT") ?? "5000";
var dbRelativePath = Environment.GetEnvironmentVariable("DB_PATH") ?? "data/repair.db";
var dbFullPath = Path.IsPathRooted(dbRelativePath)
    ? dbRelativePath
    : Path.Combine(backendDir, dbRelativePath);

var corsRaw = Environment.GetEnvironmentVariable("CORS_ORIGIN") ?? string.Empty;
var allowedOrigins = corsRaw
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

var builder = WebApplication.CreateBuilder(args);

// HOST is "localhost" on your PC; the Dockerfile sets 0.0.0.0 so a hosting service can reach the app
var host = Environment.GetEnvironmentVariable("HOST") ?? "localhost";
// Demo tickets and "Reset Demo Data" stay off unless ENABLE_DEMO=true (reset deletes every ticket)
var demoEnabled = string.Equals(Environment.GetEnvironmentVariable("ENABLE_DEMO"), "true", StringComparison.OrdinalIgnoreCase);

builder.WebHost.UseUrls($"http://{host}:{port}");

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
});

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod();
        }
        else
        {
            // Allow local origins (any localhost/127.0.0.1 port + file:// "null" origin)
            policy.SetIsOriginAllowed(origin =>
                  {
                      if (string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase))
                          return true;
                      if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
                          return false;
                      return uri.IsLoopback;
                  })
                  .AllowAnyHeader()
                  .AllowAnyMethod();
        }
    });
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// Rate limiting (per client IP) for public submission, AI diagnosis, and login endpoints
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        var retryAfterSeconds = 60;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        }

        context.HttpContext.Response.Headers["Retry-After"] = retryAfterSeconds.ToString();
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { error = $"Too many requests. Please wait {retryAfterSeconds} seconds and try again." },
            cancellationToken: token
        );
    };
    options.AddPolicy("api-write", httpContext =>
    {
        var clientIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(clientIp, _ => new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(1),
            PermitLimit = 30,
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
});

var dbService = new DatabaseService(dbFullPath);
dbService.Initialize(demoEnabled);

var emailService = new EmailService();
var authService = new AuthService();

// Never run a public server with an open admin dashboard
if (host != "localhost" && !authService.IsAuthEnabled)
{
    throw new InvalidOperationException("Set ADMIN_PASSWORD before running on a public host.");
}

builder.Services.AddSingleton(dbService);
builder.Services.AddSingleton(emailService);
builder.Services.AddSingleton(authService);
builder.Services.AddHttpClient<AiDiagnosisService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(25);
});

var app = builder.Build();

app.UseForwardedHeaders();

// 2. Security headers & static-path isolation middleware
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? string.Empty;

    // Never expose /backend/* (contains .env, repair.db, source) or hidden dotfiles over HTTP
    var trimmedPath = path.TrimStart('/');
    if (trimmedPath.StartsWith("backend", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/.", StringComparison.Ordinal))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; " +
        "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
        "font-src 'self' https://fonts.gstatic.com; " +
        "script-src 'self'; " +
        "img-src 'self' data:; " +
        "connect-src 'self' http://localhost:* http://127.0.0.1:*;";

    await next();
});

app.UseCors();
app.UseRateLimiter();

// Ensure /api/* errors (e.g., malformed JSON or unhandled failures) always return clear JSON
app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    try
    {
        await next();
    }
    catch (BadHttpRequestException)
    {
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "Invalid request format. Please check your input and try again."
            });
        }
    }
    catch (Exception)
    {
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "An internal server error occurred while processing your request."
            });
        }
    }
});

// 3. Serve the existing frontend files from the project root directory
var frontendRoot = Path.GetFullPath(Path.Combine(backendDir, ".."));
if (Directory.Exists(frontendRoot) && File.Exists(Path.Combine(frontendRoot, "index.html")))
{
    var fileProvider = new PhysicalFileProvider(frontendRoot);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider });
}

static bool IsValidEmail(string email)
{
    if (string.IsNullOrWhiteSpace(email) || email.Length > 150) return false;
    try
    {
        var addr = new MailAddress(email.Trim());
        return string.Equals(addr.Address, email.Trim(), StringComparison.OrdinalIgnoreCase);
    }
    catch
    {
        return false;
    }
}

// 4. REST API Endpoints
var api = app.MapGroup("/api");

// Health check & feature configuration status (never leaks secret values)
api.MapGet("/health", (DatabaseService db, EmailService email, AuthService auth, AiDiagnosisService ai) =>
{
    return Results.Ok(new
    {
        status = "ok",
        database = "sqlite",
        databasePath = db.DatabasePath,
        authEnabled = auth.IsAuthEnabled,
        passwordAuthConfigured = auth.IsPasswordAuthConfigured,
        apiKeyConfigured = auth.IsApiKeyConfigured,
        aiConfigured = ai.IsConfigured,
        aiModel = ai.ModelName,
        smtpConfigured = email.IsConfigured,
        timestamp = DateTimeOffset.Now.ToString("O")
    });
});

// Authentication endpoints
api.MapGet("/auth/session", (HttpRequest req, AuthService auth) =>
{
    return Results.Ok(new
    {
        authEnabled = auth.IsAuthEnabled,
        passwordAuthConfigured = auth.IsPasswordAuthConfigured,
        apiKeyConfigured = auth.IsApiKeyConfigured,
        authenticated = auth.IsRequestAuthorized(req),
        demoEnabled
    });
});

api.MapPost("/auth/login", (AdminLoginDto dto, AuthService auth) =>
{
    if (!auth.IsPasswordAuthConfigured)
    {
        return Results.Json(
            new { error = "Admin password authentication is not configured. Set ADMIN_PASSWORD on the server." },
            statusCode: StatusCodes.Status503ServiceUnavailable
        );
    }

    if (!auth.ValidateCredentials(dto.Username, dto.Password))
    {
        return Results.Json(
            new { error = "Invalid admin username or password." },
            statusCode: StatusCodes.Status401Unauthorized
        );
    }

    var cleanUsername = (dto.Username ?? string.Empty).Trim();
    var token = auth.IssueToken(cleanUsername);
    return Results.Ok(new
    {
        token,
        username = cleanUsername,
        expiresInHours = 8
    });
}).RequireRateLimiting("api-write");

// Device & issue pricing catalog (INR)
api.MapGet("/catalog", (DatabaseService db) =>
{
    return Results.Ok(db.GetCatalog());
});

// Server-side INR repair cost & CO2 estimation
api.MapGet("/estimate", (string? deviceType, string? issueKey, string? urgency, DatabaseService db) =>
{
    var type = string.IsNullOrWhiteSpace(deviceType) ? "Mobile" : deviceType;
    var issue = string.IsNullOrWhiteSpace(issueKey) ? "screen" : issueKey;
    var tier = string.IsNullOrWhiteSpace(urgency) ? "Standard" : urgency;

    return Results.Ok(db.CalculateEstimate(type, issue, tier));
});

// Real AI Diagnostic Assistant (Google Gemini API)
api.MapPost("/ai/diagnose", async (AiDiagnoseRequestDto dto, DatabaseService db, AiDiagnosisService ai) =>
{
    if (!ai.IsConfigured)
    {
        return Results.Json(
            new
            {
                configured = false,
                error = "AI diagnosis requires GEMINI_API_KEY in backend/.env."
            },
            statusCode: StatusCodes.Status503ServiceUnavailable
        );
    }

    var errors = new List<string>();
    if (!DatabaseService.AllowedDeviceTypes.Contains(dto.DeviceType))
        errors.Add("Device type must be Mobile, Laptop, Tablet, or Other.");
    if (string.IsNullOrWhiteSpace(dto.DeviceModel) || dto.DeviceModel.Trim().Length > 120)
        errors.Add("Device brand and model is required (max 120 characters).");
    if (string.IsNullOrWhiteSpace(dto.Description) || dto.Description.Trim().Length < 5 || dto.Description.Trim().Length > 2000)
        errors.Add("Problem description must be 5 to 2000 characters.");

    if (errors.Count > 0)
    {
        return Results.BadRequest(new { error = string.Join(" ", errors), errors });
    }

    try
    {
        var estimate = db.CalculateEstimate(dto.DeviceType, dto.IssueKey, dto.Urgency);
        var diagnosis = await ai.DiagnoseAsync(dto, estimate);
        return Results.Ok(new
        {
            configured = true,
            diagnosis,
            estimate
        });
    }
    catch (AiServiceException ex)
    {
        return Results.Json(
            new { configured = true, error = ex.Message },
            statusCode: ex.StatusCode
        );
    }
    catch (Exception)
    {
        return Results.Json(
            new { configured = true, error = "An unexpected error occurred while running AI diagnosis." },
            statusCode: StatusCodes.Status502BadGateway
        );
    }
}).RequireRateLimiting("api-write");

// List repair requests + live SQL KPI summary
api.MapGet("/requests", (string? search, string? deviceType, string? status, HttpRequest req, DatabaseService db, AuthService auth) =>
{
    if (!auth.IsRequestAuthorized(req))
    {
        return Results.Json(new { error = "Admin authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    return Results.Ok(db.GetRequests(search, deviceType, status));
});

// Get single repair request
api.MapGet("/requests/{id}", (string id, HttpRequest req, DatabaseService db, AuthService auth) =>
{
    if (!auth.IsRequestAuthorized(req))
    {
        return Results.Json(new { error = "Admin authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var record = db.GetRequestById(id);
    return record is not null
        ? Results.Ok(record)
        : Results.NotFound(new { error = $"Repair request '{id}' not found." });
});

// Submit new repair request
// Requires a signed-in customer: name, email and phone come from the customer's account.
api.MapPost("/requests", async (CreateRepairRequestDto dto, HttpRequest req, DatabaseService db, EmailService email, AuthService auth) =>
{
    if (!auth.TryGetCustomerId(req, out var customerId))
    {
        return Results.Json(
            new { error = "Please log in to submit a repair request. AI Diagnosis and cost estimates stay free without an account.", loginRequired = true },
            statusCode: StatusCodes.Status401Unauthorized);
    }

    var customerRow = db.GetCustomerAuthById(customerId);
    if (customerRow is null)
    {
        return Results.Json(
            new { error = "Your account could not be found. Please log in again.", loginRequired = true },
            statusCode: StatusCodes.Status401Unauthorized);
    }

    var customer = customerRow.Profile;
    dto.CustomerName = customer.Name;
    dto.CustomerEmail = customer.Email;

    var errors = new List<string>();
    if (!DatabaseService.AllowedDeviceTypes.Contains(dto.DeviceType))
        errors.Add("Device type must be Mobile, Laptop, Tablet, or Other.");
    if (string.IsNullOrWhiteSpace(dto.DeviceModel) || dto.DeviceModel.Trim().Length > 120)
        errors.Add("Device brand and model is required (max 120 characters).");
    if (string.IsNullOrWhiteSpace(dto.Description) || dto.Description.Trim().Length < 5 || dto.Description.Trim().Length > 2000)
        errors.Add("Problem description must be between 5 and 2000 characters.");
    if (!string.IsNullOrWhiteSpace(dto.Urgency) && !DatabaseService.AllowedUrgencies.Contains(dto.Urgency))
        errors.Add("Urgency must be Standard or Express.");
    if (!string.IsNullOrWhiteSpace(dto.AiDiagnosisSummary) && dto.AiDiagnosisSummary.Length > 1500)
        errors.Add("AI diagnosis summary is too long.");

    if (errors.Count > 0)
    {
        return Results.BadRequest(new { error = string.Join(" ", errors), errors });
    }

    // Technician: the customer's favourite, or the best available one when left on "auto"
    TechnicianPublic? tech;
    var autoAssigned = false;
    var choice = dto.TechnicianId?.Trim();
    if (string.IsNullOrEmpty(choice) || choice.Equals("auto", StringComparison.OrdinalIgnoreCase))
    {
        tech = db.PickBestTechnician(dto.DeviceType);
        autoAssigned = tech is not null;
    }
    else
    {
        tech = db.GetTechnicianAuthById(choice)?.Profile;
        if (tech is null || !DatabaseService.TechnicianHandlesDevice(tech, dto.DeviceType))
        {
            return Results.BadRequest(new
            {
                error = "That technician is not available for this device. Please choose another technician or let us pick the best one."
            });
        }
    }

    var created = db.CreateRequest(dto, tech, autoAssigned, customer);
    var emailStatus = await email.SendTicketConfirmationAsync(created);

    // Alert the technician by email in the background (the dashboard notification is always there)
    if (tech is not null)
    {
        var techEmail = db.GetTechnicianAuthById(tech.Id)?.Email;
        _ = Task.Run(() => email.SendTechnicianAssignmentAsync(created, tech.Name, techEmail));
    }

    return Results.Created($"/api/requests/{created.Id}", new
    {
        ticket = created,
        emailNotification = emailStatus,
        technician = tech is null ? null : new { tech.Id, tech.Name, tech.Area, tech.Phone, autoAssigned }
    });
}).RequireRateLimiting("api-write");

// ---------------- Customers ----------------

static List<string> ValidateCustomerFields(string? name, string? phoneRaw, string? emailRaw, string? address, string? city, string? pincode)
{
    var errors = new List<string>();
    var phone = DatabaseService.NormalizePhone(phoneRaw);
    if (string.IsNullOrWhiteSpace(name) || name.Trim().Length < 2 || name.Trim().Length > 80)
        errors.Add("Full name is required (2 to 80 characters).");
    if (phone.Length != 10 || phone[0] < '6')
        errors.Add("Enter a valid 10-digit Indian mobile number.");
    if (!IsValidEmail(emailRaw ?? string.Empty))
        errors.Add("Enter a valid email address.");
    if (string.IsNullOrWhiteSpace(address) || address.Trim().Length < 5 || address.Trim().Length > 180)
        errors.Add("Address is required (5 to 180 characters).");
    if (string.IsNullOrWhiteSpace(city) || city.Trim().Length < 2 || city.Trim().Length > 70)
        errors.Add("City or locality is required (max 70 characters).");
    var pin = (pincode ?? string.Empty).Trim();
    if (pin.Length != 6 || !pin.All(char.IsAsciiDigit) || pin[0] == '0')
        errors.Add("Enter a valid 6-digit PIN code.");
    return errors;
}

api.MapPost("/customers/register", (RegisterCustomerDto dto, DatabaseService db, AuthService auth) =>
{
    var errors = ValidateCustomerFields(dto.Name, dto.Phone, dto.Email, dto.Address, dto.City, dto.Pincode);
    if (string.IsNullOrEmpty(dto.Password) || dto.Password.Length < 8 || dto.Password.Length > 64)
        errors.Add("Password must be 8 to 64 characters.");

    if (errors.Count > 0)
    {
        return Results.BadRequest(new { error = string.Join(" ", errors), errors });
    }

    var (salt, hash) = AuthService.HashPassword(dto.Password);
    var (created, error) = db.RegisterCustomer(dto, salt, hash);
    if (created is null)
    {
        return Results.Json(new { error = error ?? "Could not create the account." }, statusCode: StatusCodes.Status409Conflict);
    }

    // Signed in straight away after creating the account
    return Results.Created($"/api/customers/{created.Id}", new { token = auth.IssueCustomerToken(created.Id), customer = created });
}).RequireRateLimiting("api-write");

api.MapPost("/customers/login", (CustomerLoginDto dto, DatabaseService db, AuthService auth) =>
{
    var row = db.GetCustomerAuthByIdentifier(dto.Identifier ?? string.Empty);
    var password = dto.Password ?? string.Empty;
    bool valid;
    if (row is null)
    {
        // Still run one hash so timing does not reveal whether the account exists
        AuthService.VerifyPassword(password, new string('0', 32), new string('0', 64));
        valid = false;
    }
    else
    {
        valid = AuthService.VerifyPassword(password, row.Salt, row.Hash);
    }

    if (!valid || row is null)
    {
        return Results.Json(new { error = "Phone/email or password is incorrect." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    return Results.Ok(new { token = auth.IssueCustomerToken(row.Profile.Id), customer = row.Profile });
}).RequireRateLimiting("api-write");

// Signed-in customer: own profile + own repair requests
api.MapGet("/customer/me", (HttpRequest req, AuthService auth, DatabaseService db) =>
{
    if (!auth.TryGetCustomerId(req, out var customerId))
        return Results.Json(new { error = "Please log in again." }, statusCode: StatusCodes.Status401Unauthorized);

    var row = db.GetCustomerAuthById(customerId);
    if (row is null)
        return Results.Json(new { error = "This account no longer exists." }, statusCode: StatusCodes.Status401Unauthorized);

    return Results.Ok(new { customer = row.Profile, requests = db.GetCustomerRequests(customerId) });
});

api.MapPut("/customer/me", (UpdateCustomerDto dto, HttpRequest req, AuthService auth, DatabaseService db) =>
{
    if (!auth.TryGetCustomerId(req, out var customerId))
        return Results.Json(new { error = "Please log in again." }, statusCode: StatusCodes.Status401Unauthorized);

    var errors = ValidateCustomerFields(dto.Name, dto.Phone, dto.Email, dto.Address, dto.City, dto.Pincode);
    if (errors.Count > 0)
    {
        return Results.BadRequest(new { error = string.Join(" ", errors), errors });
    }

    var (updated, error) = db.UpdateCustomer(customerId, dto);
    if (error is not null)
        return Results.Json(new { error }, statusCode: StatusCodes.Status409Conflict);
    if (updated is null)
        return Results.Json(new { error = "This account no longer exists." }, statusCode: StatusCodes.Status401Unauthorized);

    return Results.Ok(new { customer = updated });
}).RequireRateLimiting("api-write");

// ---------------- Technicians ----------------

// Public list of registered technicians (optionally only those who can handle a device type)
api.MapGet("/technicians", (string? deviceType, DatabaseService db) =>
{
    return Results.Ok(db.GetTechnicians(deviceType));
});

api.MapPost("/technicians/register", (RegisterTechnicianDto dto, DatabaseService db) =>
{
    var errors = new List<string>();
    var phone = DatabaseService.NormalizePhone(dto.Phone);
    if (string.IsNullOrWhiteSpace(dto.Name) || dto.Name.Trim().Length < 2 || dto.Name.Trim().Length > 80)
        errors.Add("Name is required (2 to 80 characters).");
    if (phone.Length != 10 || phone[0] < '6')
        errors.Add("Enter a valid 10-digit Indian mobile number.");
    if (!string.IsNullOrWhiteSpace(dto.Email) && !IsValidEmail(dto.Email))
        errors.Add("Enter a valid email address or leave it blank.");
    if (!DatabaseService.AllowedTechServices.Contains(dto.Service))
        errors.Add("Choose a valid main service.");
    if (string.IsNullOrWhiteSpace(dto.Area) || dto.Area.Trim().Length > 70)
        errors.Add("Locality is required (max 70 characters).");
    if (!string.IsNullOrWhiteSpace(dto.Address) && dto.Address.Trim().Length > 180)
        errors.Add("Address is too long (max 180 characters).");
    if (!string.IsNullOrWhiteSpace(dto.Details) && dto.Details.Trim().Length > 400)
        errors.Add("Details are too long (max 400 characters).");
    if (string.IsNullOrEmpty(dto.Password) || dto.Password.Length < 8 || dto.Password.Length > 64)
        errors.Add("Password must be 8 to 64 characters.");

    if (errors.Count > 0)
    {
        return Results.BadRequest(new { error = string.Join(" ", errors), errors });
    }

    var (salt, hash) = AuthService.HashPassword(dto.Password);
    var created = db.RegisterTechnician(dto, salt, hash);
    return created is null
        ? Results.Json(new { error = "This phone number is already registered. Please sign in instead." }, statusCode: StatusCodes.Status409Conflict)
        : Results.Created($"/api/technicians/{created.Id}", new { technician = created });
}).RequireRateLimiting("api-write");

api.MapPost("/technicians/login", (TechnicianLoginDto dto, DatabaseService db, AuthService auth) =>
{
    var row = db.GetTechnicianAuthByPhone(dto.Phone ?? string.Empty);
    var password = dto.Password ?? string.Empty;
    bool valid;
    if (row is null)
    {
        // Still run one hash so timing does not reveal whether the phone number exists
        AuthService.VerifyPassword(password, new string('0', 32), new string('0', 64));
        valid = false;
    }
    else
    {
        valid = AuthService.VerifyPassword(password, row.Salt, row.Hash);
    }

    if (!valid || row is null)
    {
        return Results.Json(new { error = "Phone number or password is incorrect." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    return Results.Ok(new { token = auth.IssueTechnicianToken(row.Profile.Id), technician = row.Profile });
}).RequireRateLimiting("api-write");

// Signed-in technician: own profile + assigned repair requests (new ones flagged)
api.MapGet("/technician/me", (HttpRequest req, AuthService auth, DatabaseService db) =>
{
    if (!auth.TryGetTechnicianId(req, out var techId))
        return Results.Json(new { error = "Please sign in again." }, statusCode: StatusCodes.Status401Unauthorized);

    var row = db.GetTechnicianAuthById(techId);
    if (row is null)
        return Results.Json(new { error = "This technician account no longer exists." }, statusCode: StatusCodes.Status401Unauthorized);

    var jobs = db.GetTechnicianJobs(techId);
    return Results.Ok(new
    {
        technician = row.Profile,
        email = row.Email,
        unreadCount = jobs.Count(j => j.IsNew),
        jobs
    });
});

api.MapPost("/technician/jobs/seen", (HttpRequest req, AuthService auth, DatabaseService db) =>
{
    if (!auth.TryGetTechnicianId(req, out var techId))
        return Results.Json(new { error = "Please sign in again." }, statusCode: StatusCodes.Status401Unauthorized);

    db.MarkTechnicianJobsSeen(techId);
    return Results.Ok(new { ok = true });
});

api.MapDelete("/technician/me", (HttpRequest req, AuthService auth, DatabaseService db) =>
{
    if (!auth.TryGetTechnicianId(req, out var techId))
        return Results.Json(new { error = "Please sign in again." }, statusCode: StatusCodes.Status401Unauthorized);

    return db.DeleteTechnician(techId)
        ? Results.Ok(new { deleted = true })
        : Results.NotFound(new { error = "Technician account not found." });
});

// Update repair request status (Admin)
api.MapPatch("/requests/{id}/status", (string id, UpdateStatusDto dto, HttpRequest req, DatabaseService db, AuthService auth) =>
{
    if (!auth.IsRequestAuthorized(req))
    {
        return Results.Json(new { error = "Admin authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    if (!DatabaseService.AllowedStatuses.Contains(dto.Status))
    {
        return Results.BadRequest(new { error = "Status must be Pending, In Progress, or Completed." });
    }

    var updated = db.UpdateStatus(id, dto.Status);
    return updated is not null
        ? Results.Ok(updated)
        : Results.NotFound(new { error = $"Repair request '{id}' not found." });
});

// Delete repair request (Admin)
api.MapDelete("/requests/{id}", (string id, HttpRequest req, DatabaseService db, AuthService auth) =>
{
    if (!auth.IsRequestAuthorized(req))
    {
        return Results.Json(new { error = "Admin authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    return db.DeleteRequest(id)
        ? Results.Ok(new { deleted = true, id })
        : Results.NotFound(new { error = $"Repair request '{id}' not found." });
});

// Reset demo requests (Admin)
api.MapPost("/requests/reset", (HttpRequest req, DatabaseService db, AuthService auth) =>
{
    if (!auth.IsRequestAuthorized(req))
    {
        return Results.Json(new { error = "Admin authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    if (!demoEnabled)
    {
        return Results.Json(new { error = "Demo reset is disabled." }, statusCode: StatusCodes.Status403Forbidden);
    }

    db.ResetDemoRequests();
    return Results.Ok(db.GetRequests(null, "All", "All"));
});

app.Run();
using System.Net.Mail;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.FileProviders;
using RepairApi.Database;
using RepairApi.Models;
using RepairApi.Services;

// 1. Load backend/.env configuration before building the web app
var cwd = Directory.GetCurrentDirectory();
var backendDir = File.Exists(Path.Combine(cwd, "RepairApi.csproj"))
    ? cwd
    : Directory.Exists(Path.Combine(cwd, "backend")) && File.Exists(Path.Combine(cwd, "backend", "RepairApi.csproj"))
        ? Path.Combine(cwd, "backend")
        : cwd;
EnvLoader.Load(Path.Combine(backendDir, ".env"));

var port = Environment.GetEnvironmentVariable("PORT") ?? "5000";
var dbRelativePath = Environment.GetEnvironmentVariable("DB_PATH") ?? "data/repair.db";
var dbFullPath = Path.IsPathRooted(dbRelativePath)
    ? dbRelativePath
    : Path.Combine(backendDir, dbRelativePath);

var corsRaw = Environment.GetEnvironmentVariable("CORS_ORIGIN") ?? string.Empty;
var allowedOrigins = corsRaw
    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

var builder = WebApplication.CreateBuilder(args);

// HOST is "localhost" on your PC; the Dockerfile sets 0.0.0.0 so a hosting service can reach the app
var host = Environment.GetEnvironmentVariable("HOST") ?? "localhost";
// Demo tickets and "Reset Demo Data" stay off unless ENABLE_DEMO=true (reset deletes every ticket)
var demoEnabled = string.Equals(Environment.GetEnvironmentVariable("ENABLE_DEMO"), "true", StringComparison.OrdinalIgnoreCase);

builder.WebHost.UseUrls($"http://{host}:{port}");

builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.CamelCase;
});

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyHeader()
                  .AllowAnyMethod();
        }
        else
        {
            // Allow local origins (any localhost/127.0.0.1 port + file:// "null" origin)
            policy.SetIsOriginAllowed(origin =>
                  {
                      if (string.Equals(origin, "null", StringComparison.OrdinalIgnoreCase))
                          return true;
                      if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri))
                          return false;
                      return uri.IsLoopback;
                  })
                  .AllowAnyHeader()
                  .AllowAnyMethod();
        }
    });
});

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownIPNetworks.Clear();
    options.KnownProxies.Clear();
});

// Rate limiting (per client IP) for public submission, AI diagnosis, and login endpoints
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, token) =>
    {
        var retryAfterSeconds = 60;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        }

        context.HttpContext.Response.Headers["Retry-After"] = retryAfterSeconds.ToString();
        context.HttpContext.Response.ContentType = "application/json";
        await context.HttpContext.Response.WriteAsJsonAsync(
            new { error = $"Too many requests. Please wait {retryAfterSeconds} seconds and try again." },
            cancellationToken: token
        );
    };
    options.AddPolicy("api-write", httpContext =>
    {
        var clientIp = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(clientIp, _ => new FixedWindowRateLimiterOptions
        {
            Window = TimeSpan.FromMinutes(1),
            PermitLimit = 30,
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
});

var dbService = new DatabaseService(dbFullPath);
dbService.Initialize(demoEnabled);

var emailService = new EmailService();
var authService = new AuthService();

// Never run a public server with an open admin dashboard
if (host != "localhost" && !authService.IsAuthEnabled)
{
    throw new InvalidOperationException("Set ADMIN_PASSWORD before running on a public host.");
}

builder.Services.AddSingleton(dbService);
builder.Services.AddSingleton(emailService);
builder.Services.AddSingleton(authService);
builder.Services.AddHttpClient<AiDiagnosisService>(client =>
{
    client.Timeout = TimeSpan.FromSeconds(25);
});

var app = builder.Build();

app.UseForwardedHeaders();

// 2. Security headers & static-path isolation middleware
app.Use(async (context, next) =>
{
    var path = context.Request.Path.Value ?? string.Empty;

    // Never expose /backend/* (contains .env, repair.db, source) or hidden dotfiles over HTTP
    var trimmedPath = path.TrimStart('/');
    if (trimmedPath.StartsWith("backend", StringComparison.OrdinalIgnoreCase) ||
        path.Contains("/.", StringComparison.Ordinal))
    {
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return;
    }

    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "strict-origin-when-cross-origin";
    context.Response.Headers["Content-Security-Policy"] =
        "default-src 'self'; " +
        "style-src 'self' 'unsafe-inline' https://fonts.googleapis.com; " +
        "font-src 'self' https://fonts.gstatic.com; " +
        "script-src 'self'; " +
        "img-src 'self' data:; " +
        "connect-src 'self' http://localhost:* http://127.0.0.1:*;";

    await next();
});

app.UseCors();
app.UseRateLimiter();

// Ensure /api/* errors (e.g., malformed JSON or unhandled failures) always return clear JSON
app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/api", StringComparison.OrdinalIgnoreCase))
    {
        await next();
        return;
    }

    try
    {
        await next();
    }
    catch (BadHttpRequestException)
    {
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "Invalid request format. Please check your input and try again."
            });
        }
    }
    catch (Exception)
    {
        if (!context.Response.HasStarted)
        {
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            await context.Response.WriteAsJsonAsync(new
            {
                error = "An internal server error occurred while processing your request."
            });
        }
    }
});

// 3. Serve the existing frontend files from the project root directory
var frontendRoot = Path.GetFullPath(Path.Combine(backendDir, ".."));
if (Directory.Exists(frontendRoot) && File.Exists(Path.Combine(frontendRoot, "index.html")))
{
    var fileProvider = new PhysicalFileProvider(frontendRoot);
    app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = fileProvider });
    app.UseStaticFiles(new StaticFileOptions { FileProvider = fileProvider });
}

static bool IsValidEmail(string email)
{
    if (string.IsNullOrWhiteSpace(email) || email.Length > 150) return false;
    try
    {
        var addr = new MailAddress(email.Trim());
        return string.Equals(addr.Address, email.Trim(), StringComparison.OrdinalIgnoreCase);
    }
    catch
    {
        return false;
    }
}

// 4. REST API Endpoints
var api = app.MapGroup("/api");

// Health check & feature configuration status (never leaks secret values)
api.MapGet("/health", (DatabaseService db, EmailService email, AuthService auth, AiDiagnosisService ai) =>
{
    return Results.Ok(new
    {
        status = "ok",
        database = "sqlite",
        databasePath = db.DatabasePath,
        authEnabled = auth.IsAuthEnabled,
        passwordAuthConfigured = auth.IsPasswordAuthConfigured,
        apiKeyConfigured = auth.IsApiKeyConfigured,
        aiConfigured = ai.IsConfigured,
        aiModel = ai.ModelName,
        smtpConfigured = email.IsConfigured,
        timestamp = DateTimeOffset.Now.ToString("O")
    });
});

// Authentication endpoints
api.MapGet("/auth/session", (HttpRequest req, AuthService auth) =>
{
    return Results.Ok(new
    {
        authEnabled = auth.IsAuthEnabled,
        passwordAuthConfigured = auth.IsPasswordAuthConfigured,
        apiKeyConfigured = auth.IsApiKeyConfigured,
        authenticated = auth.IsRequestAuthorized(req),
        demoEnabled
    });
});

api.MapPost("/auth/login", (AdminLoginDto dto, AuthService auth) =>
{
    if (!auth.IsPasswordAuthConfigured)
    {
        return Results.Json(
            new { error = "Admin password authentication is not configured. Set ADMIN_PASSWORD on the server." },
            statusCode: StatusCodes.Status503ServiceUnavailable
        );
    }

    if (!auth.ValidateCredentials(dto.Username, dto.Password))
    {
        return Results.Json(
            new { error = "Invalid admin username or password." },
            statusCode: StatusCodes.Status401Unauthorized
        );
    }

    var cleanUsername = (dto.Username ?? string.Empty).Trim();
    var token = auth.IssueToken(cleanUsername);
    return Results.Ok(new
    {
        token,
        username = cleanUsername,
        expiresInHours = 8
    });
}).RequireRateLimiting("api-write");

// Device & issue pricing catalog (INR)
api.MapGet("/catalog", (DatabaseService db) =>
{
    return Results.Ok(db.GetCatalog());
});

// Server-side INR repair cost & CO2 estimation
api.MapGet("/estimate", (string? deviceType, string? issueKey, string? urgency, DatabaseService db) =>
{
    var type = string.IsNullOrWhiteSpace(deviceType) ? "Mobile" : deviceType;
    var issue = string.IsNullOrWhiteSpace(issueKey) ? "screen" : issueKey;
    var tier = string.IsNullOrWhiteSpace(urgency) ? "Standard" : urgency;

    return Results.Ok(db.CalculateEstimate(type, issue, tier));
});

// Real AI Diagnostic Assistant (Google Gemini API)
api.MapPost("/ai/diagnose", async (AiDiagnoseRequestDto dto, DatabaseService db, AiDiagnosisService ai) =>
{
    if (!ai.IsConfigured)
    {
        return Results.Json(
            new
            {
                configured = false,
                error = "AI diagnosis requires GEMINI_API_KEY in backend/.env."
            },
            statusCode: StatusCodes.Status503ServiceUnavailable
        );
    }

    var errors = new List<string>();
    if (!DatabaseService.AllowedDeviceTypes.Contains(dto.DeviceType))
        errors.Add("Device type must be Mobile, Laptop, Tablet, or Other.");
    if (string.IsNullOrWhiteSpace(dto.DeviceModel) || dto.DeviceModel.Trim().Length > 120)
        errors.Add("Device brand and model is required (max 120 characters).");
    if (string.IsNullOrWhiteSpace(dto.Description) || dto.Description.Trim().Length < 5 || dto.Description.Trim().Length > 2000)
        errors.Add("Problem description must be 5 to 2000 characters.");

    if (errors.Count > 0)
    {
        return Results.BadRequest(new { error = string.Join(" ", errors), errors });
    }

    try
    {
        var estimate = db.CalculateEstimate(dto.DeviceType, dto.IssueKey, dto.Urgency);
        var diagnosis = await ai.DiagnoseAsync(dto, estimate);
        return Results.Ok(new
        {
            configured = true,
            diagnosis,
            estimate
        });
    }
    catch (AiServiceException ex)
    {
        return Results.Json(
            new { configured = true, error = ex.Message },
            statusCode: ex.StatusCode
        );
    }
    catch (Exception)
    {
        return Results.Json(
            new { configured = true, error = "An unexpected error occurred while running AI diagnosis." },
            statusCode: StatusCodes.Status502BadGateway
        );
    }
}).RequireRateLimiting("api-write");

// List repair requests + live SQL KPI summary
api.MapGet("/requests", (string? search, string? deviceType, string? status, HttpRequest req, DatabaseService db, AuthService auth) =>
{
    if (!auth.IsRequestAuthorized(req))
    {
        return Results.Json(new { error = "Admin authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    return Results.Ok(db.GetRequests(search, deviceType, status));
});

// Get single repair request
api.MapGet("/requests/{id}", (string id, HttpRequest req, DatabaseService db, AuthService auth) =>
{
    if (!auth.IsRequestAuthorized(req))
    {
        return Results.Json(new { error = "Admin authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    var record = db.GetRequestById(id);
    return record is not null
        ? Results.Ok(record)
        : Results.NotFound(new { error = $"Repair request '{id}' not found." });
});

// Submit new repair request
// Requires a signed-in customer: name, email and phone come from the customer's account.
api.MapPost("/requests", async (CreateRepairRequestDto dto, HttpRequest req, DatabaseService db, EmailService email, AuthService auth) =>
{
    if (!auth.TryGetCustomerId(req, out var customerId))
    {
        return Results.Json(
            new { error = "Please log in to submit a repair request. AI Diagnosis and cost estimates stay free without an account.", loginRequired = true },
            statusCode: StatusCodes.Status401Unauthorized);
    }

    var customerRow = db.GetCustomerAuthById(customerId);
    if (customerRow is null)
    {
        return Results.Json(
            new { error = "Your account could not be found. Please log in again.", loginRequired = true },
            statusCode: StatusCodes.Status401Unauthorized);
    }

    var customer = customerRow.Profile;
    dto.CustomerName = customer.Name;
    dto.CustomerEmail = customer.Email;

    var errors = new List<string>();
    if (!DatabaseService.AllowedDeviceTypes.Contains(dto.DeviceType))
        errors.Add("Device type must be Mobile, Laptop, Tablet, or Other.");
    if (string.IsNullOrWhiteSpace(dto.DeviceModel) || dto.DeviceModel.Trim().Length > 120)
        errors.Add("Device brand and model is required (max 120 characters).");
    if (string.IsNullOrWhiteSpace(dto.Description) || dto.Description.Trim().Length < 5 || dto.Description.Trim().Length > 2000)
        errors.Add("Problem description must be between 5 and 2000 characters.");
    if (!string.IsNullOrWhiteSpace(dto.Urgency) && !DatabaseService.AllowedUrgencies.Contains(dto.Urgency))
        errors.Add("Urgency must be Standard or Express.");
    if (!string.IsNullOrWhiteSpace(dto.AiDiagnosisSummary) && dto.AiDiagnosisSummary.Length > 1500)
        errors.Add("AI diagnosis summary is too long.");

    if (errors.Count > 0)
    {
        return Results.BadRequest(new { error = string.Join(" ", errors), errors });
    }

    // Technician: the customer's favourite, or the best available one when left on "auto"
    TechnicianPublic? tech;
    var autoAssigned = false;
    var choice = dto.TechnicianId?.Trim();
    if (string.IsNullOrEmpty(choice) || choice.Equals("auto", StringComparison.OrdinalIgnoreCase))
    {
        tech = db.PickBestTechnician(dto.DeviceType);
        autoAssigned = tech is not null;
    }
    else
    {
        tech = db.GetTechnicianAuthById(choice)?.Profile;
        if (tech is null || !DatabaseService.TechnicianHandlesDevice(tech, dto.DeviceType))
        {
            return Results.BadRequest(new
            {
                error = "That technician is not available for this device. Please choose another technician or let us pick the best one."
            });
        }
    }

    var created = db.CreateRequest(dto, tech, autoAssigned, customer);
    var emailStatus = await email.SendTicketConfirmationAsync(created);

    // Alert the technician by email in the background (the dashboard notification is always there)
    if (tech is not null)
    {
        var techEmail = db.GetTechnicianAuthById(tech.Id)?.Email;
        _ = Task.Run(() => email.SendTechnicianAssignmentAsync(created, tech.Name, techEmail));
    }

    return Results.Created($"/api/requests/{created.Id}", new
    {
        ticket = created,
        emailNotification = emailStatus,
        technician = tech is null ? null : new { tech.Id, tech.Name, tech.Area, tech.Phone, autoAssigned }
    });
}).RequireRateLimiting("api-write");

// ---------------- Customers ----------------

static List<string> ValidateCustomerFields(string? name, string? phoneRaw, string? emailRaw, string? address, string? city, string? pincode)
{
    var errors = new List<string>();
    var phone = DatabaseService.NormalizePhone(phoneRaw);
    if (string.IsNullOrWhiteSpace(name) || name.Trim().Length < 2 || name.Trim().Length > 80)
        errors.Add("Full name is required (2 to 80 characters).");
    if (phone.Length != 10 || phone[0] < '6')
        errors.Add("Enter a valid 10-digit Indian mobile number.");
    if (!IsValidEmail(emailRaw ?? string.Empty))
        errors.Add("Enter a valid email address.");
    if (string.IsNullOrWhiteSpace(address) || address.Trim().Length < 5 || address.Trim().Length > 180)
        errors.Add("Address is required (5 to 180 characters).");
    if (string.IsNullOrWhiteSpace(city) || city.Trim().Length < 2 || city.Trim().Length > 70)
        errors.Add("City or locality is required (max 70 characters).");
    var pin = (pincode ?? string.Empty).Trim();
    if (pin.Length != 6 || !pin.All(char.IsAsciiDigit) || pin[0] == '0')
        errors.Add("Enter a valid 6-digit PIN code.");
    return errors;
}

api.MapPost("/customers/register", (RegisterCustomerDto dto, DatabaseService db, AuthService auth) =>
{
    var errors = ValidateCustomerFields(dto.Name, dto.Phone, dto.Email, dto.Address, dto.City, dto.Pincode);
    if (string.IsNullOrEmpty(dto.Password) || dto.Password.Length < 8 || dto.Password.Length > 64)
        errors.Add("Password must be 8 to 64 characters.");

    if (errors.Count > 0)
    {
        return Results.BadRequest(new { error = string.Join(" ", errors), errors });
    }

    var (salt, hash) = AuthService.HashPassword(dto.Password);
    var (created, error) = db.RegisterCustomer(dto, salt, hash);
    if (created is null)
    {
        return Results.Json(new { error = error ?? "Could not create the account." }, statusCode: StatusCodes.Status409Conflict);
    }

    // Signed in straight away after creating the account
    return Results.Created($"/api/customers/{created.Id}", new { token = auth.IssueCustomerToken(created.Id), customer = created });
}).RequireRateLimiting("api-write");

api.MapPost("/customers/login", (CustomerLoginDto dto, DatabaseService db, AuthService auth) =>
{
    var row = db.GetCustomerAuthByIdentifier(dto.Identifier ?? string.Empty);
    var password = dto.Password ?? string.Empty;
    bool valid;
    if (row is null)
    {
        // Still run one hash so timing does not reveal whether the account exists
        AuthService.VerifyPassword(password, new string('0', 32), new string('0', 64));
        valid = false;
    }
    else
    {
        valid = AuthService.VerifyPassword(password, row.Salt, row.Hash);
    }

    if (!valid || row is null)
    {
        return Results.Json(new { error = "Phone/email or password is incorrect." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    return Results.Ok(new { token = auth.IssueCustomerToken(row.Profile.Id), customer = row.Profile });
}).RequireRateLimiting("api-write");

// Signed-in customer: own profile + own repair requests
api.MapGet("/customer/me", (HttpRequest req, AuthService auth, DatabaseService db) =>
{
    if (!auth.TryGetCustomerId(req, out var customerId))
        return Results.Json(new { error = "Please log in again." }, statusCode: StatusCodes.Status401Unauthorized);

    var row = db.GetCustomerAuthById(customerId);
    if (row is null)
        return Results.Json(new { error = "This account no longer exists." }, statusCode: StatusCodes.Status401Unauthorized);

    return Results.Ok(new { customer = row.Profile, requests = db.GetCustomerRequests(customerId) });
});

api.MapPut("/customer/me", (UpdateCustomerDto dto, HttpRequest req, AuthService auth, DatabaseService db) =>
{
    if (!auth.TryGetCustomerId(req, out var customerId))
        return Results.Json(new { error = "Please log in again." }, statusCode: StatusCodes.Status401Unauthorized);

    var errors = ValidateCustomerFields(dto.Name, dto.Phone, dto.Email, dto.Address, dto.City, dto.Pincode);
    if (errors.Count > 0)
    {
        return Results.BadRequest(new { error = string.Join(" ", errors), errors });
    }

    var (updated, error) = db.UpdateCustomer(customerId, dto);
    if (error is not null)
        return Results.Json(new { error }, statusCode: StatusCodes.Status409Conflict);
    if (updated is null)
        return Results.Json(new { error = "This account no longer exists." }, statusCode: StatusCodes.Status401Unauthorized);

    return Results.Ok(new { customer = updated });
}).RequireRateLimiting("api-write");

// ---------------- Technicians ----------------

// Public list of registered technicians (optionally only those who can handle a device type)
api.MapGet("/technicians", (string? deviceType, DatabaseService db) =>
{
    return Results.Ok(db.GetTechnicians(deviceType));
});

api.MapPost("/technicians/register", (RegisterTechnicianDto dto, DatabaseService db) =>
{
    var errors = new List<string>();
    var phone = DatabaseService.NormalizePhone(dto.Phone);
    if (string.IsNullOrWhiteSpace(dto.Name) || dto.Name.Trim().Length < 2 || dto.Name.Trim().Length > 80)
        errors.Add("Name is required (2 to 80 characters).");
    if (phone.Length != 10 || phone[0] < '6')
        errors.Add("Enter a valid 10-digit Indian mobile number.");
    if (!string.IsNullOrWhiteSpace(dto.Email) && !IsValidEmail(dto.Email))
        errors.Add("Enter a valid email address or leave it blank.");
    if (!DatabaseService.AllowedTechServices.Contains(dto.Service))
        errors.Add("Choose a valid main service.");
    if (string.IsNullOrWhiteSpace(dto.Area) || dto.Area.Trim().Length > 70)
        errors.Add("Locality is required (max 70 characters).");
    if (!string.IsNullOrWhiteSpace(dto.Address) && dto.Address.Trim().Length > 180)
        errors.Add("Address is too long (max 180 characters).");
    if (!string.IsNullOrWhiteSpace(dto.Details) && dto.Details.Trim().Length > 400)
        errors.Add("Details are too long (max 400 characters).");
    if (string.IsNullOrEmpty(dto.Password) || dto.Password.Length < 8 || dto.Password.Length > 64)
        errors.Add("Password must be 8 to 64 characters.");

    if (errors.Count > 0)
    {
        return Results.BadRequest(new { error = string.Join(" ", errors), errors });
    }

    var (salt, hash) = AuthService.HashPassword(dto.Password);
    var created = db.RegisterTechnician(dto, salt, hash);
    return created is null
        ? Results.Json(new { error = "This phone number is already registered. Please sign in instead." }, statusCode: StatusCodes.Status409Conflict)
        : Results.Created($"/api/technicians/{created.Id}", new { technician = created });
}).RequireRateLimiting("api-write");

api.MapPost("/technicians/login", (TechnicianLoginDto dto, DatabaseService db, AuthService auth) =>
{
    var row = db.GetTechnicianAuthByPhone(dto.Phone ?? string.Empty);
    var password = dto.Password ?? string.Empty;
    bool valid;
    if (row is null)
    {
        // Still run one hash so timing does not reveal whether the phone number exists
        AuthService.VerifyPassword(password, new string('0', 32), new string('0', 64));
        valid = false;
    }
    else
    {
        valid = AuthService.VerifyPassword(password, row.Salt, row.Hash);
    }

    if (!valid || row is null)
    {
        return Results.Json(new { error = "Phone number or password is incorrect." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    return Results.Ok(new { token = auth.IssueTechnicianToken(row.Profile.Id), technician = row.Profile });
}).RequireRateLimiting("api-write");

// Signed-in technician: own profile + assigned repair requests (new ones flagged)
api.MapGet("/technician/me", (HttpRequest req, AuthService auth, DatabaseService db) =>
{
    if (!auth.TryGetTechnicianId(req, out var techId))
        return Results.Json(new { error = "Please sign in again." }, statusCode: StatusCodes.Status401Unauthorized);

    var row = db.GetTechnicianAuthById(techId);
    if (row is null)
        return Results.Json(new { error = "This technician account no longer exists." }, statusCode: StatusCodes.Status401Unauthorized);

    var jobs = db.GetTechnicianJobs(techId);
    return Results.Ok(new
    {
        technician = row.Profile,
        email = row.Email,
        unreadCount = jobs.Count(j => j.IsNew),
        jobs
    });
});

api.MapPost("/technician/jobs/seen", (HttpRequest req, AuthService auth, DatabaseService db) =>
{
    if (!auth.TryGetTechnicianId(req, out var techId))
        return Results.Json(new { error = "Please sign in again." }, statusCode: StatusCodes.Status401Unauthorized);

    db.MarkTechnicianJobsSeen(techId);
    return Results.Ok(new { ok = true });
});

api.MapDelete("/technician/me", (HttpRequest req, AuthService auth, DatabaseService db) =>
{
    if (!auth.TryGetTechnicianId(req, out var techId))
        return Results.Json(new { error = "Please sign in again." }, statusCode: StatusCodes.Status401Unauthorized);

    return db.DeleteTechnician(techId)
        ? Results.Ok(new { deleted = true })
        : Results.NotFound(new { error = "Technician account not found." });
});

// Update repair request status (Admin)
api.MapPatch("/requests/{id}/status", (string id, UpdateStatusDto dto, HttpRequest req, DatabaseService db, AuthService auth) =>
{
    if (!auth.IsRequestAuthorized(req))
    {
        return Results.Json(new { error = "Admin authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    if (!DatabaseService.AllowedStatuses.Contains(dto.Status))
    {
        return Results.BadRequest(new { error = "Status must be Pending, In Progress, or Completed." });
    }

    var updated = db.UpdateStatus(id, dto.Status);
    return updated is not null
        ? Results.Ok(updated)
        : Results.NotFound(new { error = $"Repair request '{id}' not found." });
});

// Delete repair request (Admin)
api.MapDelete("/requests/{id}", (string id, HttpRequest req, DatabaseService db, AuthService auth) =>
{
    if (!auth.IsRequestAuthorized(req))
    {
        return Results.Json(new { error = "Admin authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    return db.DeleteRequest(id)
        ? Results.Ok(new { deleted = true, id })
        : Results.NotFound(new { error = $"Repair request '{id}' not found." });
});

// Reset demo requests (Admin)
api.MapPost("/requests/reset", (HttpRequest req, DatabaseService db, AuthService auth) =>
{
    if (!auth.IsRequestAuthorized(req))
    {
        return Results.Json(new { error = "Admin authentication required." }, statusCode: StatusCodes.Status401Unauthorized);
    }

    if (!demoEnabled)
    {
        return Results.Json(new { error = "Demo reset is disabled." }, statusCode: StatusCodes.Status403Forbidden);
    }

    db.ResetDemoRequests();
    return Results.Ok(db.GetRequests(null, "All", "All"));
});

app.Run();
