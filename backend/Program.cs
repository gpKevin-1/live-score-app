using Npgsql;
using ScoreBoard.Api.Hubs;
using System;
using System.Collections.Generic;

var builder = WebApplication.CreateBuilder(args);

// Render 會提供 PORT 環境變數，本機開發則維持預設埠號
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrWhiteSpace(port))
{
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");
}

// 取得 Neon 連線字串（優先讀環境變數 DATABASE_URL 或 ConnectionStrings:DefaultConnection）
var rawConnString =
    Environment.GetEnvironmentVariable("DATABASE_URL")
    ?? builder.Configuration.GetConnectionString("DefaultConnection");

var normalizedConn = NormalizePostgresConnectionString(rawConnString ?? "");
if (!string.IsNullOrWhiteSpace(normalizedConn))
{
    builder.Services.AddSingleton(_ => new NpgsqlDataSourceBuilder(normalizedConn).Build());
}

// 1. 加入 CORS 政策，允許本機 Vue、Vercel 網域與額外設定的 FRONTEND_ORIGIN
var explicitOrigins = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
{
    "http://localhost:5173",
    "https://live-score-app-blue.vercel.app",
    "https://live-score-ac3wbnzmk-gp-a2a9.vercel.app"
};

var extraOrigins = Environment.GetEnvironmentVariable("FRONTEND_ORIGIN");
if (!string.IsNullOrWhiteSpace(extraOrigins))
{
    foreach (var origin in extraOrigins.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
    {
        explicitOrigins.Add(origin.TrimEnd('/'));
    }
}

builder.Services.AddCors(options =>
{
    options.AddPolicy("AllowVueApp", policy =>
    {
        policy.SetIsOriginAllowed(origin =>
        {
            if (string.IsNullOrWhiteSpace(origin)) return false;

            var trimmedOrigin = origin.TrimEnd('/');
            if (explicitOrigins.Contains(trimmedOrigin)) return true;

            if (Uri.TryCreate(trimmedOrigin, UriKind.Absolute, out var uri))
            {
                return uri.Host.Equals("live-score-app-blue.vercel.app", StringComparison.OrdinalIgnoreCase)
                    || uri.Host.EndsWith(".vercel.app", StringComparison.OrdinalIgnoreCase);
            }

            return false;
        })
              .AllowAnyHeader()
              .AllowAnyMethod()
              .AllowCredentials();
    });
});

// 2. 註冊 SignalR 服務
builder.Services.AddSignalR();

// 3. OpenAPI / Controller 服務
builder.Services.AddOpenApi();
builder.Services.AddControllers();

var app = builder.Build();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

// 僅在本機開發且未設定 Render PORT 時啟用 HTTPS 轉址
if (string.IsNullOrWhiteSpace(port) && app.Environment.IsDevelopment())
{
    app.UseHttpsRedirection();
}

// 4. 套用 CORS 政策
app.UseCors("AllowVueApp");

app.UseRouting();

// 5. 對應 SignalR Hub 端點
app.MapHub<ScoreHub>("/scoreHub");

app.MapControllers();

app.Run();

// 支援將 postgresql://user:pass@host/db?sslmode=require 轉成 Npgsql 接受的格式
static string NormalizePostgresConnectionString(string conn)
{
    if (string.IsNullOrWhiteSpace(conn)) return string.Empty;
    if (!conn.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase) &&
        !conn.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase))
    {
        return conn;
    }

    var uri = new Uri(conn);
    var userInfo = uri.UserInfo.Split(':', 2);
    var username = Uri.UnescapeDataString(userInfo[0]);
    var password = userInfo.Length > 1 ? Uri.UnescapeDataString(userInfo[1]) : "";
    var database = uri.AbsolutePath.TrimStart('/');
    var npgsqlPort = uri.Port > 0 ? uri.Port : 5432;

    var sslMode = "Require";
    var query = uri.Query.TrimStart('?');
    if (!string.IsNullOrWhiteSpace(query))
    {
        foreach (var pair in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            var kv = pair.Split('=', 2);
            if (kv.Length == 2 && kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase))
            {
                var rawMode = Uri.UnescapeDataString(kv[1]).ToLowerInvariant();
                sslMode = rawMode switch
                {
                    "disable" => "Disable",
                    "allow" => "Allow",
                    "prefer" => "Prefer",
                    "require" => "Require",
                    "verify-ca" => "VerifyCA",
                    "verify-full" => "VerifyFull",
                    _ => "Require"
                };
            }
        }
    }

    return $"Host={uri.Host};Port={npgsqlPort};Database={database};Username={username};Password={password};SSL Mode={sslMode}";
}