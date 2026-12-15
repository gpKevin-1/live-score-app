using Microsoft.AspNetCore.Mvc;
using Npgsql;
using NpgsqlTypes;
using System;
using System.Collections.Generic;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;

namespace BadmintonScoreboard.Api.Controllers;

[ApiController]
[Route("api/matches/timetables")]
public class ScheduleTimetablesController : ControllerBase
{
    private readonly string _connectionString;

    public ScheduleTimetablesController(IConfiguration configuration)
    {
        var rawConnStr = configuration.GetConnectionString("NeonDb")
            ?? configuration["ConnectionStrings:NeonDb"]
            ?? configuration.GetConnectionString("DefaultConnection")
            ?? configuration["ConnectionStrings:DefaultConnection"]
            ?? throw new InvalidOperationException("找不到 ConnectionStrings:NeonDb 或 ConnectionStrings:DefaultConnection 設定");

        _connectionString = NormalizeConnectionString(rawConnStr);
    }

    private static string NormalizeConnectionString(string raw)
    {
        var trimmed = raw.Trim();
        if (!trimmed.StartsWith("postgresql://", StringComparison.OrdinalIgnoreCase) &&
            !trimmed.StartsWith("postgres://", StringComparison.OrdinalIgnoreCase))
        {
            return trimmed;
        }

        if (trimmed.EndsWith("?sslmode", StringComparison.OrdinalIgnoreCase))
        {
            trimmed += "=require";
        }

        var uri = new Uri(trimmed);
        var userInfo = uri.UserInfo.Split(':', 2);
        var username = WebUtility.UrlDecode(userInfo[0]);
        var password = userInfo.Length > 1 ? WebUtility.UrlDecode(userInfo[1]) : string.Empty;
        var database = uri.AbsolutePath.Trim('/');
        var port = uri.Port > 0 ? uri.Port : 5432;

        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = uri.Host,
            Port = port,
            Database = string.IsNullOrWhiteSpace(database) ? "postgres" : database,
            Username = username,
            Password = password,
            SslMode = SslMode.Require
        };

