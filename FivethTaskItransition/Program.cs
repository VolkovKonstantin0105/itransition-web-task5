using System.Net;
using System.Security.Cryptography;
using System.Text;
using FivethTaskItransition.Service;
using Microsoft.EntityFrameworkCore;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);

var rawConnection =
    GetNonEmpty(Environment.GetEnvironmentVariable("DATABASE_URL"))
    ?? GetNonEmpty(builder.Configuration["DATABASE_URL"])
    ?? GetNonEmpty(builder.Configuration.GetConnectionString("DefaultConnection"))
    ?? throw new InvalidOperationException("Не найдена строка подключения к БД");

var connection = NormalizeConnectionString(rawConnection);

// 
var csb = new NpgsqlConnectionStringBuilder(connection);

Console.WriteLine("========== DATABASE DEBUG ==========");
Console.WriteLine($"Host: {csb.Host}");
Console.WriteLine($"Port: {csb.Port}");
Console.WriteLine($"Database: {csb.Database}");
Console.WriteLine($"Username: {csb.Username}");
Console.WriteLine("====================================");

// 

builder.Services.AddDbContext<ApplicationContext>(options =>
    options.UseNpgsql(connection));

builder.Services.AddSingleton<EmailVerificationQueue>();
builder.Services.AddHostedService<EmailSenderWorker>();

var app = builder.Build();

// 
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationContext>();
    db.Database.Migrate();
}

app.Use(async (context, next) =>
{
    try
    {
        await next();
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Unhandled exception on {Path}", context.Request.Path);

        if (context.Response.HasStarted)
            throw;

        context.Response.Clear();
        context.Response.StatusCode = StatusCodes.Status500InternalServerError;
        context.Response.ContentType = "text/plain; charset=utf-8";
        await context.Response.WriteAsync(ex.ToString());
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();

string contentRoot = builder.Environment.ContentRootPath;
string usersPagePath = Path.Combine(contentRoot, "Style", "admin_page.html");
string loginPagePath = Path.Combine(contentRoot, "Style", "login_page.html");
string registerPagePath = Path.Combine(contentRoot, "Style", "register_page.html");

app.Use(async (context, next) =>
{
    string path = context.Request.Path.Value?.ToLowerInvariant() ?? "/";

    if (path == "/" || path == "/register" || path == "/verify-email" || path == "/forgot-password")
    {
        await next();
        return;
    }

    if (!context.Request.Cookies.TryGetValue("uid", out var uidRaw) ||
        !int.TryParse(uidRaw, out int uid))
    {
        if (path.StartsWith("/api/"))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        context.Response.Redirect("/");
        return;
    }

    var db = context.RequestServices.GetRequiredService<ApplicationContext>();
    var user = await db.Users.FirstOrDefaultAsync(u => u.id == uid);

    if (user == null || user.status == Status.Blocked)
    {
        context.Response.Cookies.Delete("uid");

        if (path.StartsWith("/api/"))
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }

        context.Response.Redirect("/");
        return;
    }

    user.last_active_at = DateTime.UtcNow;
    await db.SaveChangesAsync();

    context.Items["CurrentUser"] = user;

    await next();
});

app.MapGet("/", async (HttpContext context) =>
{
    await LoadPage(context, loginPagePath, "", "");
});

app.MapPost("/", async (HttpContext context, ApplicationContext db, EmailVerificationQueue emailQueue) =>
{
    await LogicAuthorization(context, db, emailQueue);
});

app.MapGet("/register", async (HttpContext context) =>
{
    await LoadPage(context, registerPagePath, "", "");
});

app.MapPost("/register", async (HttpContext context, ApplicationContext db, EmailVerificationQueue emailQueue) =>
{
    return await CreateUser(context, db, emailQueue);
});

app.MapGet("/verify-email", async (HttpContext context, ApplicationContext db) =>
{
    string token = context.Request.Query["token"].ToString();

    if (string.IsNullOrWhiteSpace(token))
    {
        await LoadPage(context, loginPagePath, "Некорректная ссылка", "");
        return;
    }

    var user = await db.Users.FirstOrDefaultAsync(u => u.verification_token == token);

    if (user == null)
    {
        await LoadPage(context, loginPagePath, "Ссылка подтверждения недействительна", "");
        return;
    }

    if (user.status == Status.Unverified)
    {
        user.status = Status.Active;
    }
    else if (user.status == Status.Blocked &&
             user.status_before_block == Status.Unverified)
    {
        user.status_before_block = Status.Active;
    }

    user.verification_token = null;

    await db.SaveChangesAsync();

    await LoadPage(context, loginPagePath, "", "E-mail подтвержден");
});

app.MapGet("/forgot-password", async (HttpContext context) =>
{
    await LoadPage(context, loginPagePath, "", "Чтобы восстановить пароль обратитесь к админу");
});

app.MapPost("/logout", (HttpContext context) =>
{
    context.Response.Cookies.Delete("uid");
    return Results.Redirect("/");
});

app.MapGet("/users", async (HttpContext context) =>
{
    string statusMessage = context.Request.Query["msg"].ToString();
    string errorMessage = context.Request.Query["err"].ToString();

    await LoadPage(context, usersPagePath, errorMessage, statusMessage);
});

app.MapPost("/users", async (HttpContext context, ApplicationContext db) =>
{
    return await LogicAdminPage(context, db);
});

app.MapGet("/api/users", async (ApplicationContext db) =>
{
    return await LoadUsersFromDataBase(db);
});

app.Run();

async Task<IResult> CreateUser(
    HttpContext context,
    ApplicationContext db,
    EmailVerificationQueue emailQueue)
{
    var form = await context.Request.ReadFormAsync();
    var action = form["action"].ToString();

    if (action != "new_register")
        return Results.Redirect("/register");

    var uName = form["input_name"].ToString().Trim();
    var uEmail = form["input_email"].ToString().Trim().ToLowerInvariant();
    var password = form["input_password"].ToString();

    if (string.IsNullOrEmpty(uName) ||
        string.IsNullOrEmpty(uEmail) ||
        string.IsNullOrEmpty(password))
    {
        await LoadPage(context, registerPagePath, "Все поля должны быть заполнены", "");
        return Results.Empty;
    }

    string token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));

    var user = new User
    {
        name = uName,
        email = uEmail,
        password_hash = HashPassword(password),
        created_at = DateTime.UtcNow,
        last_active_at = DateTime.UtcNow,
        status = Status.Unverified,
        verification_token = token
    };

    try
    {
        db.Users.Add(user);
        await db.SaveChangesAsync();
    }
    catch (DbUpdateException ex) when (
        ex.InnerException is PostgresException pg &&
        pg.SqlState == "23505")
    {
        await LoadPage(context, registerPagePath,
            "Пользователь с таким e-mail уже существует", "");

        return Results.Empty;
    }

    string verifyUrl =
        $"{context.Request.Scheme}://{context.Request.Host}/verify-email?token={Uri.EscapeDataString(token)}";

    emailQueue.Enqueue(new VerificationEmailJob(uEmail, uName, verifyUrl));

    await LoadPage(context, loginPagePath, "", "Регистрация прошла успешно");

    return Results.Empty;
}

