using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Http.Features;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(o => o.Limits.MaxRequestBodySize = 210L * 1024 * 1024);
builder.Services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = 210L * 1024 * 1024);
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "CoachZiad.Session";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
        o.ExpireTimeSpan = TimeSpan.FromHours(12);
        o.SlidingExpiration = true;
        o.Events.OnRedirectToLogin = c => { c.Response.StatusCode = 401; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = c => { c.Response.StatusCode = 403; return Task.CompletedTask; };
    });
builder.Services.AddAuthorization();

var app = builder.Build();
var dataDirectory = Path.Combine(app.Environment.ContentRootPath, "data");
var uploadDirectory = Path.Combine(app.Environment.WebRootPath ?? "wwwroot", "uploads");
Directory.CreateDirectory(uploadDirectory);
var store = new JsonStore(Path.Combine(dataDirectory, "gym-data.json"));
await store.InitializeAsync(
    Environment.GetEnvironmentVariable("ADMIN_USERNAME") ?? "admin",
    Environment.GetEnvironmentVariable("ADMIN_PASSWORD") ?? "Coach@12345");

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

app.MapPost("/api/login", async (LoginRequest request, HttpContext context) =>
{
    if (string.IsNullOrWhiteSpace(request.Username) || string.IsNullOrWhiteSpace(request.Password))
        return Results.BadRequest(new { message = "اكتب اسم المستخدم وكلمة المرور." });
    var user = await store.FindByUsernameAsync(request.Username.Trim());
    if (user is null || !PasswordUtil.Verify(request.Password, user.PasswordSalt, user.PasswordHash))
        return Results.Unauthorized();
    if (user.Role != "Admin" && (!user.Enabled || user.RemainingSessions <= 0 ||
        (user.SubscriptionEndUtc.HasValue && user.SubscriptionEndUtc.Value <= DateTime.UtcNow)))
        return Results.Json(new { message = "اشتراكك منتهي أو الحساب موقوف. تواصل مع المدرب للتجديد." }, statusCode: 403);

    var claims = new List<Claim>
    {
        new(ClaimTypes.NameIdentifier, user.Id),
        new(ClaimTypes.Name, user.Username),
        new(ClaimTypes.Role, user.Role)
    };
    await context.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme)));
    return Results.Ok(new { role = user.Role, name = user.Name });
});
app.MapPost("/api/logout", async (HttpContext c) =>
{
    await c.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok(new { message = "تم تسجيل الخروج." });
});
app.MapGet("/api/me", async (ClaimsPrincipal p) =>
{
    var u = await store.FindByIdAsync(p.FindFirstValue(ClaimTypes.NameIdentifier)!);
    if (u is null) return Results.Unauthorized();
    if (u.Role != "Admin" && (!u.Enabled || u.RemainingSessions <= 0 ||
        (u.SubscriptionEndUtc.HasValue && u.SubscriptionEndUtc.Value <= DateTime.UtcNow)))
        return Results.Json(new { message = "الاشتراك غير نشط." }, statusCode: 403);
    return Results.Ok(new { u.Id, u.Name, u.Username, u.Role, u.RemainingSessions,
        subscriptionEnd = u.SubscriptionEndUtc, u.Enabled });
}).RequireAuthorization();

app.MapGet("/api/admin/clients", async () =>
    Results.Ok(await store.GetClientsAsync())).RequireAuthorization(p => p.RequireRole("Admin"));
app.MapPost("/api/admin/clients", async (NewClientRequest r) =>
{
    if (string.IsNullOrWhiteSpace(r.Name) || string.IsNullOrWhiteSpace(r.Username) ||
        string.IsNullOrWhiteSpace(r.Password) || r.Password.Length < 8 || r.Sessions < 1)
        return Results.BadRequest(new { message = "راجع البيانات: كلمة المرور 8 أحرف على الأقل وعدد الحصص أكبر من صفر." });
    try { return Results.Ok(new { message = "تمت إضافة العميل.", client = await store.AddClientAsync(r) }); }
    catch (InvalidOperationException e) { return Results.Conflict(new { message = e.Message }); }
}).RequireAuthorization(p => p.RequireRole("Admin"));
app.MapPost("/api/admin/clients/{id}/attendance", async (string id) =>
    await store.UseSessionAsync(id) ? Results.Ok(new { message = "تم تسجيل الحضور وخصم حصة." }) :
    Results.BadRequest(new { message = "تعذر خصم الحصة. راجع حالة العميل وعدد الحصص." })
).RequireAuthorization(p => p.RequireRole("Admin"));
app.MapPost("/api/admin/clients/{id}/renew", async (string id, RenewRequest r) =>
{
    if (r.Sessions < 1) return Results.BadRequest(new { message = "عدد الحصص لازم يكون أكبر من صفر." });
    return await store.RenewAsync(id, r.Sessions, r.EndDate) ? Results.Ok(new { message = "تم تجديد الاشتراك." }) : Results.NotFound();
}).RequireAuthorization(p => p.RequireRole("Admin"));
app.MapPost("/api/admin/clients/{id}/toggle", async (string id) =>
{
    var enabled = await store.ToggleAsync(id);
    return enabled is null ? Results.NotFound() : Results.Ok(new { enabled });
}).RequireAuthorization(p => p.RequireRole("Admin"));

