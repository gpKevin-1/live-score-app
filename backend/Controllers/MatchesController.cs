using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Text.Json;
using System.Threading.Tasks;

namespace BadmintonScoreboard.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class MatchesController : ControllerBase
{
    private readonly string _connectionString;

    public MatchesController(IConfiguration configuration)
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

    private static DateTimeOffset ConvertToDateTimeOffset(object? raw)
    {
        return raw switch
        {
            DateTimeOffset dto => dto,
            DateTime dt when dt.Kind == DateTimeKind.Unspecified => new DateTimeOffset(DateTime.SpecifyKind(dt, DateTimeKind.Utc)),
            DateTime dt => new DateTimeOffset(dt),
            _ => DateTimeOffset.UtcNow
        };
    }

    private async Task EnsureSchemaAsync(NpgsqlConnection conn)
    {
        const string sql = @"
            CREATE TABLE IF NOT EXISTS matches (
                court_id TEXT PRIMARY KEY,
                match_id TEXT NOT NULL DEFAULT 'match_00',
                event_category TEXT NOT NULL DEFAULT '男子單打',
                round TEXT NOT NULL DEFAULT '預賽 / 小組賽',
                assigned_admin TEXT NOT NULL DEFAULT '尚未指派',
                team_a_name TEXT NOT NULL DEFAULT '',
                team_b_name TEXT NOT NULL DEFAULT '',
                team_a_score INT NOT NULL DEFAULT 0,
                team_b_score INT NOT NULL DEFAULT 0,
                set_a INT NOT NULL DEFAULT 0,
                set_b INT NOT NULL DEFAULT 0,
                current_set INT NOT NULL DEFAULT 1,
                server TEXT NOT NULL DEFAULT 'A',
                status TEXT NOT NULL DEFAULT '準備中',
                elapsed_seconds INT NOT NULL DEFAULT 0,
                is_ready_for_referee BOOLEAN NOT NULL DEFAULT FALSE,
                updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
            );

            ALTER TABLE matches ADD COLUMN IF NOT EXISTS event_category TEXT NOT NULL DEFAULT '男子單打';
            ALTER TABLE matches ADD COLUMN IF NOT EXISTS round TEXT NOT NULL DEFAULT '預賽 / 小組賽';
            ALTER TABLE matches ADD COLUMN IF NOT EXISTS assigned_admin TEXT NOT NULL DEFAULT '尚未指派';
            ALTER TABLE matches ADD COLUMN IF NOT EXISTS is_ready_for_referee BOOLEAN NOT NULL DEFAULT FALSE;

            CREATE TABLE IF NOT EXISTS match_log (
                record_id BIGINT PRIMARY KEY,
                match_id TEXT NOT NULL,
                court_id TEXT NOT NULL,
                court_name TEXT NOT NULL,
                event_category TEXT NOT NULL DEFAULT '',
                round TEXT NOT NULL DEFAULT '預賽 / 小組賽',
                assigned_admin TEXT NOT NULL,
                team_a TEXT NOT NULL,
                team_b TEXT NOT NULL,
                score_a INT NOT NULL,
                score_b INT NOT NULL,
                set_a INT NOT NULL,
                set_b INT NOT NULL,
                winner TEXT NOT NULL,
                duration TEXT NOT NULL,
                log_type TEXT NOT NULL DEFAULT 'FINISHED_RECORD',
                status TEXT NOT NULL,
                saved_at TEXT NOT NULL,
                created_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
            );

            ALTER TABLE match_log ADD COLUMN IF NOT EXISTS event_category TEXT NOT NULL DEFAULT '';
            ALTER TABLE match_log ADD COLUMN IF NOT EXISTS round TEXT NOT NULL DEFAULT '預賽 / 小組賽';
            ALTER TABLE match_log ADD COLUMN IF NOT EXISTS log_type TEXT NOT NULL DEFAULT 'FINISHED_RECORD';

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
            );

            CREATE TABLE IF NOT EXISTS draw_pools (
                draw_id BIGSERIAL PRIMARY KEY,
                event_category TEXT NOT NULL UNIQUE,
                pool_count INT NOT NULL DEFAULT 1,
                round_mode TEXT NOT NULL DEFAULT 'single',
                round_label TEXT NOT NULL DEFAULT '預賽 / 小組賽',
                pools_json TEXT NOT NULL DEFAULT '[]',
                matches_json TEXT NOT NULL DEFAULT '[]',
                playoff_matches_json TEXT NOT NULL DEFAULT '[]',
                playoff_config_json TEXT NOT NULL DEFAULT 'null',
                updated_at TIMESTAMPTZ NOT NULL DEFAULT NOW()
            );