async Task LoadPage(
    HttpContext context,
    string path,
    string errorText,
    string infoText)
{
    var response = context.Response;
    response.ContentType = "text/html; charset=utf-8";

    if (File.Exists(path))
    {
        string html = await File.ReadAllTextAsync(path);
        html = html.Replace("{{ERROR}}", WebUtility.HtmlEncode(errorText ?? ""));
        html = html.Replace("{{INFO}}", WebUtility.HtmlEncode(infoText ?? ""));

        await response.WriteAsync(html);
    }
    else
    {
        response.StatusCode = StatusCodes.Status500InternalServerError;
        await response.WriteAsync($"Template not found: {path}");
    }
}

async Task<IResult> LogicAdminPage(HttpContext context, ApplicationContext db)
{
    var form = await context.Request.ReadFormAsync();
    var action = form["action"].ToString();

    var ids = form["ids"]
        .Select(s => int.TryParse(s, out var id) ? id : 0)
        .Where(id => id > 0)
        .Distinct()
        .ToList();

    var currentUser = context.Items["CurrentUser"] as User;

    if (action == "delete_unverified")
    {
        var unverified = await db.Users
            .Where(u => u.status == Status.Unverified)
            .ToListAsync();

        int count = unverified.Count;

        bool selfDeleted = currentUser != null &&
                           unverified.Any(u => u.id == currentUser.id);

        db.Users.RemoveRange(unverified);
        await db.SaveChangesAsync();

        if (selfDeleted)
        {
            context.Response.Cookies.Delete("uid");
            return Results.Redirect("/");
        }

        return Results.Redirect(
            $"/users?msg={Uri.EscapeDataString($"Удалено неподтвержденных пользователей: {count}")}");
    }

    if (ids.Count == 0)
    {
        return Results.Redirect(
            $"/users?err={Uri.EscapeDataString("Не выбрано ни одного пользователя.")}");
    }

    var users = await db.Users
        .Where(u => ids.Contains(u.id))
        .ToListAsync();

    if (action == "delete")
    {
        bool selfDeleted = currentUser != null &&
                           users.Any(u => u.id == currentUser.id);

        db.Users.RemoveRange(users);
        await db.SaveChangesAsync();

        if (selfDeleted)
        {
            context.Response.Cookies.Delete("uid");
            return Results.Redirect("/");
        }

        return Results.Redirect(
            $"/users?msg={Uri.EscapeDataString($"Удалено пользователей: {users.Count}")}");
    }

    if (action == "block")
    {
        bool selfBlocked = currentUser != null &&
                           users.Any(u => u.id == currentUser.id);

        foreach (var user in users)
        {
            if (user.status != Status.Blocked)
            {
                user.status_before_block = user.status;
                user.status = Status.Blocked;
            }
        }

        await db.SaveChangesAsync();

        if (selfBlocked)
        {
            context.Response.Cookies.Delete("uid");
            return Results.Redirect("/");
        }

        return Results.Redirect(
            $"/users?msg={Uri.EscapeDataString($"Заблокировано пользователей: {users.Count}")}");
    }

    if (action == "unblock")
    {
        foreach (var user in users)
        {
            if (user.status == Status.Blocked)
            {
                user.status = user.status_before_block ?? Status.Active;
                user.status_before_block = null;
            }
        }

        await db.SaveChangesAsync();

        return Results.Redirect(
            $"/users?msg={Uri.EscapeDataString($"Разблокировано пользователей: {users.Count}")}");
    }

    return Results.Redirect("/users");
}