app.MapGet("/api/me/profile", async (ClaimsPrincipal p) =>
{
    var id = p.FindFirstValue(ClaimTypes.NameIdentifier)!;
    var u = await store.FindByIdAsync(id);
    return u is null ? Results.Unauthorized() : Results.Ok(u.Profile);
}).RequireAuthorization(p => p.RequireRole("Client"));
app.MapPut("/api/me/profile", async (ClaimsPrincipal p, ClientProfile profile) =>
{
    if (profile.Age is < 14 or > 100 || profile.HeightCm is < 100 or > 250 ||
        profile.WeightKg is < 25 or > 350 || string.IsNullOrWhiteSpace(profile.Goal))
        return Results.BadRequest(new { message = "راجع السن والطول والوزن والهدف." });
    var ok = await store.SaveProfileAsync(p.FindFirstValue(ClaimTypes.NameIdentifier)!, profile);
    return ok ? Results.Ok(new { message = "تم حفظ بياناتك." }) : Results.NotFound();
}).RequireAuthorization(p => p.RequireRole("Client"));
app.MapGet("/api/me/nutrition", async (ClaimsPrincipal p) =>
    Results.Ok(await store.GetNutritionAsync(p.FindFirstValue(ClaimTypes.NameIdentifier)!))
).RequireAuthorization(p => p.RequireRole("Client"));
app.MapGet("/api/me/videos", async (ClaimsPrincipal p) =>
    Results.Ok(await store.GetVideosAsync(p.FindFirstValue(ClaimTypes.NameIdentifier)!))
).RequireAuthorization(p => p.RequireRole("Client"));

app.MapPost("/api/admin/clients/{id}/nutrition", async (string id, NutritionRequest r) =>
    string.IsNullOrWhiteSpace(r.Plan) ? Results.BadRequest(new { message = "اكتب النظام الغذائي أولاً." }) :
    await store.SaveNutritionAsync(id, r.Plan) ? Results.Ok(new { message = "تم حفظ النظام الغذائي." }) : Results.NotFound()
).RequireAuthorization(p => p.RequireRole("Admin"));

app.MapPost("/api/admin/clients/{id}/videos", async (string id, HttpRequest request) =>
{
    if (!request.HasFormContentType) return Results.BadRequest(new { message = "ارفع ملف فيديو من النموذج." });
    var form = await request.ReadFormAsync();
    var title = form["title"].ToString().Trim();
    var file = form.Files.GetFile("file");
    if (string.IsNullOrWhiteSpace(title) || file is null || file.Length == 0)
        return Results.BadRequest(new { message = "اكتب اسم الفيديو واختار ملف." });
    if (file.Length > 200L * 1024 * 1024)
        return Results.BadRequest(new { message = "الحد الأقصى لحجم الفيديو 200 ميجابايت." });
    var ext = Path.GetExtension(file.FileName).ToLowerInvariant();
    var allowed = new[] { ".mp4", ".webm", ".mov", ".m4v" };
    if (!allowed.Contains(ext)) return Results.BadRequest(new { message = "الصيغ المسموحة: MP4 وWEBM وMOV وM4V." });
    if (!await store.ClientExistsAsync(id)) return Results.NotFound();
    var clientFolder = Path.Combine(uploadDirectory, id);
    Directory.CreateDirectory(clientFolder);
    var fileName = $"{Guid.NewGuid():N}{ext}";
    var fullPath = Path.Combine(clientFolder, fileName);
    await using (var stream = File.Create(fullPath)) await file.CopyToAsync(stream);
    var url = $"/uploads/{id}/{fileName}";
    await store.AddVideoAsync(id, title, url);
    return Results.Ok(new { message = "تم رفع الفيديو وإضافته للعميل." });
}).DisableAntiforgery().RequireAuthorization(p => p.RequireRole("Admin"));