            ALTER TABLE draw_pools ADD COLUMN IF NOT EXISTS playoff_matches_json TEXT NOT NULL DEFAULT '[]';
            ALTER TABLE draw_pools ADD COLUMN IF NOT EXISTS playoff_config_json TEXT NOT NULL DEFAULT 'null';
        ";

        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();
    }

    private static string FormatMatchIdByNumber(int num)
    {
        return num < 10 ? $"match_0{num}" : $"match_{num}";
    }

    private static int ExtractMatchNumber(string? matchId)
    {
        if (string.IsNullOrWhiteSpace(matchId)) return 0;
        var digits = new string(matchId.Where(char.IsDigit).ToArray());
        return int.TryParse(digits, out var n) ? n : 0;
    }

    private async Task<int> QueryMaxMatchNumberAsync(NpgsqlConnection conn)
    {
        int maxNum = 0;

        const string activeSql = "SELECT match_id FROM matches;";
        await using (var cmd1 = new NpgsqlCommand(activeSql, conn))
        await using (var reader1 = await cmd1.ExecuteReaderAsync())
        {
            while (await reader1.ReadAsync())
            {
                var id = reader1.IsDBNull(0) ? null : reader1.GetString(0);
                maxNum = Math.Max(maxNum, ExtractMatchNumber(id));
            }
        }

        const string logSql = "SELECT match_id FROM match_log;";
        await using (var cmd2 = new NpgsqlCommand(logSql, conn))
        await using (var reader2 = await cmd2.ExecuteReaderAsync())
        {
            while (await reader2.ReadAsync())
            {
                var id = reader2.IsDBNull(0) ? null : reader2.GetString(0);
                maxNum = Math.Max(maxNum, ExtractMatchNumber(id));
            }
        }

        return maxNum;
    }

    [HttpGet("next-id")]
    public async Task<IActionResult> GetNextMatchId()
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        var maxNum = await QueryMaxMatchNumberAsync(conn);
        var nextNum = maxNum + 1;

        return Ok(new
        {
            maxNumber = maxNum,
            nextNumber = nextNum,
            nextMatchId = FormatMatchIdByNumber(nextNum)
        });
    }

    [HttpDelete("clear-courts")]
    public async Task<IActionResult> ClearAllCourts()
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        const string deleteMatchesSql = "DELETE FROM matches;";
        await using var cmd = new NpgsqlCommand(deleteMatchesSql, conn);
        var deletedCount = await cmd.ExecuteNonQueryAsync();

        return Ok(new
        {
            message = "已清空各場地人員與狀態（matches）",
            deletedCourtsCount = deletedCount,
            nextMatchId = "match_01"
        });
    }

    [HttpGet("history")]
    public async Task<IActionResult> GetHistory()
    {
        var list = new List<MatchLogDto>();

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        const string sql = @"
            SELECT record_id, match_id, court_id, court_name, event_category, round, assigned_admin,
                   team_a, team_b, score_a, score_b, set_a, set_b,
                   winner, duration, log_type, status, saved_at
            FROM match_log
            WHERE COALESCE(log_type, 'FINISHED_RECORD') = 'FINISHED_RECORD'
            ORDER BY record_id DESC;
        ";

        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            list.Add(new MatchLogDto
            {
                RecordId = reader.GetInt64(0),
                MatchId = reader.GetString(1),
                CourtId = reader.GetString(2),
                CourtName = reader.GetString(3),
                EventCategory = reader.IsDBNull(4) ? "" : reader.GetString(4),
                Round = reader.IsDBNull(5) ? "預賽 / 小組賽" : reader.GetString(5),
                AssignedAdmin = reader.GetString(6),
                TeamA = reader.GetString(7),
                TeamB = reader.GetString(8),
                ScoreA = reader.GetInt32(9),
                ScoreB = reader.GetInt32(10),
                SetA = reader.GetInt32(11),
                SetB = reader.GetInt32(12),
                Winner = reader.GetString(13),
                Duration = reader.GetString(14),
                LogType = reader.IsDBNull(15) ? "FINISHED_RECORD" : reader.GetString(15),
                Status = reader.GetString(16),
                SavedAt = reader.GetString(17)
            });
        }

        return Ok(list);
    }

    [HttpPost("history")]
    public async Task<IActionResult> SaveHistory([FromBody] MatchLogDto record)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        var recordId = record.RecordId > 0 ? record.RecordId : DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var savedAt = string.IsNullOrWhiteSpace(record.SavedAt)
            ? DateTime.Now.ToString("yyyy/MM/dd HH:mm")
            : record.SavedAt;
        var logType = string.IsNullOrWhiteSpace(record.LogType) ? "FINISHED_RECORD" : record.LogType;

        const string sql = @"
            INSERT INTO match_log (
                record_id, match_id, court_id, court_name, event_category, round, assigned_admin,
                team_a, team_b, score_a, score_b, set_a, set_b,
                winner, duration, log_type, status, saved_at, created_at
            ) VALUES (
                @record_id, @match_id, @court_id, @court_name, @event_category, @round, @assigned_admin,
                @team_a, @team_b, @score_a, @score_b, @set_a, @set_b,
                @winner, @duration, @log_type, @status, @saved_at, NOW()
            )
            ON CONFLICT (record_id) DO UPDATE SET
                match_id = EXCLUDED.match_id,
                court_id = EXCLUDED.court_id,
                court_name = EXCLUDED.court_name,
                event_category = EXCLUDED.event_category,
                round = EXCLUDED.round,
                assigned_admin = EXCLUDED.assigned_admin,
                team_a = EXCLUDED.team_a,
                team_b = EXCLUDED.team_b,
                score_a = EXCLUDED.score_a,
                score_b = EXCLUDED.score_b,
                set_a = EXCLUDED.set_a,
                set_b = EXCLUDED.set_b,
                winner = EXCLUDED.winner,
                duration = EXCLUDED.duration,
                log_type = EXCLUDED.log_type,
                status = EXCLUDED.status,
                saved_at = EXCLUDED.saved_at;
        ";

        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("record_id", recordId);
        cmd.Parameters.AddWithValue("match_id", record.MatchId ?? "");
        cmd.Parameters.AddWithValue("court_id", record.CourtId ?? "");
        cmd.Parameters.AddWithValue("court_name", record.CourtName ?? "");
        cmd.Parameters.AddWithValue("event_category", record.EventCategory ?? "");
        cmd.Parameters.AddWithValue("round", string.IsNullOrWhiteSpace(record.Round) ? "預賽 / 小組賽" : record.Round);
        cmd.Parameters.AddWithValue("assigned_admin", record.AssignedAdmin ?? "尚未指派");
        cmd.Parameters.AddWithValue("team_a", record.TeamA ?? "");
        cmd.Parameters.AddWithValue("team_b", record.TeamB ?? "");
        cmd.Parameters.AddWithValue("score_a", record.ScoreA);
        cmd.Parameters.AddWithValue("score_b", record.ScoreB);
        cmd.Parameters.AddWithValue("set_a", record.SetA);
        cmd.Parameters.AddWithValue("set_b", record.SetB);
        cmd.Parameters.AddWithValue("winner", record.Winner ?? "");
        cmd.Parameters.AddWithValue("duration", record.Duration ?? "00:00");
        cmd.Parameters.AddWithValue("log_type", logType);
        cmd.Parameters.AddWithValue("status", record.Status ?? "已結束");
        cmd.Parameters.AddWithValue("saved_at", savedAt);

        await cmd.ExecuteNonQueryAsync();

        var maxNum = await QueryMaxMatchNumberAsync(conn);
        return Ok(new
        {
            message = "已儲存至 Neon match_log",
            recordId,
            maxNumber = maxNum,
            nextMatchId = FormatMatchIdByNumber(maxNum + 1)
        });
    }

    [HttpDelete("history/{recordId:long}")]
    public async Task<IActionResult> DeleteHistory(long recordId)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        const string sql = "DELETE FROM match_log WHERE record_id = @record_id;";
        await using var cmd = new NpgsqlCommand(sql, conn);
        cmd.Parameters.AddWithValue("record_id", recordId);
        await cmd.ExecuteNonQueryAsync();

        return Ok(new { message = "已刪除紀錄", recordId });
    }

    [HttpDelete("history")]
    public async Task<IActionResult> ClearAllHistory()
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        const string sql = "DELETE FROM match_log;";
        await using var cmd = new NpgsqlCommand(sql, conn);
        await cmd.ExecuteNonQueryAsync();

        return Ok(new { message = "已清空所有歷史紀錄" });
    }

    private sealed record RawEntryRow(
        long EntryId,
        int RegistrationId,
        string PairingCode,
        string PlayerName,
        string Gender,
        string SkillLevel,
        DateTime CreatedAt,
        string EventCategory,
        int? MatchedRegistrationId,
        string MatchedPartnerName
    );

    [HttpGet("registered-entries")]
    public async Task<IActionResult> GetRegisteredEntries([FromQuery] string? eventCategory = null)
    {
        var rawRows = new List<RawEntryRow>();

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        var sql = @"
            SELECT e.id,
                   e.registration_id,
                   r.pairing_code,
                   r.name,
                   r.gender,
                   r.skill_level,
                   r.created_at,
                   e.event_category,
                   e.matched_registration_id,
                   COALESCE(pr.name, e.matched_partner_name, '') AS partner_name
            FROM registration_entries e
            INNER JOIN registrations r ON e.registration_id = r.id
            LEFT JOIN registrations pr ON e.matched_registration_id = pr.id
        ";

        if (!string.IsNullOrWhiteSpace(eventCategory))
        {
            sql += " WHERE e.event_category = @event_category";
        }

        sql += " ORDER BY e.id ASC;";

        await using var cmd = new NpgsqlCommand(sql, conn);
        if (!string.IsNullOrWhiteSpace(eventCategory))
        {
            cmd.Parameters.AddWithValue("event_category", eventCategory.Trim());
        }

        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            rawRows.Add(new RawEntryRow(
                EntryId: Convert.ToInt64(reader.GetInt32(0)),
                RegistrationId: reader.GetInt32(1),
                PairingCode: reader.IsDBNull(2) ? "" : reader.GetString(2),
                PlayerName: reader.IsDBNull(3) ? "" : reader.GetString(3),
                Gender: reader.IsDBNull(4) ? "" : reader.GetString(4),
                SkillLevel: reader.IsDBNull(5) ? "" : reader.GetString(5),
                CreatedAt: reader.GetDateTime(6),
                EventCategory: reader.IsDBNull(7) ? "" : reader.GetString(7),
                MatchedRegistrationId: reader.IsDBNull(8) ? null : reader.GetInt32(8),
                MatchedPartnerName: reader.IsDBNull(9) ? "" : reader.GetString(9)
            ));
        }

        var list = new List<RegistrationEntryDto>();
        var seenPairs = new HashSet<string>(StringComparer.Ordinal);

        foreach (var row in rawRows)
        {
            var isDoubles = row.EventCategory.Contains("雙");
            var hasMatchedPartner = !string.IsNullOrWhiteSpace(row.MatchedPartnerName);

            if (isDoubles && hasMatchedPartner && row.MatchedRegistrationId.HasValue)
            {
                var minReg = Math.Min(row.RegistrationId, row.MatchedRegistrationId.Value);
                var maxReg = Math.Max(row.RegistrationId, row.MatchedRegistrationId.Value);
                var pairKey = $"{row.EventCategory}::{minReg}_{maxReg}";
                if (!seenPairs.Add(pairKey))
                {
                    continue;
                }
            }

            var displayTeamName = !isDoubles
                ? row.PlayerName
                : hasMatchedPartner
                    ? $"{row.PlayerName} / {row.MatchedPartnerName}"
                    : (!string.IsNullOrWhiteSpace(row.PairingCode)
                        ? $"{row.PlayerName}（待配對 · {row.PairingCode}）"
                        : $"{row.PlayerName}（待配對）");

            list.Add(new RegistrationEntryDto
            {
                EntryId = row.EntryId,
                EventCategory = row.EventCategory,
                RegistrationType = isDoubles ? "doubles" : "singles",
                PairingCode = row.PairingCode,
                PlayerName = row.PlayerName,
                Gender = row.Gender,
                SkillLevel = row.SkillLevel,
                PartnerName = row.MatchedPartnerName,
                MatchedPartnerName = row.MatchedPartnerName,
                DisplayTeamName = displayTeamName,
                CreatedAt = new DateTimeOffset(DateTime.SpecifyKind(row.CreatedAt, DateTimeKind.Utc))
            });
        }

        return Ok(list);
    }

    [HttpDelete("registrations/{entryId:long}")]
    public async Task<IActionResult> DeleteRegistration(long entryId)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        await using var tx = await conn.BeginTransactionAsync();
        try
        {
            int? regId = null;
            string? cat = null;
            int? matchedRegId = null;

            const string lookupSql = @"
                SELECT registration_id, event_category, matched_registration_id
                FROM registration_entries
                WHERE id = @entry_id
                LIMIT 1;";

            await using (var lookupCmd = new NpgsqlCommand(lookupSql, conn, tx))
            {
                lookupCmd.Parameters.AddWithValue("entry_id", Convert.ToInt32(entryId));
                await using var reader = await lookupCmd.ExecuteReaderAsync();
                if (await reader.ReadAsync())
                {
                    regId = reader.GetInt32(0);
                    cat = reader.IsDBNull(1) ? null : reader.GetString(1);
                    matchedRegId = reader.IsDBNull(2) ? null : reader.GetInt32(2);
                }
            }

            if (regId.HasValue && matchedRegId.HasValue && !string.IsNullOrWhiteSpace(cat))
            {
                const string clearPartnerSql = @"
                    UPDATE registration_entries
                    SET matched_registration_id = NULL,
                        matched_partner_name = NULL
                    WHERE registration_id = @matchedRegId
                      AND event_category = @cat
                      AND matched_registration_id = @regId;";

                await using var clearCmd = new NpgsqlCommand(clearPartnerSql, conn, tx);
                clearCmd.Parameters.AddWithValue("matchedRegId", matchedRegId.Value);
                clearCmd.Parameters.AddWithValue("cat", cat);
                clearCmd.Parameters.AddWithValue("regId", regId.Value);
                await clearCmd.ExecuteNonQueryAsync();
            }

            const string sql = "DELETE FROM registration_entries WHERE id = @entry_id;";
            await using var cmd = new NpgsqlCommand(sql, conn, tx);
            cmd.Parameters.AddWithValue("entry_id", Convert.ToInt32(entryId));
            var affected = await cmd.ExecuteNonQueryAsync();

            if (affected == 0)
            {
                await tx.RollbackAsync();
                return NotFound(new { message = "找不到該筆報名資料" });
            }

            await tx.CommitAsync();
            return Ok(new { message = "已刪除報名資料", entryId });
        }
        catch (Exception ex)
        {
            await tx.RollbackAsync();
            return StatusCode(500, new { message = $"刪除失敗：{ex.Message}" });
        }
    }

    [HttpGet("draw-configs")]
    public async Task<IActionResult> GetDrawConfigs()
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        const string sql = @"
            SELECT event_category, pool_count, round_mode, round_label, pools_json, matches_json, playoff_matches_json, playoff_config_json, updated_at
            FROM draw_pools
            ORDER BY event_category ASC;
        ";

        var result = new Dictionary<string, DrawConfigDto>(StringComparer.Ordinal);
        await using var cmd = new NpgsqlCommand(sql, conn);
        await using var reader = await cmd.ExecuteReaderAsync();

        while (await reader.ReadAsync())
        {
            var category = reader.GetString(0);
            var poolCount = reader.GetInt32(1);
            var roundMode = reader.GetString(2);
            var roundLabel = reader.GetString(3);
            var poolsJson = reader.IsDBNull(4) ? "[]" : reader.GetString(4);
            var matchesJson = reader.IsDBNull(5) ? "[]" : reader.GetString(5);
            var playoffMatchesJson = reader.IsDBNull(6) ? "[]" : reader.GetString(6);
            var playoffConfigJson = reader.IsDBNull(7) ? "null" : reader.GetString(7);
            var updatedAt = reader.IsDBNull(8)
                ? DateTimeOffset.UtcNow
                : ConvertToDateTimeOffset(reader.GetValue(8));

            var pools = JsonSerializer.Deserialize<List<JsonElement>>(poolsJson) ?? new List<JsonElement>();
            var matches = JsonSerializer.Deserialize<List<JsonElement>>(matchesJson) ?? new List<JsonElement>();
            var playoffMatches = JsonSerializer.Deserialize<List<JsonElement>>(playoffMatchesJson) ?? new List<JsonElement>();
            JsonElement? playoffConfig = null;
            if (!string.IsNullOrWhiteSpace(playoffConfigJson) && playoffConfigJson != "null")
            {
                playoffConfig = JsonSerializer.Deserialize<JsonElement>(playoffConfigJson);
            }

            result[category] = new DrawConfigDto
            {
                EventCategory = category,
                PoolCount = poolCount,
                RoundMode = roundMode,
                RoundLabel = roundLabel,
                Pools = pools,
                Matches = matches,
                PlayoffMatches = playoffMatches,
                PlayoffConfig = playoffConfig,
                UpdatedAt = updatedAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")
            };
        }

        return Ok(result);
    }

    [HttpPost("draw-configs")]
    public async Task<IActionResult> SaveDrawConfig([FromBody] SaveDrawConfigRequest req)
    {
        var category = (req.EventCategory ?? "").Trim();
        if (string.IsNullOrWhiteSpace(category))
            return BadRequest(new { message = "請提供 eventCategory" });

        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        if (req.IsPlayoff)
        {
            var playoffJson = JsonSerializer.Serialize(req.Matches ?? new List<JsonElement>());
            var playoffConfigJson = req.PlayoffConfig.HasValue
                ? req.PlayoffConfig.Value.GetRawText()
                : null;

            const string upsertPlayoffOnlySql = @"
                INSERT INTO draw_pools (
                    event_category, pool_count, round_mode, round_label, pools_json, matches_json, playoff_matches_json, playoff_config_json, updated_at
                ) VALUES (
                    @event_category, @pool_count, @round_mode, '預賽 / 小組賽', '[]', '[]', @playoff_matches_json, COALESCE(@playoff_config_json, 'null'), NOW()
                )
                ON CONFLICT (event_category) DO UPDATE SET
                    playoff_matches_json = EXCLUDED.playoff_matches_json,
                    playoff_config_json = CASE
                        WHEN @playoff_config_json IS NOT NULL AND @playoff_config_json <> '' AND @playoff_config_json <> 'null'
                        THEN @playoff_config_json
                        ELSE draw_pools.playoff_config_json
                    END,
                    updated_at = NOW()
                RETURNING updated_at;
            ";

            await using var pCmd = new NpgsqlCommand(upsertPlayoffOnlySql, conn);
            pCmd.Parameters.AddWithValue("event_category", category);
            pCmd.Parameters.AddWithValue("pool_count", Math.Max(1, req.PoolCount));
            pCmd.Parameters.AddWithValue("round_mode", string.IsNullOrWhiteSpace(req.RoundMode) ? "single" : req.RoundMode);
            pCmd.Parameters.AddWithValue("playoff_matches_json", playoffJson);
            pCmd.Parameters.AddWithValue("playoff_config_json", (object?)playoffConfigJson ?? DBNull.Value);

            var pUpdated = ConvertToDateTimeOffset(await pCmd.ExecuteScalarAsync());
            return Ok(new
            {
                message = "已儲存複賽對戰至 Neon",
                eventCategory = category,
                updatedAt = pUpdated.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")
            });
        }

        var poolsJson = JsonSerializer.Serialize(req.Pools ?? new List<JsonElement>());
        var matchesJson = JsonSerializer.Serialize(req.Matches ?? new List<JsonElement>());
        var playoffConfigSaveJson = req.PlayoffConfig.HasValue
            ? req.PlayoffConfig.Value.GetRawText()
            : "null";

        const string upsertSql = @"
            INSERT INTO draw_pools (
                event_category, pool_count, round_mode, round_label, pools_json, matches_json, playoff_config_json, updated_at
            ) VALUES (
                @event_category, @pool_count, @round_mode, @round_label, @pools_json, @matches_json, @playoff_config_json, NOW()
            )
            ON CONFLICT (event_category) DO UPDATE SET
                pool_count = EXCLUDED.pool_count,
                round_mode = EXCLUDED.round_mode,
                round_label = EXCLUDED.round_label,
                pools_json = EXCLUDED.pools_json,
                matches_json = EXCLUDED.matches_json,
                playoff_config_json = CASE
                    WHEN EXCLUDED.playoff_config_json IS NOT NULL AND EXCLUDED.playoff_config_json <> '' AND EXCLUDED.playoff_config_json <> 'null'
                    THEN EXCLUDED.playoff_config_json
                    ELSE draw_pools.playoff_config_json
                END,
                updated_at = NOW()
            RETURNING updated_at;
        ";

        await using var cmd = new NpgsqlCommand(upsertSql, conn);
        cmd.Parameters.AddWithValue("event_category", category);
        cmd.Parameters.AddWithValue("pool_count", Math.Max(1, req.PoolCount));
        cmd.Parameters.AddWithValue("round_mode", string.IsNullOrWhiteSpace(req.RoundMode) ? "single" : req.RoundMode);
        cmd.Parameters.AddWithValue("round_label", string.IsNullOrWhiteSpace(req.RoundLabel) ? "預賽 / 小組賽" : req.RoundLabel);
        cmd.Parameters.AddWithValue("pools_json", poolsJson);
        cmd.Parameters.AddWithValue("matches_json", matchesJson);
        cmd.Parameters.AddWithValue("playoff_config_json", playoffConfigSaveJson);

        var updatedAt = ConvertToDateTimeOffset(await cmd.ExecuteScalarAsync());

        return Ok(new
        {
            message = "已儲存抽籤分組設定至 Neon",
            eventCategory = category,
            updatedAt = updatedAt.ToLocalTime().ToString("yyyy/MM/dd HH:mm:ss")
        });
    }

    [HttpDelete("draw-configs")]
    public async Task<IActionResult> DeleteDrawConfig([FromQuery] string? eventCategory = null)
    {
        await using var conn = new NpgsqlConnection(_connectionString);
        await conn.OpenAsync();
        await EnsureSchemaAsync(conn);

        if (!string.IsNullOrWhiteSpace(eventCategory))
        {
            const string delOneSql = "DELETE FROM draw_pools WHERE event_category = @event_category;";
            await using var cmd = new NpgsqlCommand(delOneSql, conn);
            cmd.Parameters.AddWithValue("event_category", eventCategory.Trim());
            await cmd.ExecuteNonQueryAsync();
            return Ok(new { message = "已刪除該組別抽籤設定", eventCategory = eventCategory.Trim() });
        }

        const string delAllSql = "DELETE FROM draw_pools;";
        await using var allCmd = new NpgsqlCommand(delAllSql, conn);
        await allCmd.ExecuteNonQueryAsync();
        return Ok(new { message = "已清空所有抽籤設定" });
    }
}