async Task<IResult> LoadUsersFromDataBase(ApplicationContext db)
{
    var users = await db.Users
        .OrderByDescending(u => u.last_active_at)
        .Select(u => new
        {
            id = u.id,
            name = u.name,
            email = u.email,
            createdAt = u.created_at,
            lastActive = u.last_active_at,
            status = u.status.ToString().ToLowerInvariant()
        })
        .ToListAsync();

    return Results.Json(users);
}

async Task LogicAuthorization(
    HttpContext context,
    ApplicationContext db,
    EmailVerificationQueue emailQueue)
{
    var request = context.Request;

    try
    {
        var form = await request.ReadFormAsync();
        string action = form["action"].ToString();

        if (action == "register")
        {
            context.Response.Redirect("/register");
            return;
        }

        string email = form["input_email"].ToString().Trim().ToLowerInvariant();
        string password = form["input_password"].ToString();

        bool rememberMe =
            form["remember_me"].ToString() == "on" ||
            form["remember_me"].ToString() == "true";

        if (string.IsNullOrEmpty(email) || string.IsNullOrEmpty(password))
        {
            await LoadPage(context, loginPagePath, "Введите e-mail и пароль", "");
            return;
        }

        string passwordHash = HashPassword(password);

        var user = await db.Users.FirstOrDefaultAsync(
            u => u.email == email && u.password_hash == passwordHash);

        if (user == null)
        {
            await LoadPage(context, loginPagePath, "Неверный e-mail или пароль", "");
            return;
        }

        if (user.status == Status.Blocked)
        {
            await LoadPage(context, loginPagePath,
                "Ваш аккаунт заблокирован, войти не можете", "");

            return;
        }

        user.last_active_at = DateTime.UtcNow;
        await db.SaveChangesAsync();

        var cookieOptions = new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Expires = rememberMe
                ? DateTimeOffset.UtcNow.AddDays(30)
                : null
        };

        context.Response.Cookies.Append("uid", user.id.ToString(), cookieOptions);
        context.Response.Redirect("/users");
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Ошибка при входе");
        await LoadPage(context, loginPagePath,
            "Ошибка при входе, повторите попытку", "");
    }
}

string HashPassword(string password)
{
    return Convert.ToHexString(
        SHA256.HashData(Encoding.UTF8.GetBytes(password)));
}

static string? GetNonEmpty(string? value) =>
    string.IsNullOrWhiteSpace(value) ? null : value.Trim();

static string NormalizeConnectionString(string connection)
{
    if (connection.StartsWith("postgresql://",
            StringComparison.OrdinalIgnoreCase) ||
        connection.StartsWith("postgres://",
            StringComparison.OrdinalIgnoreCase))
    {
        var uri = new Uri(connection);
        var userInfo = uri.UserInfo.Split(':', 2);

        var username = Uri.UnescapeDataString(userInfo[0]);
        var password = userInfo.Length > 1
            ? Uri.UnescapeDataString(userInfo[1])
            : "";

        var database = uri.AbsolutePath.Trim('/');
        var port = uri.Port > 0 ? uri.Port : 5432;

        return $"Host={uri.Host};Port={port};Database={database};Username={username};Password={password};SSL Mode=Require;Trust Server Certificate=true";
    }

    return connection;
}
