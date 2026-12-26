using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.IdentityModel.Tokens;
using Microsoft.OpenApi.Models;
using WadiAlAin.Api.Middleware;
using WadiAlAin.Infrastructure;

var builder = WebApplication.CreateBuilder(args);

// 1. إضافة خدمات البنية التحتية (Infrastructure DI)
builder.Services.AddInfrastructure(builder.Configuration);

// 2. إعداد المصادقة عبر JWT (بدون مفتاح احتياطي ثابت في الكود)
var jwtSettings = builder.Configuration.GetSection("Jwt");
var jwtKeyString = jwtSettings["Key"];
if (string.IsNullOrWhiteSpace(jwtKeyString) || Encoding.UTF8.GetByteCount(jwtKeyString) < 32)
{
    throw new InvalidOperationException("Jwt:Key is missing or shorter than 32 bytes. Configure it via environment variable Jwt__Key.");
}
var key = Encoding.UTF8.GetBytes(jwtKeyString);

builder.Services.AddAuthentication(options =>
{
    options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
    options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
})
.AddJwtBearer(options =>
{
    options.RequireHttpsMetadata = false;
    options.SaveToken = true;
    options.TokenValidationParameters = new TokenValidationParameters
    {
        ValidateIssuerSigningKey = true,
        IssuerSigningKey = new SymmetricSecurityKey(key),
        ValidateIssuer = true,
        ValidIssuer = jwtSettings["Issuer"] ?? "WadiAlAin.Api",
        ValidateAudience = true,
        ValidAudience = jwtSettings["Audience"] ?? "WadiAlAin.App",
        ClockSkew = TimeSpan.Zero
    };
    options.Events = new JwtBearerEvents
    {
        OnMessageReceived = context =>
        {
            var accessToken = context.Request.Query["access_token"];
            var path = context.HttpContext.Request.Path;
            if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/ws/notifications"))
            {
                context.Token = accessToken;
            }
            return Task.CompletedTask;
        },
        OnTokenValidated = async context =>
        {
            // التحقق الحي من أن المستخدم ما زال نشطاً ومزامنة دوره وفرعه الفعليين من قاعدة البيانات
            var validator = context.HttpContext.RequestServices
                .GetRequiredService<WadiAlAin.Infrastructure.Authentication.ActiveUserValidator>();
            var error = await validator.ValidateAndSyncAsync(context.Principal);
            if (error != null)
            {
                context.Fail(error);
            }
        }
    };
});

builder.Services.AddAuthorization(options =>
{
    options.FallbackPolicy = new AuthorizationPolicyBuilder()
        .RequireAuthenticatedUser()
        .Build();
});

// حماية مدمجة في .NET 8 من تخمين كلمات المرور على مسار تسجيل الدخول (20 محاولة / دقيقة لكل IP)
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "application/json; charset=utf-8";
        await context.HttpContext.Response.WriteAsync(
            "{\"success\":false,\"message\":\"تم تجاوز الحد المسموح من محاولات تسجيل الدخول. يرجى المحاولة بعد دقيقة.\"}",
            cancellationToken);
    };
    options.AddPolicy("login", httpContext =>
    {
        var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
        return RateLimitPartition.GetFixedWindowLimiter(ip, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 20,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0,
            AutoReplenishment = true
        });
    });
});

// 3. إعداد CORS مقيّد في الإنتاج (يُسمح بـ AllowAll في التطوير أو عند التفعيل الصريح عبر Cors__AllowAnyOrigin=true)
var allowedOrigins = builder.Configuration.GetSection("Cors:AllowedOrigins").Get<string[]>()?
    .Where(o => !string.IsNullOrWhiteSpace(o))
    .ToArray() ?? Array.Empty<string>();
var allowAnyOrigin = builder.Environment.IsDevelopment() ||
                     builder.Configuration.GetValue<bool>("Cors:AllowAnyOrigin");

builder.Services.AddCors(options =>
{
    options.AddPolicy("AppCors", policy =>
    {
        if (allowedOrigins.Length > 0)
        {
            policy.WithOrigins(allowedOrigins)
                  .AllowAnyMethod()
                  .AllowAnyHeader();
        }
        else if (allowAnyOrigin)
        {
            policy.AllowAnyOrigin()
                  .AllowAnyMethod()
                  .AllowAnyHeader();
        }
        else
        {
            // بدون أصول مصرح بها في الإنتاج: تطبيقات سطح المكتب/الهاتف لا تتأثر بـ CORS بينما تُمنع المواقع المجهولة
            policy.WithOrigins(Array.Empty<string>());
        }
    });
});

builder.Services.AddControllers()
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    });

// 4. إعداد Swagger للتوثيق مع زر Authorize الذي يضيف Bearer تلقائياً
builder.Services.AddEndpointsApiExplorer();
builder.Services.AddSwaggerGen(c =>
{
    c.SwaggerDoc("v1", new OpenApiInfo
    {
        Title = "Wadi Al-Ain Factory Quality API",
        Version = "v1",
        Description = "نظام إدارة الجودة وسلامة الغذاء - مياه وادي العين (Clean Architecture)"
    });

    c.CustomSchemaIds(type => type.FullName?.Replace("+", ".") ?? type.Name);

    c.AddSecurityDefinition("Bearer", new OpenApiSecurityScheme
    {
        Name = "Authorization",
        Type = SecuritySchemeType.Http,
        Scheme = "bearer",
        BearerFormat = "JWT",
        In = ParameterLocation.Header,
        Description = "الصق قيمة الـ JWT token هنا مباشرة (بدون كتابة كلمة Bearer)."
    });

    c.AddSecurityRequirement(new OpenApiSecurityRequirement
    {
        {
            new OpenApiSecurityScheme
            {
                Reference = new OpenApiReference
                {
                    Type = ReferenceType.SecurityScheme,
                    Id = "Bearer"
                }
            },
            Array.Empty<string>()
        }
    });
});

var app = builder.Build();

app.UseGlobalExceptionHandler();

// رؤوس أمان أساسية للاستجابات
app.Use(async (context, next) =>
{
    context.Response.Headers["X-Content-Type-Options"] = "nosniff";
    context.Response.Headers["X-Frame-Options"] = "DENY";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    await next();
});

// تقييد Swagger على بيئة التطوير (أو التفعيل الصريح عبر Swagger__Enabled=true)
if (app.Environment.IsDevelopment() || builder.Configuration.GetValue<bool>("Swagger:Enabled"))
{
    app.UseSwagger();
    app.UseSwaggerUI(c =>
    {
        c.SwaggerEndpoint("/swagger/v1/swagger.json", "Wadi Al-Ain Quality API v1");
        c.RoutePrefix = string.Empty; // فتح Swagger مباشرة في الصفحة الرئيسية
    });
}

app.UseCors("AppCors");

app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.UseWebSockets(new WebSocketOptions
{
    KeepAliveInterval = TimeSpan.FromSeconds(30),
});

app.Use(async (context, next) =>
{
    if (context.Request.Path == "/ws/notifications")
    {
        if (context.User?.Identity?.IsAuthenticated != true)
        {
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            return;
        }
        if (context.WebSockets.IsWebSocketRequest)
        {
            var wsHub = context.RequestServices.GetRequiredService<WadiAlAin.Infrastructure.Services.RealtimeNotificationHub>();
            using var webSocket = await context.WebSockets.AcceptWebSocketAsync();
            await wsHub.HandleWebSocketAsync(context, webSocket);
        }
        else
        {
            context.Response.StatusCode = StatusCodes.Status400BadRequest;
        }
    }
    else
    {
        await next();
    }
});

app.MapControllers();

app.Run();