        var query = uri.Query.TrimStart('?');
        if (!string.IsNullOrEmpty(query))
        {
            foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('=', 2);
                if (kv.Length == 2 &&
                    kv[0].Equals("sslmode", StringComparison.OrdinalIgnoreCase) &&
                    kv[1].Equals("disable", StringComparison.OrdinalIgnoreCase))
                {
                    builder.SslMode = SslMode.Disable;
                }
            }
        }

        return builder.ConnectionString;
    }

    private static string EnsureValidJsonObject(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson)) return "{}";
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            return doc.RootElement.ValueKind == JsonValueKind.Object
                ? doc.RootElement.GetRawText()
                : "{}";
        }
        catch
        {
            return "{}";
        }
    }

    private static string EnsureValidJsonArray(string? rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson)) return "[]";
        try
        {
            using var doc = JsonDocument.Parse(rawJson);
            return doc.RootElement.ValueKind == JsonValueKind.Array
                ? doc.RootElement.GetRawText()
                : "[]";
        }
        catch
        {
            return "[]";
        }
    }

    private static JsonElement ParseJsonElement(string rawJson, string fallback)
    {
        var candidate = string.IsNullOrWhiteSpace(rawJson) ? fallback : rawJson;
        try
        {
            using var doc = JsonDocument.Parse(candidate);
            return doc.RootElement.Clone();
        }
        catch
        {
            using var fallbackDoc = JsonDocument.Parse(fallback);
            return fallbackDoc.RootElement.Clone();
        }
    }

    private static List<JsonElement> ParseJsonArrayElements(string rawJson)
    {
        var candidate = string.IsNullOrWhiteSpace(rawJson) ? "[]" : rawJson;
        try
        {
            using var doc = JsonDocument.Parse(candidate);
            if (doc.RootElement.ValueKind != JsonValueKind.Array)
            {
                return new List<JsonElement>();
            }

            var list = new List<JsonElement>();
            foreach (var item in doc.RootElement.EnumerateArray())
            {
                list.Add(item.Clone());
            }
            return list;
        }
        catch
        {
            return new List<JsonElement>();
        }
    }

    private static DateTimeOffset ToDateTimeOffsetSafe(object? raw)
    {
        return raw switch
        {
            DateTimeOffset dto => dto,
            DateTime dt when dt.Kind == DateTimeKind.Utc => new DateTimeOffset(dt),
            DateTime dt when dt.Kind == DateTimeKind.Local => new DateTimeOffset(dt.ToUniversalTime()),
            DateTime dt => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)),
            string s when DateTimeOffset.TryParse(s, out var parsed) => parsed,
            _ => DateTimeOffset.UtcNow
        };
    }

    private async Task EnsureSchemaAsync(NpgsqlConnection conn)
    {
        const string sql = @"
            CREATE TABLE IF NOT EXISTS schedule_timetables (
                timetable_key TEXT PRIMARY KEY,
                category_filter TEXT NOT NULL DEFAULT 'ALL',
                court_count INT NOT NULL DEFAULT 4,
                start_time TEXT NOT NULL DEFAULT '09:00',
                match_duration_min INT NOT NULL DEFAULT 25,
                buffer_min INT NOT NULL DEFAULT 5,
                rest_slots_required INT NOT NULL DEFAULT 1,
                settings_json JSONB NOT NULL DEFAULT '{}'::jsonb,
                rows_json JSONB NOT NULL DEFAULT '[]'::jsonb,
                summary_json JSONB NOT NULL DEFAULT '{}'::jsonb,
                updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
            );
        ";

        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    [HttpGet]
    public async Task<IActionResult> GetTimetable([FromQuery] string? timetableKey = null)
    {
        var key = string.IsNullOrWhiteSpace(timetableKey) ? "ALL" : timetableKey.Trim();

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        const string sql = @"
            SELECT timetable_key, category_filter, court_count, start_time,
                   match_duration_min, buffer_min, rest_slots_required,
                   settings_json::text, rows_json::text, summary_json::text, updated_at
            FROM schedule_timetables
            WHERE timetable_key = @timetable_key
            LIMIT 1;
        ";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("timetable_key", key);

        await using var reader = await cmd.ExecuteReaderAsync();
        if (!await reader.ReadAsync())
        {
            return Ok(new ScheduleTimetableDto
            {
                Exists = false,
                TimetableKey = key,
                CategoryFilter = key.StartsWith("cat_", StringComparison.OrdinalIgnoreCase)
                    ? key[4..]
                    : "ALL",
                Settings = ParseJsonElement("{}", "{}"),
                Rows = new List<JsonElement>(),
                Summary = ParseJsonElement("{}", "{}")
            });
        }

        var settingsJson = EnsureValidJsonObject(reader.IsDBNull(7) ? "{}" : reader.GetString(7));
        var rowsJson = EnsureValidJsonArray(reader.IsDBNull(8) ? "[]" : reader.GetString(8));
        var summaryJson = EnsureValidJsonObject(reader.IsDBNull(9) ? "{}" : reader.GetString(9));
        var updatedAt = ToDateTimeOffsetSafe(reader.IsDBNull(10) ? null : reader.GetValue(10));

        return Ok(new ScheduleTimetableDto
        {
            Exists = true,
            TimetableKey = reader.IsDBNull(0) ? key : reader.GetString(0),
            CategoryFilter = reader.IsDBNull(1) ? "ALL" : reader.GetString(1),
            CourtCount = reader.IsDBNull(2) ? 4 : reader.GetInt32(2),
            StartTime = reader.IsDBNull(3) ? "09:00" : reader.GetString(3),
            MatchDurationMin = reader.IsDBNull(4) ? 25 : reader.GetInt32(4),
            BufferMin = reader.IsDBNull(5) ? 5 : reader.GetInt32(5),
            RestSlotsRequired = reader.IsDBNull(6) ? 1 : reader.GetInt32(6),
            Settings = ParseJsonElement(settingsJson, "{}"),
            Rows = ParseJsonArrayElements(rowsJson),
            Summary = ParseJsonElement(summaryJson, "{}"),
            UpdatedAt = updatedAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")
        });
    }

    [HttpPost]
    public async Task<IActionResult> SaveTimetable([FromBody] SaveScheduleTimetableRequest? req)
    {
        if (req == null)
        {
            return BadRequest(new { message = "請求內容不可為空。" });
        }

        var key = string.IsNullOrWhiteSpace(req.TimetableKey)
            ? (string.IsNullOrWhiteSpace(req.CategoryFilter) || req.CategoryFilter == "ALL"
                ? "ALL"
                : $"cat_{req.CategoryFilter.Trim()}")
            : req.TimetableKey.Trim();

        var categoryFilter = string.IsNullOrWhiteSpace(req.CategoryFilter) ? "ALL" : req.CategoryFilter.Trim();
        var courtCount = Math.Max(1, Math.Min(8, req.CourtCount > 0 ? req.CourtCount : 4));
        var startTime = string.IsNullOrWhiteSpace(req.StartTime) ? "09:00" : req.StartTime.Trim();
        var durationMin = Math.Max(5, req.MatchDurationMin > 0 ? req.MatchDurationMin : 25);
        var bufferMin = Math.Max(0, req.BufferMin);
        var restSlots = Math.Max(0, req.RestSlotsRequired);

        var settingsJson = EnsureValidJsonObject(
            req.Settings.HasValue
                ? req.Settings.Value.GetRawText()
                : JsonSerializer.Serialize(new
                {
                    courtCount,
                    startTime,
                    matchDurationMin = durationMin,
                    bufferMin,
                    restSlotsRequired = restSlots,
                    categoryFilter
                }));

        var rowsJson = EnsureValidJsonArray(JsonSerializer.Serialize(req.Rows ?? new List<JsonElement>()));
        var summaryJson = EnsureValidJsonObject(
            req.Summary.HasValue
                ? req.Summary.Value.GetRawText()
                : "{}");

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        const string upsertSql = @"
            INSERT INTO schedule_timetables (
                timetable_key, category_filter, court_count, start_time,
                match_duration_min, buffer_min, rest_slots_required,
                settings_json, rows_json, summary_json, updated_at
            ) VALUES (
                @timetable_key, @category_filter, @court_count, @start_time,
                @match_duration_min, @buffer_min, @rest_slots_required,
                @settings_json, @rows_json, @summary_json, NOW()
            )
            ON CONFLICT (timetable_key) DO UPDATE SET
                category_filter = EXCLUDED.category_filter,
                court_count = EXCLUDED.court_count,
                start_time = EXCLUDED.start_time,
                match_duration_min = EXCLUDED.match_duration_min,
                buffer_min = EXCLUDED.buffer_min,
                rest_slots_required = EXCLUDED.rest_slots_required,
                settings_json = EXCLUDED.settings_json,
                rows_json = EXCLUDED.rows_json,
                summary_json = EXCLUDED.summary_json,
                updated_at = NOW()
            RETURNING updated_at;
        ";

        await using var cmd = new NpgsqlCommand(upsertSql, conn);
        cmd.Parameters.AddWithValue("timetable_key", key);
        cmd.Parameters.AddWithValue("category_filter", categoryFilter);
        cmd.Parameters.AddWithValue("court_count", courtCount);
        cmd.Parameters.AddWithValue("start_time", startTime);
        cmd.Parameters.AddWithValue("match_duration_min", durationMin);
        cmd.Parameters.AddWithValue("buffer_min", bufferMin);
        cmd.Parameters.AddWithValue("rest_slots_required", restSlots);

        var pSettings = cmd.Parameters.Add("settings_json", NpgsqlDbType.Jsonb);
        pSettings.Value = settingsJson;

        var pRows = cmd.Parameters.Add("rows_json", NpgsqlDbType.Jsonb);
        pRows.Value = rowsJson;

        var pSummary = cmd.Parameters.Add("summary_json", NpgsqlDbType.Jsonb);
        pSummary.Value = summaryJson;

        var scalarObj = await cmd.ExecuteScalarAsync();
        var updatedAt = ToDateTimeOffsetSafe(scalarObj);

        return Ok(new
        {
            message = "已儲存賽程時間表至 Neon",
            timetableKey = key,
            updatedAt = updatedAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")
        });
    }
}

public class ScheduleTimetableDto
{
    public bool Exists { get; set; } = true;
    public string TimetableKey { get; set; } = "ALL";
    public string CategoryFilter { get; set; } = "ALL";
    public int CourtCount { get; set; } = 4;
    public string StartTime { get; set; } = "09:00";
    public int MatchDurationMin { get; set; } = 25;
    public int BufferMin { get; set; } = 5;
    public int RestSlotsRequired { get; set; } = 1;
    public JsonElement Settings { get; set; }
    public List<JsonElement> Rows { get; set; } = new();
    public JsonElement Summary { get; set; }
    public string UpdatedAt { get; set; } = "";
}

public class SaveScheduleTimetableRequest
{
    public string? TimetableKey { get; set; }
    public string? CategoryFilter { get; set; }
    public int CourtCount { get; set; } = 4;
    public string? StartTime { get; set; } = "09:00";
    public int MatchDurationMin { get; set; } = 25;
    public int BufferMin { get; set; } = 5;
    public int RestSlotsRequired { get; set; } = 1;
    public JsonElement? Settings { get; set; }
    public List<JsonElement>? Rows { get; set; }
    public JsonElement? Summary { get; set; }
}