using System.Net.Mail;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;

var builder = WebApplication.CreateBuilder(args);

// ===== دعم ترويسات البروكسي (مهم عند النشر على الاستضافات السحابية) =====
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    options.KnownNetworks.Clear();
    options.KnownProxies.Clear();
});

// ===== تسجيل الدخول بملف تعريف ارتباط (Cookie) =====
builder.Services
    .AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(options =>
    {
        options.Cookie.HttpOnly = true;                  // لا يقرأه JavaScript
        options.Cookie.SameSite = SameSiteMode.Lax;      // مناسب للتنقل عبر الروابط والمتصفحات
        options.Cookie.SecurePolicy = builder.Environment.IsDevelopment()
            ? CookieSecurePolicy.SameAsRequest
            : CookieSecurePolicy.Always;
        options.ExpireTimeSpan = TimeSpan.FromHours(8);
        options.SlidingExpiration = true;
    });
builder.Services.AddAuthorization();

// ===== الحد من المحاولات المتكررة (يُحسب لكل جهاز على حدة) =====
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    static string GetClientIp(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString() ?? "unknown";

    // تسجيل الدخول وإنشاء الحساب: 10 محاولات في الدقيقة
    options.AddPolicy("auth", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            "auth:" + GetClientIp(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 10,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));

    // الطلبات ونموذج التواصل: 5 في الدقيقة
    options.AddPolicy("forms", context =>
        RateLimitPartition.GetFixedWindowLimiter(
            "forms:" + GetClientIp(context),
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = 5,
                Window = TimeSpan.FromMinutes(1),
                QueueLimit = 0
            }));
});

builder.Services.AddSingleton<UserStore>();
builder.Services.AddSingleton<FileLog>();

var app = builder.Build();

app.UseForwardedHeaders();
app.UseDefaultFiles();
app.UseStaticFiles();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

string ResolveDataPath(string fileName) =>
    Path.Combine(app.Environment.ContentRootPath, fileName);

// ===== قائمة الخدمات المسموح طلبها =====
var serviceCatalog = new Dictionary<string, string>
{
    ["web"] = "تصميم وبرمجة صفحات الويب",
    ["mobile"] = "تطبيقات الجوال",
    ["custom"] = "برمجيات وأنظمة مخصصة",
    ["store"] = "المتاجر الإلكترونية",
    ["dashboard"] = "لوحات التحكم والتقارير",
    ["support"] = "الصيانة والدعم الفني"
};

// ===== طلب خدمة: يُحفظ في orders.txt ويظهر في الطرفية =====
app.MapPost("/api/orders", async (OrderRequest req, HttpContext context, FileLog fileLog) =>
{
    var service = req.Service ?? "";
    var name = req.Name?.Trim() ?? "";
    var phone = req.Phone?.Trim() ?? "";
    var notes = req.Notes?.Trim() ?? "";

    if (!serviceCatalog.TryGetValue(service, out var serviceName))
        return Results.BadRequest(new { message = "الخدمة المطلوبة غير معروفة." });

    if (name.Length is < 2 or > 80)
        return Results.BadRequest(new { message = "من فضلك أدخل اسماً صحيحاً." });

    if (!Check.IsValidPhone(phone))
        return Results.BadRequest(new { message = "من فضلك أدخل رقم هاتف صحيحاً (7 إلى 15 رقماً)." });

    if (notes.Length > 1000)
        return Results.BadRequest(new { message = "الملاحظات طويلة جداً." });

    var email = context.User.FindFirst(ClaimTypes.Email)?.Value;

    var order = new
    {
        id = Guid.NewGuid().ToString("N")[..8],
        date = DateTime.UtcNow,
        service = serviceName,
        name,
        phone,
        email,
        notes
    };

    await fileLog.AppendLineAsync(ResolveDataPath("orders.txt"), JsonSerializer.Serialize(order));
    app.Logger.LogInformation("طلب جديد: {Service} | {Name} | {Phone}", serviceName, name, phone);

    return Results.Ok(new { message = "تم استلام طلبك بنجاح، سنتواصل معك على رقمك قريباً." });
}).RequireRateLimiting("forms");

