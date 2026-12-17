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

    public record PairEntriesRequest(
        string EventCategory,
        long? EntryId,
        long? PartnerEntryId,
        string? PartnerCode,
        string? TeamAName,
        string? TeamBName,
        string? PairedDisplayTeamName
    );

    public record UnpairEntryRequest(
        long? EntryId,
        string? EventCategory
    );

    public record DeleteEntryRequest(
        long? EntryId,
        long? RegistrationId,
        string? EventCategory,
        string? DisplayTeamName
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

    [HttpGet]
    public async Task<IActionResult> GetRegistrations()
    {
        try
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await EnsureTablesExistAsync(conn);

            const string sql = @"
                SELECT
                    r.id,
                    r.pairing_code,
                    r.name,
                    r.gender,
                    r.skill_level,
                    r.created_at,
                    e.id AS entry_id,
                    e.event_category,
                    e.partner_code_input,
                    e.matched_registration_id,
                    e.matched_partner_name
                FROM registrations r
                LEFT JOIN registration_entries e ON e.registration_id = r.id
                ORDER BY r.id ASC, e.id ASC;";

            await using var cmd = new NpgsqlCommand(sql, conn);
            await using var reader = await cmd.ExecuteReaderAsync();

            var playersById = new Dictionary<int, Dictionary<string, object?>>();

            while (await reader.ReadAsync())
            {
                var regId = reader.GetInt32(0);
                if (!playersById.TryGetValue(regId, out var player))
                {
                    player = new Dictionary<string, object?>
                    {
                        ["id"] = regId,
                        ["pairingCode"] = reader.GetString(1),
                        ["name"] = reader.GetString(2),
                        ["gender"] = reader.GetString(3),
                        ["skillLevel"] = reader.GetString(4),
                        ["createdAt"] = reader.GetDateTime(5),
                        ["entries"] = new List<object>()
                    };
                    playersById[regId] = player;
                }

                if (!reader.IsDBNull(6))
                {
                    var entries = (List<object>)player["entries"]!;
                    entries.Add(new
                    {
                        entryId = reader.GetInt32(6),
                        eventCategory = reader.IsDBNull(7) ? null : reader.GetString(7),
                        partnerCodeInput = reader.IsDBNull(8) ? null : reader.GetString(8),
                        matchedRegistrationId = reader.IsDBNull(9) ? (int?)null : reader.GetInt32(9),
                        matchedPartnerName = reader.IsDBNull(10) ? null : reader.GetString(10)
                    });
                }
            }

            return Ok(playersById.Values);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "取得報名名單時發生錯誤");
            return StatusCode(500, new { message = $"讀取報名名單失敗：{ex.Message}" });
        }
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
                int targetRegId = 0;
                string pairingCode = "";

                const string findExistingPlayerSql = @"
                    SELECT id, pairing_code
                    FROM registrations
                    WHERE LOWER(TRIM(name)) = LOWER(TRIM(@name))
                    ORDER BY id ASC
                    LIMIT 1;";

                await using (var existCmd = new NpgsqlCommand(findExistingPlayerSql, conn, tx))
                {
                    existCmd.Parameters.AddWithValue("name", normalizedName);
                    await using var existReader = await existCmd.ExecuteReaderAsync();
                    if (await existReader.ReadAsync())
                    {
                        targetRegId = existReader.GetInt32(0);
                        pairingCode = existReader.GetString(1);
                    }
                }

                if (targetRegId > 0)
                {
                    const string updateExistingPlayerSql = @"
                        UPDATE registrations
                        SET gender = @gender,
                            skill_level = @skillLevel
                        WHERE id = @id;";

                    await using var updRegCmd = new NpgsqlCommand(updateExistingPlayerSql, conn, tx);
                    updRegCmd.Parameters.AddWithValue("gender", normalizedGender);
                    updRegCmd.Parameters.AddWithValue("skillLevel", normalizedSkillLevel);
                    updRegCmd.Parameters.AddWithValue("id", targetRegId);
                    await updRegCmd.ExecuteNonQueryAsync();
                }
                else
                {
                    pairingCode = await GenerateUniquePairingCodeAsync(conn, tx);

                    const string insertRegSql = @"
                        INSERT INTO registrations (pairing_code, name, gender, skill_level)
                        VALUES (@pairingCode, @name, @gender, @skillLevel)
                        RETURNING id;";

                    await using var insertRegCmd = new NpgsqlCommand(insertRegSql, conn, tx);
                    insertRegCmd.Parameters.AddWithValue("pairingCode", pairingCode);
                    insertRegCmd.Parameters.AddWithValue("name", normalizedName);
                    insertRegCmd.Parameters.AddWithValue("gender", normalizedGender);
                    insertRegCmd.Parameters.AddWithValue("skillLevel", normalizedSkillLevel);

                    targetRegId = Convert.ToInt32(await insertRegCmd.ExecuteScalarAsync());
                }

                const string checkDuplicateCategorySql = @"
                    SELECT 1
                    FROM registration_entries
                    WHERE registration_id = @regId AND event_category = @category
                    LIMIT 1;";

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

                    var alreadyInCategory = false;
                    await using (var dupCmd = new NpgsqlCommand(checkDuplicateCategorySql, conn, tx))
                    {
                        dupCmd.Parameters.AddWithValue("regId", targetRegId);
                        dupCmd.Parameters.AddWithValue("category", category);
                        alreadyInCategory = await dupCmd.ExecuteScalarAsync() != null;
                    }

                    if (!alreadyInCategory)
                    {
                        await using var entryCmd = new NpgsqlCommand(insertEntrySql, conn, tx);
                        entryCmd.Parameters.AddWithValue("regId", targetRegId);
                        entryCmd.Parameters.AddWithValue("category", category);
                        entryCmd.Parameters.AddWithValue("partnerCodeInput",
                            string.IsNullOrWhiteSpace(entry.PartnerCodeInput) ? DBNull.Value : entry.PartnerCodeInput.Trim().ToUpperInvariant());
                        entryCmd.Parameters.AddWithValue("matchedRegId",
                            matched.PartnerId > 0 ? matched.PartnerId : DBNull.Value);
                        entryCmd.Parameters.AddWithValue("matchedPartnerName",
                            !string.IsNullOrEmpty(matched.PartnerName) ? matched.PartnerName : DBNull.Value);

                        await entryCmd.ExecuteNonQueryAsync();
                    }

                    if (matched.PartnerId > 0 && matched.PartnerId != targetRegId)
                    {
                        await using var updateFirstCmd = new NpgsqlCommand(updateFirstPlayerEntrySql, conn, tx);
                        updateFirstCmd.Parameters.AddWithValue("newPairingCode", pairingCode);
                        updateFirstCmd.Parameters.AddWithValue("newRegId", targetRegId);
                        updateFirstCmd.Parameters.AddWithValue("newPartnerName", normalizedName);
                        updateFirstCmd.Parameters.AddWithValue("firstRegId", matched.PartnerId);
                        updateFirstCmd.Parameters.AddWithValue("category", category);

                        await updateFirstCmd.ExecuteNonQueryAsync();
                    }
                }

                await tx.CommitAsync();

                return Ok(new
                {
                    id = targetRegId,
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

    [HttpPost("pair")]
    public async Task<IActionResult> PairEntries([FromBody] PairEntriesRequest? req)
    {
        if (req == null || string.IsNullOrWhiteSpace(req.EventCategory) || (!req.EntryId.HasValue && !req.PartnerEntryId.HasValue))
        {
            return BadRequest(new { message = "請提供組別與要配對的報名資料" });
        }

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureTablesExistAsync(conn);

        await using var tx = await conn.BeginTransactionAsync();
        try
        {
            (int Id, int RegId, string Name, string Code)? entryA = null;
            (int Id, int RegId, string Name, string Code)? entryB = null;

            const string queryEntrySql = @"
                SELECT e.id, e.registration_id, r.name, r.pairing_code
                FROM registration_entries e
                INNER JOIN registrations r ON r.id = e.registration_id
                WHERE e.id = @id AND e.event_category = @cat
                LIMIT 1;";

            if (req.EntryId.HasValue)
            {
                await using var cmdA = new NpgsqlCommand(queryEntrySql, conn, tx);
                cmdA.Parameters.AddWithValue("id", Convert.ToInt32(req.EntryId.Value));
                cmdA.Parameters.AddWithValue("cat", req.EventCategory.Trim());
                await using var rA = await cmdA.ExecuteReaderAsync();
                if (await rA.ReadAsync())
                    entryA = (rA.GetInt32(0), rA.GetInt32(1), rA.GetString(2), rA.GetString(3));
            }

            if (req.PartnerEntryId.HasValue)
            {
                await using var cmdB = new NpgsqlCommand(queryEntrySql, conn, tx);
                cmdB.Parameters.AddWithValue("id", Convert.ToInt32(req.PartnerEntryId.Value));
                cmdB.Parameters.AddWithValue("cat", req.EventCategory.Trim());
                await using var rB = await cmdB.ExecuteReaderAsync();
                if (await rB.ReadAsync())
                    entryB = (rB.GetInt32(0), rB.GetInt32(1), rB.GetString(2), rB.GetString(3));
            }

            if (entryA.HasValue && entryB.HasValue)
            {
                const string updateSql = @"
                    UPDATE registration_entries
                    SET matched_registration_id = @partnerRegId,
                        matched_partner_name = @partnerName,
                        partner_code_input = COALESCE(partner_code_input, @partnerCode)
                    WHERE id = @entryId;";

                await using var uA = new NpgsqlCommand(updateSql, conn, tx);
                uA.Parameters.AddWithValue("partnerRegId", entryB.Value.RegId);
                uA.Parameters.AddWithValue("partnerName", entryB.Value.Name);
                uA.Parameters.AddWithValue("partnerCode", entryB.Value.Code);
                uA.Parameters.AddWithValue("entryId", entryA.Value.Id);
                await uA.ExecuteNonQueryAsync();

                await using var uB = new NpgsqlCommand(updateSql, conn, tx);
                uB.Parameters.AddWithValue("partnerRegId", entryA.Value.RegId);
                uB.Parameters.AddWithValue("partnerName", entryA.Value.Name);
                uB.Parameters.AddWithValue("partnerCode", entryA.Value.Code);
                uB.Parameters.AddWithValue("entryId", entryB.Value.Id);
                await uB.ExecuteNonQueryAsync();
            }
            else if (entryA.HasValue && !string.IsNullOrWhiteSpace(req.PartnerCode))
            {
                const string updateCodeSql = @"
                    UPDATE registration_entries
                    SET partner_code_input = @code
                    WHERE id = @entryId;";
                await using var uCode = new NpgsqlCommand(updateCodeSql, conn, tx);
                uCode.Parameters.AddWithValue("code", req.PartnerCode.Trim().ToUpperInvariant());
                uCode.Parameters.AddWithValue("entryId", entryA.Value.Id);
                await uCode.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
            return Ok(new { message = "已更新配對關係" });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "更新配對時發生錯誤");
            return StatusCode(500, new { message = $"配對失敗：{ex.Message}" });
        }
    }

    [HttpPost("unpair")]
    public async Task<IActionResult> UnpairEntry([FromBody] UnpairEntryRequest? req)
    {
        if (req == null || !req.EntryId.HasValue)
            return BadRequest(new { message = "請提供要解除配對的 entryId" });

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureTablesExistAsync(conn);

        await using var tx = await conn.BeginTransactionAsync();
        try
        {
            const string findSql = @"
                SELECT registration_id, event_category, matched_registration_id
                FROM registration_entries
                WHERE id = @entryId
                LIMIT 1;";

            int regId = 0;
            string cat = req.EventCategory?.Trim() ?? "";
            int? matchedRegId = null;

            await using (var findCmd = new NpgsqlCommand(findSql, conn, tx))
            {
                findCmd.Parameters.AddWithValue("entryId", Convert.ToInt32(req.EntryId.Value));
                await using var reader = await findCmd.ExecuteReaderAsync();
                if (!await reader.ReadAsync())
                    return NotFound(new { message = "找不到該筆報名資料" });

                regId = reader.GetInt32(0);
                if (string.IsNullOrWhiteSpace(cat) && !reader.IsDBNull(1))
                    cat = reader.GetString(1);
                if (!reader.IsDBNull(2))
                    matchedRegId = reader.GetInt32(2);
            }

            const string clearSelfSql = @"
                UPDATE registration_entries
                SET matched_registration_id = NULL,
                    matched_partner_name = NULL
                WHERE id = @entryId;";

            await using (var clearSelf = new NpgsqlCommand(clearSelfSql, conn, tx))
            {
                clearSelf.Parameters.AddWithValue("entryId", Convert.ToInt32(req.EntryId.Value));
                await clearSelf.ExecuteNonQueryAsync();
            }

            if (matchedRegId.HasValue)
            {
                const string clearPartnerSql = @"
                    UPDATE registration_entries
                    SET matched_registration_id = NULL,
                        matched_partner_name = NULL
                    WHERE registration_id = @matchedRegId
                      AND event_category = @cat
                      AND matched_registration_id = @regId;";

                await using var clearPartner = new NpgsqlCommand(clearPartnerSql, conn, tx);
                clearPartner.Parameters.AddWithValue("matchedRegId", matchedRegId.Value);
                clearPartner.Parameters.AddWithValue("cat", cat);
                clearPartner.Parameters.AddWithValue("regId", regId);
                await clearPartner.ExecuteNonQueryAsync();
            }

            await tx.CommitAsync();
            return Ok(new { message = "已解除配對" });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "解除配對時發生錯誤");
            return StatusCode(500, new { message = $"解除配對失敗：{ex.Message}" });
        }
    }

    [HttpDelete("entries/{entryId:int}")]
    public async Task<IActionResult> DeleteRegistrationEntryById(int entryId)
    {
        try
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await EnsureTablesExistAsync(conn);

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                const string findSql = @"
                    SELECT registration_id, event_category, matched_registration_id
                    FROM registration_entries
                    WHERE id = @entryId
                    LIMIT 1;";

                int regId = 0;
                string cat = string.Empty;
                int? matchedRegId = null;

                await using (var findCmd = new NpgsqlCommand(findSql, conn, tx))
                {
                    findCmd.Parameters.AddWithValue("entryId", entryId);
                    await using var reader = await findCmd.ExecuteReaderAsync();
                    if (!await reader.ReadAsync())
                    {
                        await tx.RollbackAsync();
                        return NotFound(new { message = "找不到該筆組別報名資料" });
                    }

                    regId = reader.GetInt32(0);
                    cat = reader.IsDBNull(1) ? string.Empty : reader.GetString(1);
                    matchedRegId = reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2);
                }

                if (matchedRegId.HasValue)
                {
                    const string clearPartnerMatchSql = @"
                        UPDATE registration_entries
                        SET matched_registration_id = NULL,
                            matched_partner_name = NULL
                        WHERE registration_id = @matchedRegId
                          AND event_category = @cat
                          AND matched_registration_id = @regId;";

                    await using var clearPartnerCmd = new NpgsqlCommand(clearPartnerMatchSql, conn, tx);
                    clearPartnerCmd.Parameters.AddWithValue("matchedRegId", matchedRegId.Value);
                    clearPartnerCmd.Parameters.AddWithValue("cat", cat);
                    clearPartnerCmd.Parameters.AddWithValue("regId", regId);
                    await clearPartnerCmd.ExecuteNonQueryAsync();
                }

                const string deleteEntrySql = "DELETE FROM registration_entries WHERE id = @entryId;";
                await using var delCmd = new NpgsqlCommand(deleteEntrySql, conn, tx);
                delCmd.Parameters.AddWithValue("entryId", entryId);
                var affected = await delCmd.ExecuteNonQueryAsync();

                if (affected == 0)
                {
                    await tx.RollbackAsync();
                    return NotFound(new { message = "找不到該筆組別報名資料" });
                }

                await tx.CommitAsync();
                return Ok(new { message = "已刪除該筆組別報名資料", entryId, eventCategory = cat });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "刪除單筆組別報名資料時發生錯誤: {EntryId}", entryId);
            return StatusCode(500, new { message = $"刪除組別報名失敗：{ex.Message}" });
        }
    }

    [HttpDelete("entries")]
    public async Task<IActionResult> DeleteRegistrationEntryByBody([FromBody] DeleteEntryRequest? req)
    {
        if (req == null)
            return BadRequest(new { message = "請提供要刪除的組別報名資訊" });

        if (req.EntryId.HasValue && req.EntryId.Value > 0 && req.EntryId.Value <= int.MaxValue)
        {
            return await DeleteRegistrationEntryById(Convert.ToInt32(req.EntryId.Value));
        }

        if (string.IsNullOrWhiteSpace(req.EventCategory) || string.IsNullOrWhiteSpace(req.DisplayTeamName))
            return BadRequest(new { message = "缺少組別或選手／隊伍名稱，無法刪除" });

        var cat = req.EventCategory.Trim();
        var cleanName = req.DisplayTeamName.Trim();
        var parenIdx = cleanName.IndexOfAny(new[] { '（', '(' });
        if (parenIdx > 0)
            cleanName = cleanName[..parenIdx].Trim();

        try
        {
            await using var conn = new NpgsqlConnection(_connectionString);
            await conn.OpenAsync();
            await EnsureTablesExistAsync(conn);

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                const string findByNameSql = @"
                    SELECT e.id, e.registration_id, e.matched_registration_id
                    FROM registration_entries e
                    INNER JOIN registrations r ON r.id = e.registration_id
                    WHERE e.event_category = @cat
                      AND LOWER(TRIM(r.name)) = LOWER(TRIM(@name))
                    ORDER BY e.id ASC
                    LIMIT 1;";

                int targetEntryId = 0;
                int regId = 0;
                int? matchedRegId = null;

                await using (var findCmd = new NpgsqlCommand(findByNameSql, conn, tx))
                {
                    findCmd.Parameters.AddWithValue("cat", cat);
                    findCmd.Parameters.AddWithValue("name", cleanName);
                    await using var reader = await findCmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        targetEntryId = reader.GetInt32(0);
                        regId = reader.GetInt32(1);
                        matchedRegId = reader.IsDBNull(2) ? (int?)null : reader.GetInt32(2);
                    }
                }

                if (targetEntryId == 0)
                {
                    await tx.RollbackAsync();
                    return NotFound(new { message = "找不到符合的組別報名資料" });
                }

                if (matchedRegId.HasValue)
                {
                    const string clearPartnerMatchSql = @"
                        UPDATE registration_entries
                        SET matched_registration_id = NULL,
                            matched_partner_name = NULL
                        WHERE registration_id = @matchedRegId
                          AND event_category = @cat
                          AND matched_registration_id = @regId;";

                    await using var clearPartnerCmd = new NpgsqlCommand(clearPartnerMatchSql, conn, tx);
                    clearPartnerCmd.Parameters.AddWithValue("matchedRegId", matchedRegId.Value);
                    clearPartnerCmd.Parameters.AddWithValue("cat", cat);
                    clearPartnerCmd.Parameters.AddWithValue("regId", regId);
                    await clearPartnerCmd.ExecuteNonQueryAsync();
                }

                const string deleteEntrySql = "DELETE FROM registration_entries WHERE id = @entryId;";
                await using var delCmd = new NpgsqlCommand(deleteEntrySql, conn, tx);
                delCmd.Parameters.AddWithValue("entryId", targetEntryId);
                await delCmd.ExecuteNonQueryAsync();

                await tx.CommitAsync();
                return Ok(new { message = "已刪除該筆組別報名資料", entryId = targetEntryId, eventCategory = cat });
            }
            catch
            {
                await tx.RollbackAsync();
                throw;
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "依名稱刪除組別報名資料時發生錯誤");
            return StatusCode(500, new { message = $"刪除組別報名失敗：{ex.Message}" });
        }
    }

    [HttpDelete("{registrationId:int}")]
    public async Task<IActionResult> DeletePlayerRegistration(int registrationId)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureTablesExistAsync(conn);

        await using var tx = await conn.BeginTransactionAsync();
        try
        {
            const string clearOtherMatchesSql = @"
                UPDATE registration_entries
                SET matched_registration_id = NULL,
                    matched_partner_name = NULL
                WHERE matched_registration_id = @regId;";

            await using (var clearCmd = new NpgsqlCommand(clearOtherMatchesSql, conn, tx))
            {
                clearCmd.Parameters.AddWithValue("regId", registrationId);
                await clearCmd.ExecuteNonQueryAsync();
            }

            const string deleteRegSql = "DELETE FROM registrations WHERE id = @regId;";
            await using var delCmd = new NpgsqlCommand(deleteRegSql, conn, tx);
            delCmd.Parameters.AddWithValue("regId", registrationId);
            var affected = await delCmd.ExecuteNonQueryAsync();

            if (affected == 0)
            {
                await tx.RollbackAsync();
                return NotFound(new { message = "找不到該位選手報名資料" });
            }

            await tx.CommitAsync();
            return Ok(new { message = "已刪除該位選手及相關報名紀錄", registrationId });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            _logger.LogError(ex, "刪除選手資料時發生錯誤");
            return StatusCode(500, new { message = $"刪除選手失敗：{ex.Message}" });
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