app.MapDelete("/api/admin/videos/{id}", async (string id) =>
{
    var path = await store.DeleteVideoAsync(id);
    if (path is null) return Results.NotFound();
    var full = Path.Combine(app.Environment.WebRootPath ?? "wwwroot", path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar));
    if (File.Exists(full)) File.Delete(full);
    return Results.Ok(new { message = "تم حذف الفيديو." });
}).RequireAuthorization(p => p.RequireRole("Admin"));

app.Run();

record LoginRequest(string Username, string Password);
record NewClientRequest(string Name, string Username, string Password, int Sessions, DateTime? EndDate);
record RenewRequest(int Sessions, DateTime? EndDate);
record NutritionRequest(string Plan);

sealed class ClientProfile
{
    public int? Age { get; set; }
    public string? Sex { get; set; }
    public double? HeightCm { get; set; }
    public double? WeightKg { get; set; }
    public string? Activity { get; set; }
    public string? Goal { get; set; }
    public int? TrainingDays { get; set; }
    public string? FoodPreferences { get; set; }
    public string? AvoidFoods { get; set; }
    public string? Notes { get; set; }
}
sealed class GymUser
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "";
    public string Username { get; set; } = "";
    public string PasswordSalt { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public string Role { get; set; } = "Client";
    public int RemainingSessions { get; set; }
    public DateTime? SubscriptionEndUtc { get; set; }
    public bool Enabled { get; set; } = true;
    public ClientProfile Profile { get; set; } = new();
    public string NutritionPlan { get; set; } = "";
}
sealed class GymVideo
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string ClientId { get; set; } = "";
    public string Title { get; set; } = "";
    public string Url { get; set; } = "";
}
sealed class GymData { public List<GymUser> Users { get; set; } = []; public List<GymVideo> Videos { get; set; } = []; }