// ===== نموذج التواصل =====
app.MapPost("/api/contact", async (ContactForm form, FileLog fileLog) =>
{
    var name = form.Name?.Trim() ?? "";
    var email = form.Email?.Trim() ?? "";
    var message = form.Message?.Trim() ?? "";

    if (name.Length is < 2 or > 80)
        return Results.BadRequest(new { message = "من فضلك أدخل اسماً صحيحاً." });

    if (!Check.IsValidEmail(email))
        return Results.BadRequest(new { message = "من فضلك أدخل بريداً إلكترونياً صحيحاً." });

    if (message.Length is < 5 or > 2000)
        return Results.BadRequest(new { message = "الرسالة قصيرة جداً أو طويلة جداً." });

    var line = JsonSerializer.Serialize(new { date = DateTime.UtcNow, name, email, message });
    await fileLog.AppendLineAsync(ResolveDataPath("messages.txt"), line);

    return Results.Ok(new { message = "تم إرسال رسالتك بنجاح، شكراً لك!" });
}).RequireRateLimiting("forms");

// ===== إنشاء حساب جديد =====
app.MapPost("/api/register", (RegisterRequest req, UserStore users) =>
{
    var name = req.Name?.Trim() ?? "";
    var email = Check.NormalizeEmail(req.Email);
    var password = req.Password ?? "";

    if (name.Length is < 2 or > 60)
        return Results.BadRequest(new { message = "من فضلك أدخل اسمك (من حرفين إلى 60 حرفاً)." });

    if (!Check.IsValidEmail(email))
        return Results.BadRequest(new { message = "من فضلك أدخل بريداً إلكترونياً صحيحاً." });

    if (password.Length < 8)
        return Results.BadRequest(new { message = "كلمة المرور يجب ألا تقل عن 8 أحرف." });

    if (password.Length > 128)
        return Results.BadRequest(new { message = "كلمة المرور طويلة جداً." });

    if (!users.TryAdd(email, password, name))
        return Results.Conflict(new { message = "هذا البريد مسجّل مسبقاً، جرّب تسجيل الدخول." });

    return Results.Ok(new { message = "تم إنشاء حسابك بنجاح، يمكنك تسجيل الدخول الآن." });
}).RequireRateLimiting("auth");

// ===== تسجيل الدخول =====
app.MapPost("/api/login", async (AuthRequest req, UserStore users, HttpContext context) =>
{
    var email = Check.NormalizeEmail(req.Email);
    var password = req.Password ?? "";

    if (password.Length > 128 || !users.Verify(email, password))
        return Results.Json(
            new { message = "البريد الإلكتروني أو كلمة المرور غير صحيحة." },
            statusCode: StatusCodes.Status401Unauthorized);

    var displayName = users.DisplayName(email);

    var identity = new ClaimsIdentity(
        new[]
        {
            new Claim(ClaimTypes.Name, displayName),
            new Claim(ClaimTypes.Email, email)
        },
        CookieAuthenticationDefaults.AuthenticationScheme);

    await context.SignInAsync(
        CookieAuthenticationDefaults.AuthenticationScheme,
        new ClaimsPrincipal(identity));

    return Results.Ok(new { message = "تم تسجيل الدخول بنجاح.", name = displayName, email });
}).RequireRateLimiting("auth");

// ===== من أنا؟ (لمعرفة هل المستخدم مسجّل دخول) =====
app.MapGet("/api/me", (HttpContext context) =>
{
    var isLoggedIn = context.User.Identity?.IsAuthenticated == true;
    return Results.Ok(new
    {
        loggedIn = isLoggedIn,
        name = isLoggedIn ? context.User.Identity!.Name : null,
        email = isLoggedIn ? context.User.FindFirst(ClaimTypes.Email)?.Value : null
    });
});

// ===== تسجيل الخروج =====
app.MapPost("/api/logout", async (HttpContext context) =>
{
    await context.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Ok(new { message = "تم تسجيل الخروج." });
});

app.Run();