public class MatchLogDto
{
    public long RecordId { get; set; }
    public string MatchId { get; set; } = "";
    public string CourtId { get; set; } = "";
    public string CourtName { get; set; } = "";
    public string EventCategory { get; set; } = "";
    public string Round { get; set; } = "預賽 / 小組賽";
    public string AssignedAdmin { get; set; } = "";
    public string TeamA { get; set; } = "";
    public string TeamB { get; set; } = "";
    public int ScoreA { get; set; }
    public int ScoreB { get; set; }
    public int SetA { get; set; }
    public int SetB { get; set; }
    public string Winner { get; set; } = "";
    public string Duration { get; set; } = "";
    public string LogType { get; set; } = "FINISHED_RECORD";
    public string Status { get; set; } = "";
    public string SavedAt { get; set; } = "";
}

public class RegistrationEntryDto
{
    public long EntryId { get; set; }
    public string EventCategory { get; set; } = "";
    public string RegistrationType { get; set; } = "doubles";
    public string PairingCode { get; set; } = "";
    public string PlayerName { get; set; } = "";
    public string Gender { get; set; } = "";
    public string SkillLevel { get; set; } = "";
    public string PartnerName { get; set; } = "";
    public string PartnerGender { get; set; } = "";
    public string PartnerSkillLevel { get; set; } = "";
    public string MatchedPartnerName { get; set; } = "";
    public string DisplayTeamName { get; set; } = "";
    public DateTimeOffset CreatedAt { get; set; }
}

public class DrawConfigDto
{
    public string EventCategory { get; set; } = "";
    public int PoolCount { get; set; } = 1;
    public string RoundMode { get; set; } = "single";
    public string RoundLabel { get; set; } = "預賽 / 小組賽";
    public List<JsonElement> Pools { get; set; } = new();
    public List<JsonElement> Matches { get; set; } = new();
    public List<JsonElement> PlayoffMatches { get; set; } = new();
    public JsonElement? PlayoffConfig { get; set; }
    public string UpdatedAt { get; set; } = "";
}

public class SaveDrawConfigRequest
{
    public string EventCategory { get; set; } = "";
    public int PoolCount { get; set; } = 1;
    public string RoundMode { get; set; } = "single";
    public string RoundLabel { get; set; } = "預賽 / 小組賽";
    public bool IsPlayoff { get; set; } = false;
    public JsonElement? PlayoffConfig { get; set; }
    public List<JsonElement>? Pools { get; set; }
    public List<JsonElement>? Matches { get; set; }
}