static class PasswordUtil
{
    public static (string Salt, string Hash) Create(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(password, salt, 150_000, HashAlgorithmName.SHA256, 32);
        return (Convert.ToBase64String(salt), Convert.ToBase64String(hash));
    }
    public static bool Verify(string password, string saltText, string hashText)
    {
        try
        {
            var actual = Rfc2898DeriveBytes.Pbkdf2(password, Convert.FromBase64String(saltText), 150_000, HashAlgorithmName.SHA256, 32);
            return CryptographicOperations.FixedTimeEquals(actual, Convert.FromBase64String(hashText));
        }
        catch { return false; }
    }
}
sealed class JsonStore
{
    private readonly string path;
    private readonly SemaphoreSlim gate = new(1, 1);
    private GymData data = new();
    private readonly JsonSerializerOptions json = new() { WriteIndented = true };
    public JsonStore(string path) => this.path = path;
    public async Task InitializeAsync(string admin, string password)
    {
        await gate.WaitAsync();
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            if (File.Exists(path))
            {
                try { data = JsonSerializer.Deserialize<GymData>(await File.ReadAllTextAsync(path)) ?? new(); }
                catch { data = new(); }
            }
            if (!data.Users.Any(u => u.Role == "Admin"))
            {
                var (salt, hash) = PasswordUtil.Create(password);
                data.Users.Add(new GymUser { Name = "Coach Ziad Tawfik", Username = admin, PasswordSalt = salt, PasswordHash = hash, Role = "Admin", RemainingSessions = int.MaxValue });
                await Save();
            }
        }
        finally { gate.Release(); }
    }
    private async Task Save()
    {
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(data, json));
        File.Move(temp, path, true);
    }
    public async Task<GymUser?> FindByUsernameAsync(string name)
    {
        await gate.WaitAsync(); try { return data.Users.FirstOrDefault(u => string.Equals(u.Username, name, StringComparison.OrdinalIgnoreCase)); } finally { gate.Release(); }
    }
    public async Task<GymUser?> FindByIdAsync(string id)
    {
        await gate.WaitAsync(); try { return data.Users.FirstOrDefault(u => u.Id == id); } finally { gate.Release(); }
    }
    public async Task<bool> ClientExistsAsync(string id)
    {
        await gate.WaitAsync(); try { return data.Users.Any(u => u.Id == id && u.Role == "Client"); } finally { gate.Release(); }
    }
    public async Task<object> GetClientsAsync()
    {
        await gate.WaitAsync();
        try { return data.Users.Where(u => u.Role == "Client").Select(u => new { u.Id, u.Name, u.Username, u.RemainingSessions, subscriptionEnd = u.SubscriptionEndUtc, u.Enabled, u.Profile, u.NutritionPlan }).ToList(); }
        finally { gate.Release(); }
    }
    public async Task<object> AddClientAsync(NewClientRequest r)
    {
        await gate.WaitAsync();
        try
        {
            if (data.Users.Any(u => string.Equals(u.Username, r.Username.Trim(), StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("اسم المستخدم مستخدم بالفعل.");
            var (salt, hash) = PasswordUtil.Create(r.Password);
            var u = new GymUser { Name = r.Name.Trim(), Username = r.Username.Trim(), PasswordSalt = salt, PasswordHash = hash, RemainingSessions = r.Sessions, SubscriptionEndUtc = r.EndDate?.ToUniversalTime() };
            data.Users.Add(u); await Save();
            return new { u.Id, u.Name, u.Username, u.RemainingSessions, subscriptionEnd = u.SubscriptionEndUtc, u.Enabled };
        }
        finally { gate.Release(); }
    }
    public async Task<bool> UseSessionAsync(string id)
    {
        await gate.WaitAsync();
        try
        {
            var u = data.Users.FirstOrDefault(x => x.Id == id && x.Role == "Client");
            if (u is null || !u.Enabled || u.RemainingSessions <= 0 || (u.SubscriptionEndUtc.HasValue && u.SubscriptionEndUtc <= DateTime.UtcNow)) return false;
            u.RemainingSessions--; await Save(); return true;
        }
        finally { gate.Release(); }
    }
    public async Task<bool> RenewAsync(string id, int sessions, DateTime? end)
    {
        await gate.WaitAsync();
        try
        {
            var u = data.Users.FirstOrDefault(x => x.Id == id && x.Role == "Client");
            if (u is null) return false;
            u.RemainingSessions = sessions; u.SubscriptionEndUtc = end?.ToUniversalTime(); u.Enabled = true; await Save(); return true;
        }
        finally { gate.Release(); }
    }
    public async Task<bool?> ToggleAsync(string id)
    {
        await gate.WaitAsync();
        try
        {
            var u = data.Users.FirstOrDefault(x => x.Id == id && x.Role == "Client");
            if (u is null) return null;
            u.Enabled = !u.Enabled; await Save(); return u.Enabled;
        }
        finally { gate.Release(); }
    }
    public async Task<bool> SaveProfileAsync(string id, ClientProfile profile)
    {
        await gate.WaitAsync();
        try { var u = data.Users.FirstOrDefault(x => x.Id == id && x.Role == "Client"); if (u is null) return false; u.Profile = profile; await Save(); return true; }
        finally { gate.Release(); }
    }
    public async Task<bool> SaveNutritionAsync(string id, string plan)
    {
        await gate.WaitAsync();
        try { var u = data.Users.FirstOrDefault(x => x.Id == id && x.Role == "Client"); if (u is null) return false; u.NutritionPlan = plan; await Save(); return true; }
        finally { gate.Release(); }
    }
    public async Task<string> GetNutritionAsync(string id)
    {
        await gate.WaitAsync(); try { return data.Users.FirstOrDefault(x => x.Id == id)?.NutritionPlan ?? ""; } finally { gate.Release(); }
    }
    public async Task<List<GymVideo>> GetVideosAsync(string id)
    {
        await gate.WaitAsync(); try { return data.Videos.Where(v => v.ClientId == id).ToList(); } finally { gate.Release(); }
    }
    public async Task AddVideoAsync(string clientId, string title, string url)
    {
        await gate.WaitAsync();
        try { data.Videos.Add(new GymVideo { ClientId = clientId, Title = title, Url = url }); await Save(); }
        finally { gate.Release(); }
    }
    public async Task<string?> DeleteVideoAsync(string id)
    {
        await gate.WaitAsync();
        try { var v = data.Videos.FirstOrDefault(x => x.Id == id); if (v is null) return null; data.Videos.Remove(v); await Save(); return v.Url; }
        finally { gate.Release(); }
    }
}
