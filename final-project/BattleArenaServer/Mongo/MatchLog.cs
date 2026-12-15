using System;
using System.Collections.Generic;
using System.Linq;
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;

namespace BattleArenaServer
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  게임 로그 문서 — MongoDB battlearena_final.match_logs 에 이 모양 그대로 들어갑니다
    ///
    ///  {
    ///    "_id"          : ObjectId("…"),
    ///    "match_id"     : 7,                   ← MySQL matches.id (두 DB 를 잇는 고리)
    ///    "round_no"     : 3,
    ///    "result"       : "WIN",
    ///    "wave_reached" : 5,  "core_hp": 12,
    ///    "started_at"   : ISODate("…"), "ended_at": ISODate("…"),
    ///    "players"      : [ { "db_id": 1, "nickname": "홍길동", "score": 230, "ranking": 1,
    ///                         "kills": 14, "revives": 1, "downs": 0 }, … ],
    ///    "events"       : [ { "t": 5.0, "type": "wave_start", "wave": 1 },
    ///                       { "t": 6.2, "type": "kill", "who": "홍길동", "wave": 1, "enemy": "slime", "points": 10, "x": 3, "y": 0 },
    ///                       { "t": 9.8, "type": "core_hit", "wave": 1, "enemy": "runner", "x": 8, "y": 4, "core_hp": 19 },
    ///                       { "t": 12.1, "type": "revive", "who": "김철수", "target": "홍길동", "x": 8, "y": 5 }, … ]
    ///  }
    ///
    ///  ★ 사건마다 필요한 칸이 다릅니다 (kill 은 enemy · points, revive 는 target …)
    ///    MySQL 이라면 칸을 전부 만들어 NULL 로 채우거나 사건 종류마다 테이블을 나눠야 합니다.
    ///    MongoDB 는 null 인 칸을 아예 안 넣습니다 (BsonIgnoreIfNull).
    ///
    ///  ★ 한 게임에 딸린 players · events 는 문서 하나에 "품습니다"(임베드).
    ///    게임 단위로 통째로 쓰고 통째로 읽으니까 JOIN 이 필요 없습니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    [BsonIgnoreExtraElements]
    public class MatchLog
    {
        [BsonId]                      public ObjectId        Id          { get; set; }
        [BsonElement("match_id")]     public long            MatchId     { get; set; }
        [BsonElement("round_no")]     public int             RoundNo     { get; set; }
        [BsonElement("result")]       public string          Result      { get; set; } = "";
        [BsonElement("wave_reached")] public int             WaveReached { get; set; }
        [BsonElement("core_hp")]      public int             CoreHp      { get; set; }
        [BsonElement("started_at")]   public DateTime        StartedAt   { get; set; }
        [BsonElement("ended_at")]     public DateTime        EndedAt     { get; set; }
        [BsonElement("players")]      public List<LogPlayer> Players     { get; set; } = new List<LogPlayer>();
        [BsonElement("events")]       public List<LogEvent>  Events      { get; set; } = new List<LogEvent>();

        /// <summary>저장 큐의 MatchRecord + MySQL 게임 번호 → 게임 로그 문서</summary>
        public static MatchLog From(MatchRecord m, long matchId) => new MatchLog
        {
            MatchId     = matchId,
            RoundNo     = m.RoundNo,
            Result      = m.Result,
            WaveReached = m.WaveReached,
            CoreHp      = m.CoreHp,
            StartedAt   = m.StartedAt.ToUniversalTime(),
            EndedAt     = m.EndedAt.ToUniversalTime(),
            Players     = m.Entries.Select(e => new LogPlayer
            {
                DbId = e.PlayerId, Nickname = e.Nickname, Score = e.Score, Ranking = e.Ranking,
                Kills = e.Kills, Revives = e.Revives, Downs = e.Downs, Left = e.Left,
            }).ToList(),
            Events      = m.Events.Select(e => new LogEvent
            {
                T = e.T, Type = e.Type, Who = string.IsNullOrEmpty(e.Who) ? null : e.Who,
                Wave = e.Wave, Enemy = e.Enemy, Points = e.Points, X = e.X, Y = e.Y,
                CoreHp = e.CoreHp, Target = e.Target,
            }).ToList(),
        };
    }

    [BsonIgnoreExtraElements]
    public class LogPlayer
    {
        [BsonElement("db_id")]    public int    DbId     { get; set; }
        [BsonElement("nickname")] public string Nickname { get; set; } = "";
        [BsonElement("score")]    public int    Score    { get; set; }
        [BsonElement("ranking")]  public int    Ranking  { get; set; }
        [BsonElement("kills")]    public int    Kills    { get; set; }
        [BsonElement("revives")]  public int    Revives  { get; set; }
        [BsonElement("downs")]    public int    Downs    { get; set; }
        [BsonElement("left"), BsonIgnoreIfDefault] public bool Left { get; set; }   // 끝나기 전에 나간 사람만 true 로 남김
    }

    [BsonIgnoreExtraElements]
    public class LogEvent
    {
        [BsonElement("t")]                         public double  T      { get; set; }
        [BsonElement("type")]                      public string  Type   { get; set; } = "";
        [BsonElement("who"),     BsonIgnoreIfNull] public string? Who    { get; set; }
        [BsonElement("wave"),    BsonIgnoreIfNull] public int?    Wave   { get; set; }
        [BsonElement("enemy"),   BsonIgnoreIfNull] public string? Enemy  { get; set; }
        [BsonElement("points"),  BsonIgnoreIfNull] public int?    Points { get; set; }
        [BsonElement("x"),       BsonIgnoreIfNull] public int?    X      { get; set; }
        [BsonElement("y"),       BsonIgnoreIfNull] public int?    Y      { get; set; }
        [BsonElement("core_hp"), BsonIgnoreIfNull] public int?    CoreHp { get; set; }
        [BsonElement("target"),  BsonIgnoreIfNull] public string? Target { get; set; }
    }
}
