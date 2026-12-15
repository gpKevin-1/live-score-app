using System;
using System.Collections.Generic;
using System.Net;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Mvc;
using Npgsql;

namespace LiveScoreBackend.Controllers;

[ApiController]
[Route("api/[controller]")]
public class RegistrationsController : ControllerBase
{
    private readonly string _connectionString;
    private readonly ILogger<RegistrationsController> _logger;

    public RegistrationsController(IConfiguration configuration, ILogger<RegistrationsController> logger)
    {
        var rawConnStr = configuration.GetConnectionString("NeonDb")
            ?? configuration["ConnectionStrings:NeonDb"]
            ?? configuration.GetConnectionString("DefaultConnection")
            ?? configuration["ConnectionStrings:DefaultConnection"]
            ?? throw new InvalidOperationException("找不到 ConnectionStrings:NeonDb 或 ConnectionStrings:DefaultConnection 設定");

        _connectionString = NormalizeConnectionString(rawConnStr);
        _logger = logger;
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

    public record EntryInput(string EventCategory, string? PartnerCodeInput);

    public record CreateRegistrationRequest(
        string Name,
        string Gender,
        string SkillLevel,
        List<EntryInput> Entries
    );

    private static async Task EnsureTablesExistAsync(NpgsqlConnection conn)
    {
        const string createSql = @"
            CREATE TABLE IF NOT EXISTS registrations (
                id SERIAL PRIMARY KEY,
                pairing_code VARCHAR(20) NOT NULL UNIQUE,
                name VARCHAR(100) NOT NULL,
                gender VARCHAR(10) NOT NULL,
                skill_level VARCHAR(50) NOT NULL,
                created_at TIMESTAMP NOT NULL DEFAULT CURRENT_TIMESTAMP
            );

            CREATE TABLE IF NOT EXISTS registration_entries (
                id SERIAL PRIMARY KEY,
                registration_id INT NOT NULL REFERENCES registrations(id) ON DELETE CASCADE,
                event_category VARCHAR(50) NOT NULL,
                partner_code_input VARCHAR(20) NULL,
                matched_registration_id INT NULL REFERENCES registrations(id) ON DELETE SET NULL,
                matched_partner_name VARCHAR(100) NULL
            );";

        await using var cmd = new NpgsqlCommand(createSql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    [HttpGet("lookup")]
    public async Task<IActionResult> LookupByPairingCode([FromQuery] string code)
    {
        if (string.IsNullOrWhiteSpace(code))
            return BadRequest(new { message = "查無此提示碼" });

        var normalized = code.Trim().ToUpperInvariant();

        try
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await EnsureTablesExistAsync(conn);

            const string sql = @"
                SELECT id, pairing_code, name, gender, skill_level
                FROM registrations
                WHERE UPPER(pairing_code) = @code
                LIMIT 1;";

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("code", normalized);

            await using var reader = await cmd.ExecuteReaderAsync();
            if (!await reader.ReadAsync())
            {
                return NotFound(new { message = "查無此提示碼" });
            }

            return Ok(new
            {
                id = reader.GetInt32(0),
                pairingCode = reader.GetString(1),
                name = reader.GetString(2),
                gender = reader.GetString(3),
                skillLevel = reader.GetString(4)
            });
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "查詢配對碼時發生錯誤: {Code}", normalized);
            return StatusCode(500, new { message = $"查詢失敗：{ex.Message}" });
        }
    }

    [HttpPost]
    public async Task<IActionResult> CreateRegistration([FromBody] CreateRegistrationRequest? request)
    {
        if (request == null ||
            string.IsNullOrWhiteSpace(request.Name) ||
            string.IsNullOrWhiteSpace(request.Gender) ||
            string.IsNullOrWhiteSpace(request.SkillLevel) ||
            request.Entries == null ||
            request.Entries.Count == 0)
        {
            return BadRequest(new { message = "請完整填寫基本資料並至少選擇一個報名組別" });
        }

        var normalizedName = request.Name.Trim();
        var normalizedGender = request.Gender.Trim();
        var normalizedSkillLevel = request.SkillLevel.Trim();

        foreach (var entry in request.Entries)
        {
            var cat = entry.EventCategory?.Trim() ?? string.Empty;
            if (normalizedGender == "男" && (cat == "女子雙打" || cat == "女子單打"))
            {
                return BadRequest(new { message = $"性別為「男」不可報名「{cat}」" });
            }
            if (normalizedGender == "女" && (cat == "男子雙打" || cat == "男子單打"))
            {
                return BadRequest(new { message = $"性別為「女」不可報名「{cat}」" });
            }
        }

        try
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await EnsureTablesExistAsync(conn);

            var resolvedPartners = new Dictionary<int, (int PartnerId, string PartnerName, string Code)>();

            for (var i = 0; i < request.Entries.Count; i++)
            {
                var rawCode = request.Entries[i].PartnerCodeInput?.Trim().ToUpperInvariant();
                if (string.IsNullOrEmpty(rawCode)) continue;

                const string findSql = @"
                    SELECT id, name
                    FROM registrations
                    WHERE UPPER(pairing_code) = @code
                    LIMIT 1;";

                await using var findCmd = new NpgsqlCommand(findSql, conn);
                findCmd.Parameters.AddWithValue("code", rawCode);

                await using var reader = await findCmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                {
                    return BadRequest(new
                    {
                        message = "查無此提示碼",
                        eventCategory = request.Entries[i].EventCategory,
                        invalidCode = rawCode
                    });
                }

                resolvedPartners[i] = (reader.GetInt32(0), reader.GetString(1), rawCode);
            }

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                var pairingCode = await GenerateUniquePairingCodeAsync(conn, tx);

                const string insertRegSql = @"
                    INSERT INTO registrations (pairing_code, name, gender, skill_level)
                    VALUES (@pairingCode, @name, @gender, @skillLevel)
                    RETURNING id;";

                await using var insertRegCmd = new NpgsqlCommand(insertRegSql, conn, tx);
                insertRegCmd.Parameters.AddWithValue("pairingCode", pairingCode);
                insertRegCmd.Parameters.AddWithValue("name", normalizedName);
                insertRegCmd.Parameters.AddWithValue("gender", normalizedGender);
                insertRegCmd.Parameters.AddWithValue("skillLevel", normalizedSkillLevel);

                var newRegId = Convert.ToInt32(await insertRegCmd.ExecuteScalarAsync());

                const string insertEntrySql = @"
                    INSERT INTO registration_entries
                        (registration_id, event_category, partner_code_input, matched_registration_id, matched_partner_name)
                    VALUES
                        (@regId, @category, @partnerCodeInput, @matchedRegId, @matchedPartnerName);";

                const string updateFirstPlayerEntrySql = @"
                    UPDATE registration_entries
                    SET partner_code_input = COALESCE(partner_code_input, @newPairingCode),
                        matched_registration_id = @newRegId,
                        matched_partner_name = @newPartnerName
                    WHERE registration_id = @firstRegId
                      AND event_category = @category
                      AND matched_registration_id IS NULL;";

                for (var i = 0; i < request.Entries.Count; i++)
                {
                    var entry = request.Entries[i];
                    var category = entry.EventCategory.Trim();
                    resolvedPartners.TryGetValue(i, out var matched);

                    await using var entryCmd = new NpgsqlCommand(insertEntrySql, conn, tx);
                    entryCmd.Parameters.AddWithValue("regId", newRegId);
                    entryCmd.Parameters.AddWithValue("category", category);
                    entryCmd.Parameters.AddWithValue("partnerCodeInput",
                        string.IsNullOrWhiteSpace(entry.PartnerCodeInput) ? DBNull.Value : entry.PartnerCodeInput.Trim().ToUpperInvariant());
                    entryCmd.Parameters.AddWithValue("matchedRegId",
                        matched.PartnerId > 0 ? matched.PartnerId : DBNull.Value);
                    entryCmd.Parameters.AddWithValue("matchedPartnerName",
                        !string.IsNullOrEmpty(matched.PartnerName) ? matched.PartnerName : DBNull.Value);

                    await entryCmd.ExecuteNonQueryAsync();

                    if (matched.PartnerId > 0)
                    {
                        await using var updateFirstCmd = new NpgsqlCommand(updateFirstPlayerEntrySql, conn, tx);
                        updateFirstCmd.Parameters.AddWithValue("newPairingCode", pairingCode);
                        updateFirstCmd.Parameters.AddWithValue("newRegId", newRegId);
                        updateFirstCmd.Parameters.AddWithValue("newPartnerName", normalizedName);
                        updateFirstCmd.Parameters.AddWithValue("firstRegId", matched.PartnerId);
                        updateFirstCmd.Parameters.AddWithValue("category", category);

                        await updateFirstCmd.ExecuteNonQueryAsync();
                    }
                }

                await tx.CommitAsync();

                return Ok(new
                {
                    id = newRegId,
                    pairingCode,
                    name = normalizedName,
                    gender = normalizedGender,
                    skillLevel = normalizedSkillLevel
                });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "建立報名資料時發生錯誤");
            return StatusCode(500, new { message = $"送出失敗：{ex.Message}" });
        }
    }

    private static async Task<string> GenerateUniquePairingCodeAsync(NpgsqlConnection conn, NpgsqlTransaction tx)
    {
        const string letters = "ABCDEFGHJKLMNPQRSTUVWXYZ";
        var rng = Random.Shared;

        while (true)
        {
            var prefix = letters[rng.Next(letters.Length)];
            var number = rng.Next(10000, 99999);
            var candidate = $"{prefix}{number}";

            const string checkSql = "SELECT 1 FROM registrations WHERE pairing_code = @code LIMIT 1;";
            await using var cmd = new NpgsqlCommand(checkSql, conn, tx);
            cmd.Parameters.AddWithValue("code", candidate);

            var exists = await cmd.ExecuteScalarAsync();
            if (exists == null) return candidate;
        }
    }
}