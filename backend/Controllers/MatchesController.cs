using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

namespace ScoreBoard.Api.Controllers
{
    [ApiController]
    [Route("api/[controller]")]
    public class MatchesController : ControllerBase
    {
        private readonly NpgsqlDataSource? _dataSource;
        private readonly string? _rawConnectionString;

        public MatchesController(IConfiguration configuration, NpgsqlDataSource? dataSource = null)
        {
            _dataSource = dataSource;
            _rawConnectionString = configuration.GetConnectionString("DefaultConnection")
                ?? Environment.GetEnvironmentVariable("DATABASE_URL");
        }

        private async Task<NpgsqlConnection> OpenDbConnectionAsync()
        {
            if (_dataSource != null)
            {
                return await _dataSource.OpenConnectionAsync();
            }

            if (string.IsNullOrWhiteSpace(_rawConnectionString))
            {
                throw new InvalidOperationException("缺少資料庫連線字串（DefaultConnection 或 DATABASE_URL）");
            }

            var normalized = NormalizePostgresConnectionString(_rawConnectionString);
            var conn = new NpgsqlConnection(normalized);
            await conn.OpenAsync();
            return conn;
        }

        private static string NormalizePostgresConnectionString(string conn)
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
            var port = uri.Port > 0 ? uri.Port : 5432;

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

            return $"Host={uri.Host};Port={port};Database={database};Username={username};Password={password};SSL Mode={sslMode};Trust Server Certificate=true";
        }

        // 取得目前 DB 中出現過的所有 match_id，並算出下一個預設 match_id
        [HttpGet("next-id")]
        public async Task<IActionResult> GetNextMatchId()
        {
            var existingIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            int maxNumber = 0;

            await using var conn = await OpenDbConnectionAsync();

            const string sqlMatches = @"
                SELECT DISTINCT match_id
                FROM matches
                WHERE match_id IS NOT NULL AND match_id <> '';";

            await using (var cmd1 = new NpgsqlCommand(sqlMatches, conn))
            await using (var reader1 = await cmd1.ExecuteReaderAsync())
            {
                while (await reader1.ReadAsync())
                {
                    var id = reader1.GetString(0).Trim();
                    if (!string.IsNullOrEmpty(id))
                    {
                        existingIds.Add(id);
                        var num = ExtractTrailingNumber(id);
                        if (num > maxNumber) maxNumber = num;
                    }
                }
            }

            const string sqlLogs = @"
                SELECT DISTINCT match_id
                FROM match_logs
                WHERE match_id IS NOT NULL AND match_id <> '';";

            await using (var cmd2 = new NpgsqlCommand(sqlLogs, conn))
            await using (var reader2 = await cmd2.ExecuteReaderAsync())
            {
                while (await reader2.ReadAsync())
                {
                    var id = reader2.GetString(0).Trim();
                    if (!string.IsNullOrEmpty(id))
                    {
                        existingIds.Add(id);
                        var num = ExtractTrailingNumber(id);
                        if (num > maxNumber) maxNumber = num;
                    }
                }
            }

            int nextNum = maxNumber + 1;
            string nextMatchId = FormatMatchId(nextNum);

            return Ok(new
            {
                maxNumber,
                nextNumber = nextNum,
                nextMatchId,
                existingIds = existingIds.OrderBy(x => x).ToList()
            });
        }

        // 一鍵清空 DB 紀錄（match_logs 與 matches）
        [HttpDelete("clear-all")]
        public async Task<IActionResult> ClearAll()
        {
            await using var conn = await OpenDbConnectionAsync();

            await using var tx = await conn.BeginTransactionAsync();
            try
            {
                await using var cmdLogs = new NpgsqlCommand("DELETE FROM match_logs;", conn, tx);
                await cmdLogs.ExecuteNonQueryAsync();

                await using var cmdMatches = new NpgsqlCommand("DELETE FROM matches;", conn, tx);
                await cmdMatches.ExecuteNonQueryAsync();

                await tx.CommitAsync();
                return Ok(new { message = "已清空資料庫所有賽事與紀錄" });
            }
            catch (Exception ex)
            {
                await tx.RollbackAsync();
                return StatusCode(500, new { message = "清空資料庫失敗", error = ex.Message });
            }
        }

        private static int ExtractTrailingNumber(string matchId)
        {
            var match = Regex.Match(matchId, @"(\d+)$");
            return match.Success && int.TryParse(match.Groups[1].Value, out var n) ? n : 0;
        }

        private static string FormatMatchId(int number)
        {
            return number < 10 ? $"match_0{number}" : $"match_{number}";
        }
    }
}