// ====================== الأنواع المساعدة ======================

record OrderRequest(string? Service, string? Name, string? Phone, string? Notes);

record ContactForm(string? Name, string? Email, string? Message);

record RegisterRequest(string? Name, string? Email, string? Password);

record AuthRequest(string? Email, string? Password);

// الاسم اختياري حتى تبقى الحسابات القديمة (بدون اسم) تعمل
record UserRecord(string Email, string Salt, string Hash, string? Name = null);

// دوال التحقق من المدخلات
static class Check
{
    public static string NormalizeEmail(string? email) => (email ?? "").Trim().ToLowerInvariant();

    public static bool IsValidEmail(string email) =>
        email.Length is > 3 and <= 254
        && MailAddress.TryCreate(email, out var parsed)
        && parsed.Address == email;

    public static bool IsValidPhone(string phone)
    {
        if (phone.Length is < 7 or > 20)
            return false;

        if (!phone.All(c => char.IsDigit(c) || c is '+' or ' ' or '-' or '(' or ')'))
            return false;

        var digits = phone.Count(char.IsDigit);
        return digits is >= 7 and <= 15;
    }
}

// يكتب الأسطر في الملفات واحداً بعد الآخر حتى لا تتعارض الطلبات المتزامنة
class FileLog
{
    private readonly SemaphoreSlim _gate = new(1, 1);

    public async Task AppendLineAsync(string path, string line)
    {
        await _gate.WaitAsync();
        try
        {
            var dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir))
                Directory.CreateDirectory(dir);

            await File.AppendAllTextAsync(path, line + Environment.NewLine);
        }
        finally
        {
            _gate.Release();
        }
    }
}

// يحفظ المستخدمين في ملف users.json.
// كلمات المرور لا تُحفظ نصاً أبداً، بل تُحفظ مشفّرة (PBKDF2) مع قيمة عشوائية (Salt) لكل مستخدم.
class UserStore
{
    private readonly string _filePath;
    private const int Iterations = 210_000;

    private readonly object _lock = new();
    private readonly List<UserRecord> _users;

    public UserStore(IWebHostEnvironment env)
    {
        _filePath = Path.Combine(env.ContentRootPath, "users.json");
        _users = File.Exists(_filePath)
            ? JsonSerializer.Deserialize<List<UserRecord>>(File.ReadAllText(_filePath)) ?? new()
            : new();
    }

    public bool TryAdd(string email, string password, string name)
    {
        lock (_lock)
        {
            if (_users.Any(u => u.Email == email))
                return false;

            var salt = RandomNumberGenerator.GetBytes(16);
            var hash = ComputeHash(password, salt);

            _users.Add(new UserRecord(email, Convert.ToBase64String(salt), Convert.ToBase64String(hash), name));
            File.WriteAllText(_filePath, JsonSerializer.Serialize(_users));
            return true;
        }
    }

    public bool Verify(string email, string password)
    {
        UserRecord? user;
        lock (_lock)
        {
            user = _users.FirstOrDefault(u => u.Email == email);
        }

        // نحسب التشفير حتى لو لم يوجد المستخدم، لكي لا يُعرف من زمن الاستجابة هل البريد مسجّل
        if (user is null)
        {
            ComputeHash(password, new byte[16]);
            return false;
        }

        var expected = Convert.FromBase64String(user.Hash);
        var actual = ComputeHash(password, Convert.FromBase64String(user.Salt));
        return CryptographicOperations.FixedTimeEquals(expected, actual);
    }

    // الاسم الذي يُعرض في رسالة الترحيب (للحسابات القديمة بلا اسم نستخدم بداية البريد)
    public string DisplayName(string email)
    {
        lock (_lock)
        {
            var user = _users.FirstOrDefault(u => u.Email == email);
            return string.IsNullOrWhiteSpace(user?.Name) ? email.Split('@')[0] : user.Name;
        }
    }

    private static byte[] ComputeHash(string password, byte[] salt) =>
        Rfc2898DeriveBytes.Pbkdf2(password, salt, Iterations, HashAlgorithmName.SHA256, 32);
}