namespace BattleArenaServer
{
    /// <summary>
    /// TCP 패킷 종류 (JSON 의 "Type" 값)
    ///
    /// ── 기말 프로젝트 : 코어 디펜스 협동 모드 ──
    ///
    ///   놓치면 안 되는 것만 TCP 로 보냅니다.
    ///     게임 시작 · 끝 · 웨이브 · 처치 · 쓰러짐 · 부활 · 코어 피격 · 점수판
    ///
    ///   매 틱 바뀌는 위치 · 적 · 총알 · 코어 HP 는 UDP 로 보냅니다 (아래 UdpPacket).
    /// </summary>
    public static class PacketType
    {
        // ── 클라이언트 → 서버 ──
        public const int LOGIN = 1;
        public const int CHAT  = 2;

        // ── 서버 → 클라이언트 ──
        public const int WELCOME    = 11;
        public const int CHAT_ECHO  = 12;
        public const int PLAYER_IN  = 20;
        public const int PLAYER_OUT = 21;

        public const int SCORE = 31;   // 전체 점수판 "id,닉네임,점수|..."

        public const int ROUND_START = 40;   // 게임 시작 (웨이브 수 · 코어 HP)
        public const int ROUND_END   = 41;   // 게임 끝   (승패 · 최종 순위)

        public const int WAVE  = 50;   // 웨이브 준비 · 시작 · 클리어
        public const int EVENT = 51;   // 처치 · 쓰러짐 · 부활 · 코어 피격
    }

    /// <summary>
    /// UDP 메시지 머리글
    ///
    ///   클라 → 서버
    ///     MOVE|플레이어ID|시퀀스|dx|dy          이동 방향 (-1, 0, 1)
    ///     FIRE|플레이어ID|시퀀스|dx|dy          조준 방향 (-1, 0, 1 · 8방향)
    ///     USE|플레이어ID|시퀀스|mode|0          들고 있는 파워업 쓰기 (mode 0 = 나에게 · 1 = 팀에게)
    ///
    ///   서버 → 클라 (매 틱)
    ///     STATE|ackSeq|id,닉,x,y,hp,쓰러짐,부활%,점수,보유파워업,보호막,멀티샷남은초|...
    ///     GAME|단계|웨이브|총웨이브|코어HP|코어최대|남은적|남은초
    ///     ENEMIES|id,x,y,종류,hp|...
    ///     BULLETS|id,x,y,쏜사람id|...
    ///     ITEMS|id,x,y,종류|...                 바닥에 떨어진 파워업
    /// </summary>
    public static class UdpPacket
    {
        public const string MOVE    = "MOVE";
        public const string FIRE    = "FIRE";
        public const string USE     = "USE";       // 파워업 쓰기 (SELF / TEAM)
        public const string STATE   = "STATE";
        public const string GAME    = "GAME";
        public const string ENEMIES = "ENEMIES";
        public const string BULLETS = "BULLETS";
        public const string ITEMS   = "ITEMS";     // 바닥에 떨어진 파워업
    }

    // ═══════════════════════════════════════
    // 클라이언트 → 서버
    // ═══════════════════════════════════════

    public class LoginPacket
    {
        public int    Type     { get; set; } = PacketType.LOGIN;
        public string Nickname { get; set; } = "";
    }

    public class ChatPacket
    {
        public int    Type    { get; set; } = PacketType.CHAT;
        public string Message { get; set; } = "";
    }

    // ═══════════════════════════════════════
    // 서버 → 클라이언트
    // ═══════════════════════════════════════

    public class WelcomePacket
    {
        public int    Type     { get; set; } = PacketType.WELCOME;
        public int    PlayerId { get; set; }
        public string Message  { get; set; } = "";

        public string Nickname  { get; set; } = "";
        public int    BestScore { get; set; }
        public int    BestWave  { get; set; }
    }

    public class ChatEchoPacket
    {
        public int    Type     { get; set; } = PacketType.CHAT_ECHO;
        public string Nickname { get; set; } = "";
        public string Message  { get; set; } = "";
    }

    public class NoticePacket
    {
        public int    Type    { get; set; }
        public string Message { get; set; } = "";
    }

    public class ScorePacket
    {
        public int    Type  { get; set; } = PacketType.SCORE;
        public string Board { get; set; } = "";
    }

    /// <summary>게임 시작 — 중간에 들어온 사람에게도 보냅니다</summary>
    public class RoundStartPacket
    {
        public int Type      { get; set; } = PacketType.ROUND_START;
        public int RoundNo   { get; set; }
        public int Wave      { get; set; }          // 지금 웨이브 (시작 직후는 0)
        public int WaveCount { get; set; }
        public int CoreMaxHp { get; set; }
    }

    /// <summary>
    /// 게임 끝
    ///
    ///   Board  "순위,닉네임,점수,처치,부활|..."
    ///   Result "WIN" · "LOSE"
    /// </summary>
    public class RoundEndPacket
    {
        public int    Type      { get; set; } = PacketType.ROUND_END;
        public int    RoundNo   { get; set; }
        public string Board     { get; set; } = "";
        public int    NextInSec { get; set; }
        public string Result    { get; set; } = "";
        public int    Wave      { get; set; }
        public int    WaveCount { get; set; }
        public string Reason    { get; set; } = "";
    }

    /// <summary>
    /// 웨이브 알림
    ///
    ///   Kind  "ready" (곧 시작) · "start" · "clear"
    /// </summary>
    public class WavePacket
    {
        public int    Type      { get; set; } = PacketType.WAVE;
        public string Kind      { get; set; } = "";
        public int    Wave      { get; set; }
        public int    WaveCount { get; set; }
        public int    Seconds   { get; set; }
        public string Message   { get; set; } = "";
    }

    /// <summary>
    /// 게임 안 사건
    ///
    ///   Kind  "kill" · "combo" · "pickup" · "use_self" · "use_team" · "down" · "revive" · "core"
    /// </summary>
    public class EventPacket
    {
        public int    Type     { get; set; } = PacketType.EVENT;
        public string Kind     { get; set; } = "";
        public int    PlayerId { get; set; }
        public string Nickname { get; set; } = "";
        public string Message  { get; set; } = "";
    }
}
