using Microsoft.AspNetCore.Mvc;
using Npgsql;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace ScoreBoard.Api.Controllers
{
    [ApiController]
    [Route("api/matches/history")]
    public class MatchHistoryController : ControllerBase
    {
        private readonly NpgsqlDataSource? _dataSource;

        public MatchHistoryController(NpgsqlDataSource? dataSource = null)
        {
            _dataSource = dataSource;
        }

        public class HistoryRecordDto
        {
            public long RecordId { get; set; }
            public string MatchId { get; set; } = "";
            public string CourtId { get; set; } = "";
            public string CourtName { get; set; } = "";
            public string AssignedAdmin { get; set; } = "尚未指派";
            public string TeamA { get; set; } = "";
            public string TeamB { get; set; } = "";
            public int ScoreA { get; set; }
            public int ScoreB { get; set; }
            public int SetA { get; set; }
            public int SetB { get; set; }
            public string Winner { get; set; } = "平手";
            public string Duration { get; set; } = "00:00";
            public string LogType { get; set; } = "FINISHED_RECORD";
            public string Status { get; set; } = "已結束";
            public string SavedAt { get; set; } = "";
        }

        [HttpGet]
        public async Task<IActionResult> GetHistory()
        {
            if (_dataSource == null)
            {
                return Ok(Array.Empty<HistoryRecordDto>());
            }

            var list = new List<HistoryRecordDto>();
            await using var conn = await _dataSource.OpenConnectionAsync();
            const string sql = @"
                SELECT record_id, match_id, court_id, court_name, assigned_admin,
                       team_a, team_b, score_a, score_b, set_a, set_b,
                       winner, duration, log_type, status, saved_at
                FROM match_logs
                WHERE log_type = 'FINISHED_RECORD'
                ORDER BY record_id DESC;";

            await using var cmd = new NpgsqlCommand(sql, conn);
            await using var reader = await cmd.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                list.Add(new HistoryRecordDto
                {
                    RecordId = reader.GetInt64(0),
                    MatchId = reader.IsDBNull(1) ? "" : reader.GetString(1),
                    CourtId = reader.IsDBNull(2) ? "" : reader.GetString(2),
                    CourtName = reader.IsDBNull(3) ? "" : reader.GetString(3),
                    AssignedAdmin = reader.IsDBNull(4) ? "尚未指派" : reader.GetString(4),
                    TeamA = reader.IsDBNull(5) ? "" : reader.GetString(5),
                    TeamB = reader.IsDBNull(6) ? "" : reader.GetString(6),
                    ScoreA = reader.GetInt32(7),
                    ScoreB = reader.GetInt32(8),
                    SetA = reader.GetInt32(9),
                    SetB = reader.GetInt32(10),
                    Winner = reader.IsDBNull(11) ? "平手" : reader.GetString(11),
                    Duration = reader.IsDBNull(12) ? "00:00" : reader.GetString(12),
                    LogType = reader.IsDBNull(13) ? "FINISHED_RECORD" : reader.GetString(13),
                    Status = reader.IsDBNull(14) ? "已結束" : reader.GetString(14),
                    SavedAt = reader.IsDBNull(15) ? "" : reader.GetString(15)
                });
            }

            return Ok(list);
        }

        [HttpPost]
        public async Task<IActionResult> SaveHistory([FromBody] HistoryRecordDto dto)
        {
            if (_dataSource == null)
            {
                return StatusCode(503, "資料庫尚未連線");
            }

            await using var conn = await _dataSource.OpenConnectionAsync();
            const string sql = @"
                INSERT INTO match_logs (
                    record_id, match_id, court_id, court_name, assigned_admin,
                    team_a, team_b, score_a, score_b, set_a, set_b,
                    winner, duration, log_type, status, saved_at
                )
                VALUES (
                    @record_id, @match_id, @court_id, @court_name, @assigned_admin,
                    @team_a, @team_b, @score_a, @score_b, @set_a, @set_b,
                    @winner, @duration, @log_type, @status, @saved_at
                )
                ON CONFLICT (record_id) DO UPDATE SET
                    assigned_admin = EXCLUDED.assigned_admin,
                    team_a = EXCLUDED.team_a,
                    team_b = EXCLUDED.team_b,
                    score_a = EXCLUDED.score_a,
                    score_b = EXCLUDED.score_b,
                    set_a = EXCLUDED.set_a,
                    set_b = EXCLUDED.set_b,
                    winner = EXCLUDED.winner,
                    duration = EXCLUDED.duration,
                    saved_at = EXCLUDED.saved_at;";

            await using var cmd = new NpgsqlCommand(sql, conn);
            cmd.Parameters.AddWithValue("record_id", dto.RecordId);
            cmd.Parameters.AddWithValue("match_id", dto.MatchId);
            cmd.Parameters.AddWithValue("court_id", dto.CourtId);
            cmd.Parameters.AddWithValue("court_name", dto.CourtName);
            cmd.Parameters.AddWithValue("assigned_admin", dto.AssignedAdmin);
            cmd.Parameters.AddWithValue("team_a", dto.TeamA);
            cmd.Parameters.AddWithValue("team_b", dto.TeamB);
            cmd.Parameters.AddWithValue("score_a", dto.ScoreA);
            cmd.Parameters.AddWithValue("score_b", dto.ScoreB);
            cmd.Parameters.AddWithValue("set_a", dto.SetA);
            cmd.Parameters.AddWithValue("set_b", dto.SetB);
            cmd.Parameters.AddWithValue("winner", dto.Winner);
            cmd.Parameters.AddWithValue("duration", dto.Duration);
            cmd.Parameters.AddWithValue("log_type", string.IsNullOrWhiteSpace(dto.LogType) ? "FINISHED_RECORD" : dto.LogType);
            cmd.Parameters.AddWithValue("status", string.IsNullOrWhiteSpace(dto.Status) ? "已結束" : dto.Status);
            cmd.Parameters.AddWithValue("saved_at", dto.SavedAt);

            await cmd.ExecuteNonQueryAsync();
            return Ok(dto);
        }

        [HttpDelete("{recordId:long}")]
        public async Task<IActionResult> DeleteHistory(long recordId)
        {
            if (_dataSource == null) return Ok();
            await using var conn = await _dataSource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand("DELETE FROM match_logs WHERE record_id = @record_id;", conn);
            cmd.Parameters.AddWithValue("record_id", recordId);
            await cmd.ExecuteNonQueryAsync();
            return NoContent();
        }

        [HttpDelete]
        public async Task<IActionResult> ClearHistory()
        {
            if (_dataSource == null) return Ok();
            await using var conn = await _dataSource.OpenConnectionAsync();
            await using var cmd = new NpgsqlCommand("DELETE FROM match_logs WHERE log_type = 'FINISHED_RECORD';", conn);
            await cmd.ExecuteNonQueryAsync();
            return NoContent();
        }
    }
}