using Microsoft.AspNetCore.SignalR;
using Npgsql;
using System;
using System.Collections.Concurrent;
using System.Threading.Tasks;

namespace ScoreBoard.Api.Hubs
{
    public class MatchState
    {
        public string CourtId { get; set; } = "";
        public string MatchId { get; set; } = "";
        public int TeamAScore { get; set; } = 0;
        public int TeamBScore { get; set; } = 0;
        public int SetA { get; set; } = 0;
        public int SetB { get; set; } = 0;
        public int CurrentSet { get; set; } = 1;
        public string Server { get; set; } = "A";
        public string TeamAName { get; set; } = "";
        public string TeamBName { get; set; } = "";
        public string Status { get; set; } = "準備中";
        public int ElapsedSeconds { get; set; } = 0;
        public string EventCategory { get; set; } = "";
        public string RefereeName { get; set; } = "";
        public bool IsSwapped { get; set; } = false;
        public bool IsReadyForReferee { get; set; } = false;
    }

    public class ScoreHub : Hub
    {
        private static readonly ConcurrentDictionary<string, MatchState> _courts = new();
        private readonly NpgsqlDataSource? _dataSource;
        private static volatile bool _schemaEnsured = false;

        public ScoreHub(NpgsqlDataSource? dataSource = null)
        {
            _dataSource = dataSource;
        }

        private async Task EnsureMatchColumnsAsync(NpgsqlConnection conn)
        {
            if (_schemaEnsured) return;

            const string alterSql = @"
                ALTER TABLE matches ADD COLUMN IF NOT EXISTS referee_name TEXT NOT NULL DEFAULT '';
                ALTER TABLE matches ADD COLUMN IF NOT EXISTS is_swapped BOOLEAN NOT NULL DEFAULT FALSE;";

            await using var cmd = new NpgsqlCommand(alterSql, conn);
            await cmd.ExecuteNonQueryAsync();
            _schemaEnsured = true;
        }

        public async Task JoinCourt(string courtId)
        {
            await Groups.AddToGroupAsync(Context.ConnectionId, courtId);
        }

        public async Task LeaveCourt(string courtId)
        {
            await Groups.RemoveFromGroupAsync(Context.ConnectionId, courtId);
        }

        public async Task<MatchState> GetCourtInfo(string courtId)
        {
            if (_courts.TryGetValue(courtId, out var cached))
            {
                return cached;
            }

            if (_dataSource != null)
            {
                try
                {
                    await using var conn = await _dataSource.OpenConnectionAsync();
                    await EnsureMatchColumnsAsync(conn);

                    const string selectSql = @"
                        SELECT court_id, match_id, team_a_score, team_b_score,
                               team_a_sets, team_b_sets, current_set, serving_team,
                               team_a_name, team_b_name, status, elapsed_seconds,
                               referee_name, is_swapped
                        FROM matches
                        WHERE court_id = @court_id
                        ORDER BY updated_at DESC
                        LIMIT 1;";

                    await using var cmd = new NpgsqlCommand(selectSql, conn);
                    cmd.Parameters.AddWithValue("court_id", courtId);

                    await using var reader = await cmd.ExecuteReaderAsync();
                    if (await reader.ReadAsync())
                    {
                        var dbState = new MatchState
                        {
                            CourtId = reader.IsDBNull(0) ? courtId : reader.GetString(0),
                            MatchId = reader.IsDBNull(1) ? "" : reader.GetString(1),
                            TeamAScore = reader.GetInt32(2),
                            TeamBScore = reader.GetInt32(3),
                            SetA = reader.GetInt32(4),
                            SetB = reader.GetInt32(5),
                            CurrentSet = reader.GetInt32(6),
                            Server = reader.IsDBNull(7) ? "A" : reader.GetString(7),
                            TeamAName = reader.IsDBNull(8) ? "" : reader.GetString(8),
                            TeamBName = reader.IsDBNull(9) ? "" : reader.GetString(9),
                            Status = reader.IsDBNull(10) ? "準備中" : reader.GetString(10),
                            ElapsedSeconds = reader.GetInt32(11),
                            RefereeName = reader.IsDBNull(12) ? "" : reader.GetString(12),
                            IsSwapped = !reader.IsDBNull(13) && reader.GetBoolean(13),
                            IsReadyForReferee = false
                        };

                        _courts[courtId] = dbState;
                        return dbState;
                    }
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[Neon 讀取失敗] {courtId}: {ex.Message}");
                }
            }

            var defaultState = new MatchState
            {
                CourtId = courtId,
                MatchId = courtId == "court_1" ? "match_01" : courtId == "court_2" ? "match_02" : "match_03",
                TeamAName = "",
                TeamBName = "",
                RefereeName = "",
                IsSwapped = false
            };

            _courts[courtId] = defaultState;
            await SaveToNeonAsync(defaultState);
            return defaultState;
        }

        public async Task UpdateScore(MatchState state)
        {
            if (string.IsNullOrWhiteSpace(state.CourtId) || string.IsNullOrWhiteSpace(state.MatchId)) return;

            state.RefereeName = (state.RefereeName ?? "").Trim();
            _courts[state.CourtId] = state;
            await SaveToNeonAsync(state);

            // 只有按下管理端的「儲存比賽紀錄」才寫入 match_logs，裁判端結束比賽時不自動寫入 log
            await Clients.Group(state.CourtId).SendAsync("ReceiveScoreUpdate", state);
        }

