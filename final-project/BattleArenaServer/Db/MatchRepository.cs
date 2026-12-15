using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using MySqlConnector;

namespace BattleArenaServer
{
    /// <summary>게임 결과 중 한 사람 몫 (match_results 한 줄)</summary>
    public class MatchEntry
    {
        public int    PlayerId { get; set; }   // ★ DB 의 players.id (접속 번호 PlayerId 가 아님)
        public string Nickname { get; set; } = "";
        public int    Score    { get; set; }
        public int    Ranking  { get; set; }
        public int    Kills    { get; set; }
        public int    Revives  { get; set; }
        public int    Downs    { get; set; }
        public bool   Left     { get; set; }   // 끝나기 전에 나감 → 기록은 남기고 승리(wins)는 세지 않음
    }

    /// <summary>게임 하나 (matches 한 줄 + match_results 여러 줄)</summary>
    public class MatchRecord
    {
        public int              RoundNo     { get; set; }
        public DateTime         StartedAt   { get; set; }
        public DateTime         EndedAt     { get; set; }
        public string           Result      { get; set; } = "LOSE";   // "WIN" · "LOSE"
        public int              WaveReached { get; set; }
        public int              CoreHp      { get; set; }
        public int              PlayerCount { get; set; }
        public List<MatchEntry> Entries     { get; set; } = new List<MatchEntry>();

        /// <summary>게임 안에서 일어난 일 (MongoDB 게임 로그로 저장. MySQL 에는 안 넣음)</summary>
        public List<RoundEvent> Events      { get; set; } = new List<RoundEvent>();
    }

    /// <summary>
    /// 게임 안에서 일어난 일 하나
    ///
    ///   종류마다 필요한 칸이 다릅니다.
    ///     wave_start · wave_clear : 웨이브
    ///     kill     : 누가 · 무엇을(slime/runner/brute) · 몇 점 · 어디서
    ///     core_hit : 무엇이 · 어디서 · 남은 코어 HP
    ///     down     : 누가 · 어디서
    ///     revive   : 누가 · 누구를 · 어디서
    ///     win · lose · join
    ///   안 쓰는 칸은 null — MongoDB 문서에는 아예 안 들어갑니다(BsonIgnoreIfNull).
    /// </summary>
    public class RoundEvent
    {
        public double  T      { get; set; }          // 게임 시작부터 몇 초
        public string  Type   { get; set; } = "";
        public string  Who    { get; set; } = "";
        public int?    Wave   { get; set; }
        public string? Enemy  { get; set; }
        public int?    Points { get; set; }
        public int?    X      { get; set; }
        public int?    Y      { get; set; }
        public int?    CoreHp { get; set; }
        public string? Target { get; set; }
    }

    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  게임 결과 저장 — 트랜잭션 (8주차)
    ///
    ///    ① INSERT INTO matches ...         새 게임 번호를 받는다
    ///    ② INSERT INTO match_results ...   참가자 수만큼
    ///    ③ UPDATE players SET 통계 ...      참가자 수만큼
    ///
    ///  중간에 하나라도 실패하면 전부 되돌립니다(ROLLBACK).
    ///  "게임은 있는데 결과가 없는" 반쪽 기록이나, 기록과 통계가 어긋나는 일을 막습니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class MatchRepository
    {
        /// <summary>게임 하나를 저장하고 새 게임 번호(matches.id)를 돌려줍니다</summary>
        public static async Task<long> SaveAsync(MatchRecord match)
        {
            await using MySqlConnection conn = await Db.OpenAsync();
            await using MySqlTransaction tx = await conn.BeginTransactionAsync();

            try
            {
                // ① 게임
                await using var insertMatch = new MySqlCommand(
                    "INSERT INTO matches (started_at, ended_at, result, wave_reached, core_hp, player_count) " +
                    "VALUES (@start, @end, @result, @wave, @core, @count)", conn, tx);
                insertMatch.Parameters.AddWithValue("@start",  match.StartedAt);
                insertMatch.Parameters.AddWithValue("@end",    match.EndedAt);
                insertMatch.Parameters.AddWithValue("@result", match.Result);
                insertMatch.Parameters.AddWithValue("@wave",   match.WaveReached);
                insertMatch.Parameters.AddWithValue("@core",   match.CoreHp);
                insertMatch.Parameters.AddWithValue("@count",  match.PlayerCount);
                await insertMatch.ExecuteNonQueryAsync();

                long matchId = insertMatch.LastInsertedId;
                int  win     = match.Result == "WIN" ? 1 : 0;

                foreach (MatchEntry e in match.Entries)
                {
                    // ② 결과 한 줄
                    await using var insertResult = new MySqlCommand(
                        "INSERT INTO match_results (match_id, player_id, score, ranking, kills, revives, downs) " +
                        "VALUES (@m, @p, @s, @r, @k, @rv, @d)", conn, tx);
                    insertResult.Parameters.AddWithValue("@m",  matchId);
                    insertResult.Parameters.AddWithValue("@p",  e.PlayerId);
                    insertResult.Parameters.AddWithValue("@s",  e.Score);
                    insertResult.Parameters.AddWithValue("@r",  e.Ranking);
                    insertResult.Parameters.AddWithValue("@k",  e.Kills);
                    insertResult.Parameters.AddWithValue("@rv", e.Revives);
                    insertResult.Parameters.AddWithValue("@d",  e.Downs);
                    await insertResult.ExecuteNonQueryAsync();

                    // ③ 통계
                    await using var updatePlayer = new MySqlCommand(
                        "UPDATE players SET " +
                        "  total_score  = total_score + @s, " +
                        "  best_score   = GREATEST(best_score, @s), " +
                        "  best_wave    = GREATEST(best_wave, @w), " +
                        "  total_kills  = total_kills + @k, " +
                        "  wins         = wins + @win, " +
                        "  games_played = games_played + 1 " +
                        "WHERE id = @p", conn, tx);
                    updatePlayer.Parameters.AddWithValue("@s",   e.Score);
                    updatePlayer.Parameters.AddWithValue("@w",   match.WaveReached);
                    updatePlayer.Parameters.AddWithValue("@k",   e.Kills);
                    updatePlayer.Parameters.AddWithValue("@win", e.Left ? 0 : win);   // 중간에 나간 사람은 승리로 세지 않음
                    updatePlayer.Parameters.AddWithValue("@p",   e.PlayerId);
                    await updatePlayer.ExecuteNonQueryAsync();
                }

                await tx.CommitAsync();
                return matchId;
            }
            catch
            {
                await tx.RollbackAsync();
                throw;      // 저장 큐에 실패를 알립니다 (재시도)
            }
        }
    }
}