        private async Task SaveToNeonAsync(MatchState state)
        {
            if (_dataSource == null) return;

            try
            {
                await using var conn = await _dataSource.OpenConnectionAsync();
                await EnsureMatchColumnsAsync(conn);

                const string upsertSql = @"
                    INSERT INTO matches (
                        match_id, court_id, team_a_score, team_b_score,
                        team_a_sets, team_b_sets, current_set, serving_team,
                        team_a_name, team_b_name, status, elapsed_seconds,
                        referee_name, is_swapped, updated_at
                    )
                    VALUES (
                        @match_id, @court_id, @team_a_score, @team_b_score,
                        @team_a_sets, @team_b_sets, @current_set, @serving_team,
                        @team_a_name, @team_b_name, @status, @elapsed_seconds,
                        @referee_name, @is_swapped, CURRENT_TIMESTAMP
                    )
                    ON CONFLICT (match_id) DO UPDATE SET
                        court_id = EXCLUDED.court_id,
                        team_a_score = EXCLUDED.team_a_score,
                        team_b_score = EXCLUDED.team_b_score,
                        team_a_sets = EXCLUDED.team_a_sets,
                        team_b_sets = EXCLUDED.team_b_sets,
                        current_set = EXCLUDED.current_set,
                        serving_team = EXCLUDED.serving_team,
                        team_a_name = EXCLUDED.team_a_name,
                        team_b_name = EXCLUDED.team_b_name,
                        status = EXCLUDED.status,
                        elapsed_seconds = EXCLUDED.elapsed_seconds,
                        referee_name = EXCLUDED.referee_name,
                        is_swapped = EXCLUDED.is_swapped,
                        updated_at = CURRENT_TIMESTAMP;";

                await using var cmd = new NpgsqlCommand(upsertSql, conn);
                cmd.Parameters.AddWithValue("match_id", state.MatchId);
                cmd.Parameters.AddWithValue("court_id", state.CourtId);
                cmd.Parameters.AddWithValue("team_a_score", state.TeamAScore);
                cmd.Parameters.AddWithValue("team_b_score", state.TeamBScore);
                cmd.Parameters.AddWithValue("team_a_sets", state.SetA);
                cmd.Parameters.AddWithValue("team_b_sets", state.SetB);
                cmd.Parameters.AddWithValue("current_set", state.CurrentSet);
                cmd.Parameters.AddWithValue("serving_team", string.IsNullOrWhiteSpace(state.Server) ? "A" : state.Server);
                cmd.Parameters.AddWithValue("team_a_name", state.TeamAName ?? "");
                cmd.Parameters.AddWithValue("team_b_name", state.TeamBName ?? "");
                cmd.Parameters.AddWithValue("status", string.IsNullOrWhiteSpace(state.Status) ? "準備中" : state.Status);
                cmd.Parameters.AddWithValue("elapsed_seconds", state.ElapsedSeconds);
                cmd.Parameters.AddWithValue("referee_name", state.RefereeName ?? "");
                cmd.Parameters.AddWithValue("is_swapped", state.IsSwapped);

                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Neon 寫入失敗] {state.MatchId} ({state.CourtId}): {ex.Message}");
            }
        }

        private async Task AppendMatchEndLogAsync(MatchState state)
        {
            if (_dataSource == null) return;

            try
            {
                var winner = "平手";
                if (state.SetA > state.SetB) winner = state.TeamAName;
                else if (state.SetB > state.SetA) winner = state.TeamBName;
                else if (state.TeamAScore > state.TeamBScore) winner = state.TeamAName;
                else if (state.TeamBScore > state.TeamAScore) winner = state.TeamBName;

                var mins = state.ElapsedSeconds / 60;
                var secs = state.ElapsedSeconds % 60;
                var duration = $"{mins:00}:{secs:00}";
                var nowStr = DateTime.Now.ToString("yyyy/MM/dd HH:mm");
                var recordId = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();

                await using var conn = await _dataSource.OpenConnectionAsync();
                const string insertLogSql = @"
                    INSERT INTO match_logs (
                        record_id, match_id, court_id, court_name, assigned_admin,
                        team_a, team_b, score_a, score_b, set_a, set_b,
                        winner, duration, log_type, status, saved_at
                    )
                    VALUES (
                        @record_id, @match_id, @court_id, @court_name, @assigned_admin,
                        @team_a, @team_b, @score_a, @score_b, @set_a, @set_b,
                        @winner, @duration, 'MATCH_ENDED', @status, @saved_at
                    )
                    ON CONFLICT (record_id) DO NOTHING;";

                await using var cmd = new NpgsqlCommand(insertLogSql, conn);
                cmd.Parameters.AddWithValue("record_id", recordId);
                cmd.Parameters.AddWithValue("match_id", state.MatchId);
                cmd.Parameters.AddWithValue("court_id", state.CourtId);
                cmd.Parameters.AddWithValue("court_name", state.CourtId);
                cmd.Parameters.AddWithValue("assigned_admin", "裁判端結束");
                cmd.Parameters.AddWithValue("team_a", state.TeamAName);
                cmd.Parameters.AddWithValue("team_b", state.TeamBName);
                cmd.Parameters.AddWithValue("score_a", state.TeamAScore);
                cmd.Parameters.AddWithValue("score_b", state.TeamBScore);
                cmd.Parameters.AddWithValue("set_a", state.SetA);
                cmd.Parameters.AddWithValue("set_b", state.SetB);
                cmd.Parameters.AddWithValue("winner", winner);
                cmd.Parameters.AddWithValue("duration", duration);
                cmd.Parameters.AddWithValue("status", state.Status);
                cmd.Parameters.AddWithValue("saved_at", nowStr);

                await cmd.ExecuteNonQueryAsync();
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[Neon 寫入 match_logs 失敗] {state.MatchId}: {ex.Message}");
            }
        }
    }
}