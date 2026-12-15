using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text;
using System.Threading.Tasks;

namespace BattleArenaServer
{
    /// <summary>적 하나 — 위치 · 체력 · 다음 걸음 틱은 서버만 압니다</summary>
    public class Enemy
    {
        public int  Id;
        public int  X;
        public int  Y;
        public int  Kind;            // EnemyKind.SLIME · RUNNER · BRUTE
        public int  Hp;
        public long NextStepTick;
        public readonly HashSet<int> Hitters = new();   // 이 적을 맞힌 플레이어 id (협동 콤보 판정)
    }

    /// <summary>
    /// 총알 하나
    ///
    ///   클라이언트는 "이 방향으로 쐈다(FIRE)" 만 보냅니다.
    ///   총알이 어디 있고 무엇에 맞았는지는 서버가 한 칸씩 움직이며 판정합니다.
    /// </summary>
    public class Bullet
    {
        public int  Id;
        public int  X;
        public int  Y;
        public int  Dx;
        public int  Dy;
        public int  OwnerId;         // 쏜 사람의 접속 번호 (처치 점수를 줄 사람)
        public int  RangeLeft;
        public long NextStepTick;
    }

    /// <summary>
    /// 바닥에 떨어진 파워업 하나
    ///
    ///   협동 콤보로 잡거나 브루트를 잡으면 그 자리에 떨어집니다.
    ///   그 칸에 들어가면 서버가 알아서 주워 줍니다 (클라가 "주웠다" 고 우길 수 없음).
    /// </summary>
    public class Item
    {
        public int  Id;
        public int  X;
        public int  Y;
        public int  Kind;            // ItemKind.MULTISHOT · SHIELD · HEAL
        public long ExpireTick;      // 이 틱이 지나면 사라짐
    }

    public static class ItemKind
    {
        public const int NONE      = -1;
        public const int MULTISHOT = 0;   // 3방향 발사
        public const int SHIELD    = 1;   // 부딪혀도 체력 대신 보호막이 깎임
        public const int HEAL      = 2;   // 체력 회복

        public static readonly string[] Code = { "multishot", "shield", "heal" };
        public static readonly string[] Name = { "멀티샷", "보호막", "회복" };
    }

    /// <summary>
    /// 이번 판 명단 한 줄 — 한 사람의 마지막 상태 (GameLoop 가 매 틱 적어 둠)
    ///
    ///   나갔다 다시 들어오면 이 값으로 되돌리고, 게임이 끝나면 나간 사람도 이 값으로 저장합니다.
    /// </summary>
    public class RoundStat
    {
        public string Key = "";      // "db:12" (DB 계정) · "nick:이름" (DB 없이 실행할 때)
        public int    DbPlayerId;
        public string Nickname = "";
        public int    X, Y, Hp, Score, Kills, Revives, Downs, HeldItem, Shield;
        public long   MultiLeft;     // 남은 멀티샷 틱
        public bool   Downed;
        public bool   Left;          // 지금 접속해 있지 않음
    }

    /// <summary>적 종류별 수치</summary>
    public static class EnemyKind
    {
        public const int SLIME  = 0;   // 보통
        public const int RUNNER = 1;   // 빠르고 약함
        public const int BRUTE  = 2;   // 느리고 단단함 · 코어에 큰 피해

        public static readonly string[] Code       = { "slime", "runner", "brute" };
        public static readonly string[] Name       = { "슬라임", "러너", "브루트" };
        public static readonly int[]    MaxHp      = { 2, 1, 6 };
        public static readonly int[]    StepTicks  = { 14, 8, 22 };   // 몇 틱마다 한 칸
        public static readonly int[]    CoreDamage = { 1, 1, 3 };
        public static readonly int[]    Points     = { 10, 15, 40 };
    }

    /// <summary>게임 단계 (GAME 메시지의 두 번째 칸)</summary>
    public enum Phase
    {
        Waiting  = 0,   // 아무도 없음
        Prepare  = 1,   // 다음 웨이브까지 카운트다운
        Fighting = 2,   // 웨이브 진행 중
        Result   = 3,   // 게임 끝 · 결과 화면
    }

    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  게임 루프 — 기말 프로젝트 "코어 디펜스" (협동)
    ///
    ///  맵 가운데 2x2 코어를 모두가 함께 지킵니다.
    ///  가장자리에서 적이 웨이브로 몰려오고, 코어에 닿으면 코어 HP 가 깎입니다.
    ///
    ///    이기는 조건  마지막 웨이브까지 모두 막기
    ///    지는 조건    코어 HP 0 · 전원 쓰러짐 · 전원 퇴장
    ///
    ///  ★ 판정은 전부 여기서 합니다 (서버 권위)
    ///
    ///    클라이언트가 보내는 것   MOVE 방향 · FIRE 방향 · USE (파워업 나에게/팀에게)   — 그게 전부
    ///    서버가 정하는 것         위치 · 총알 · 명중 · 처치 · 점수 · 체력 · 쓰러짐 · 부활 · 파워업 줍기 · 승패
    ///
    ///  ★ 한 틱(33ms)에 하는 일
    ///
    ///    1. IntakeInputs    UDP 입력 검증 (주소 · 번호 · 범위 · 쿨타임)
    ///    2. UpdatePhase     웨이브 준비 → 시작 → 클리어 → 결과
    ///    3. StepPlayers     걸음 (STEP_TICKS 마다 하나)
    ///    4. StepBullets     총알 한 칸 → 명중 판정
    ///    5. SpawnEnemies    가장자리에서 적 등장
    ///    6. StepEnemies     적이 코어 쪽으로 한 칸 → 명중 판정 → 코어 공격
    ///    7. CheckContacts   적과 같은 칸이면 피격 → HP 0 이면 쓰러짐
    ///    8. UpdateRevives   쓰러진 동료 옆에 서 있으면 부활 게이지
    ///    9. SyncRoster      이번 판 명단에 각자 상태 적기 (나간 사람 표시)
    ///   10. CheckEnd        승패
    ///   11. BroadcastAsync  STATE · GAME · ENEMIES · BULLETS · ITEMS (UDP)
    ///   (파워업 줍기 UpdateItems 는 걸음 바로 뒤에)
    /// ═══════════════════════════════════════════════
    /// </summary>
    public class GameLoop
    {
        // ── 맵 · 틱 ──
        public const int MAP_W = 20;
        public const int MAP_H = 12;
        public const int TICK_MS = 33;
        public const int TICKS_PER_SEC = 30;

        // ── 코어 (가운데 2x2) — 클라이언트 GameConfig 와 같아야 합니다 ──
        public const int CORE_X0 = 9;
        public const int CORE_Y0 = 5;
        public const int CORE_X1 = 10;
        public const int CORE_Y1 = 6;
        public const int CORE_MAX_HP = 30;

        // ── 플레이어 ──
        public const int  PLAYER_MAX_HP     = 3;
        private const int HURT_INVULN_TICKS = 30;   // 맞은 뒤 1초 무적
        public const int  REVIVE_TICKS      = 90;   // 옆에 3초 서 있으면 부활
        private const int REVIVE_RANGE      = 1;    // 옆 칸 (대각선 포함)
        private const int REVIVE_HP         = 2;

        // ── 이동 (6주차 그대로) ──
        private const int MAX_PENDING = 5;          // 입력 버퍼 상한
        public const int  STEP_TICKS  = 4;          // 4틱(132ms)에 한 걸음 — 클라 MOVE_COOLDOWN 과 같아야 함

        // ── 사격 ──
        public const int  FIRE_TICKS             = 8;    // 8틱(264ms)에 한 발
        private const int FIRE_GRACE_TICKS       = 2;    // 네트워크 흔들림 허용치
        private const int BULLET_STEP_TICKS      = 2;    // 2틱에 한 칸 (초당 15칸)
        private const int BULLET_RANGE           = 12;   // 최대 12칸
        private const int MAX_BULLETS_PER_PLAYER = 4;    // 한 사람이 동시에 띄울 수 있는 총알

        // ── 웨이브 ──
        public static int WaveCount = 5;                 // --waves N 으로 바꿀 수 있음
        private const int FIRST_WAVE_READY_TICKS = 150;  // 게임 시작 후 5초 뒤 1웨이브
        private const int WAVE_BREAK_TICKS       = 90;   // 웨이브 사이 3초
        public const int  BREAK_SECONDS          = 8;    // 결과 화면 8초 뒤 다음 게임

        // ── 점수 ──
        private const int WAVE_CLEAR_BONUS = 20;
        private const int REVIVE_BONUS     = 15;
        private const int WIN_BONUS        = 50;
        private const int COMBO_BONUS      = 10;   // 2명 이상이 함께 맞혀 잡으면 참여한 사람 모두에게

        // ── 파워업 (SELF = 나 혼자 세게 · TEAM = 살아 있는 모두에게 조금씩) ──
        private const int ITEM_LIFE_TICKS  = 450;  // 바닥에 15초 있다가 사라짐
        private const int MAX_ITEMS        = 4;    // 바닥에 동시에 4개까지
        private const int MULTI_SELF_TICKS = 300;  // 멀티샷 : 나 10초 · 팀 5초씩
        private const int MULTI_TEAM_TICKS = 150;
        private const int SHIELD_SELF      = 2;    // 보호막 : 나 2번 · 팀 1번씩
        private const int SHIELD_TEAM      = 1;
        private const int SHIELD_MAX       = 3;    // 보호막은 3번까지만 쌓임
        private const int HEAL_SELF        = 2;    // 회복   : 나 +2 · 팀 +1씩
        private const int HEAL_TEAM        = 1;
        private const int SHARE_BONUS      = 5;    // 팀에게 나눠 주면 나 말고 "실제로 효과를 받은" 사람 1명당 +5

        /// <summary>
        /// 한 번에 들어올 수 있는 사람 — 코어 옆 시작 자리(SpawnSlots) 8칸만큼. 9번째 로그인은 거부합니다
        ///   설계는 2~4인 협동이지만, 4명이 하는 중에도 봇 · 치트 점검을 같이 붙일 수 있게 자리 수까지 받습니다.
        /// </summary>
        public const int MAX_PLAYERS       = 8;

        /// <summary>--nodefense : 입력 버퍼 상한 · 걸음 쿨타임 · 사격 쿨타임을 끔 (치트 시연용)</summary>
        public static bool DefenseOff = false;

        /// <summary>--slowdb : 게임 결과 저장을 틱 안에서 기다림 (저장 큐가 왜 필요한지 시연용)</summary>
        public static bool SlowDbDemo = false;

        /// <summary>코어 주변 시작 자리</summary>
        private static readonly (int x, int y)[] SpawnSlots =
        {
            (8, 5), (11, 6), (8, 6), (11, 5), (9, 4), (10, 7), (10, 4), (9, 7),
        };

        private readonly UdpServer _udp;
        private readonly SaveQueue _saveQueue;
        private readonly Random _rng = new Random();

        private readonly Dictionary<int, Queue<InputCommand>> _pending = new Dictionary<int, Queue<InputCommand>>();
        private readonly Dictionary<int, Enemy>  _enemies = new Dictionary<int, Enemy>();
        private readonly Dictionary<int, Bullet> _bullets = new Dictionary<int, Bullet>();
        private readonly Dictionary<int, Item>   _items   = new Dictionary<int, Item>();
        private int _nextItemId;
        private int _nextEnemyId;
        private int _nextBulletId;

        // ── 게임 진행 ──
        private Phase    _phase = Phase.Waiting;
        private long     _phaseEndTick;
        private int      _roundNo;              // 몇 번째 게임인가
        private int      _wave;                 // 지금 웨이브 (0 = 아직 시작 전)
        private int      _toSpawn;              // 이번 웨이브에 아직 안 나온 적
        private long     _nextSpawnTick;
        private int      _coreHp = CORE_MAX_HP;
        private DateTime _gameStartedAt;
        private List<RoundEvent> _events = new List<RoundEvent>();
        private bool     _scoreDirty;

        // ── 이번 판 명단 ──
        //   한 번이라도 들어온 사람의 마지막 상태를 매 틱 적어 둡니다.
        //   ① 나갔다가(R 재접속) 다시 들어오면 그 상태로 돌아옵니다 → 쓰러진 채 재접속해도 부활하지 않음
        //   ② 중간에 나간 사람 · 모두 나간 판도 결과를 저장합니다
        private readonly Dictionary<string, RoundStat> _roster = new Dictionary<string, RoundStat>();

        // ── 통계 (2초마다 콘솔에 찍힘) ──
        private long _tick;
        private long _inputCount;
        private long _rejectCount;
        private long _dropCount;
        private long _shots;
        private long _fireBlocked;
        private long _useBlocked;

        public long  Tick        => _tick;
        public long  InputCount  => _inputCount;
        public long  RejectCount => _rejectCount;
        public long  DropCount   => _dropCount;
        public long  Shots       => _shots;
        public long  FireBlocked => _fireBlocked;
        public long  UseBlocked  => _useBlocked;
        public int   ItemCount   => _items.Count;
        public int   EnemyCount  => _enemies.Count;
        public int   BulletCount => _bullets.Count;
        public int   RoundNo     => _roundNo;
        public int   Wave        => _wave;
        public int   CoreHp      => _coreHp;
        public Phase CurrentPhase => _phase;

        private bool Active => _phase == Phase.Prepare || _phase == Phase.Fighting;

        /// <summary>카운트다운 중이면 남은 초, 아니면 0</summary>
        public int RemainSeconds =>
            (_phase == Phase.Prepare || _phase == Phase.Result)
                ? (int)Math.Max(0, (_phaseEndTick - _tick + TICKS_PER_SEC - 1) / TICKS_PER_SEC)
                : 0;

        public GameLoop(UdpServer udp, SaveQueue saveQueue)
        {
            _udp       = udp;
            _saveQueue = saveQueue;
        }

        // ═══════════════════════════════════════
        // 틱 루프
        // ═══════════════════════════════════════
        public async Task RunAsync()
        {
            Console.WriteLine($"[게임] 틱 루프 시작 ({TICKS_PER_SEC}fps · 맵 {MAP_W}x{MAP_H} · 코어 HP {CORE_MAX_HP})");
            Console.WriteLine($"[게임] 걸음 {STEP_TICKS}틱 · 사격 {FIRE_TICKS}틱 · 입력 버퍼 {MAX_PENDING}개 · 웨이브 {WaveCount}개");
            Console.WriteLine();

            // ★ Task.Delay(33) 만 반복하면 Windows 에서는 타이머 해상도(15.6ms) 때문에
            //   한 틱이 46ms 가까이 늘어집니다. 그러면 서버 걸음이 클라 예측보다 느려져서
            //   입력이 쌓이고 조작이 밀립니다.
            //   → "다음 틱 예정 시각" 을 들고 있다가 그 시각까지만 기다립니다. 평균 30틱/초가 유지됩니다.
            var clock = Stopwatch.StartNew();
            long nextAt = 0;

            while (true)
            {
                nextAt += TICK_MS;
                long wait = nextAt - clock.ElapsedMilliseconds;
                if (wait > 0) await Task.Delay((int)wait);
                else if (wait < -1000) nextAt = clock.ElapsedMilliseconds;   // 1초 넘게 밀리면 따라잡지 않고 다시 맞춤

                _tick++;

                List<ClientSession> sessions = GameServer.Instance.GetSessions();

                try
                {
                    IntakeInputs();

                    // UDP 주소가 등록된 사람 = 맵 위에 있는 사람
                    List<ClientSession> players = sessions.FindAll(s => s.UdpEndPoint != null);

                    UpdatePhase(players);
                    StepPlayers(sessions);

                    if (Active)
                    {
                        UpdateItems(players);              // 걸어 들어간 칸의 파워업 줍기 · 오래된 것 치우기
                        StepBullets();
                        ResolveBulletHits();               // 총알이 적 칸으로 들어감

                        if (_phase == Phase.Fighting) SpawnEnemies(players);
                        StepEnemies();
                        ResolveBulletHits();               // 적이 총알 칸으로 들어감 (서로 엇갈리는 경우)

                        CheckContacts(players);
                        UpdateRevives(players);
                        SyncRoster(players);               // 이번 판 명단에 각자 상태 적기 · 나간 사람 표시
                        CheckEnd(players);
                    }

                    if (_scoreDirty)
                    {
                        _scoreDirty = false;
                        BroadcastScore(players);
                    }

                    await BroadcastAsync(players);
                }
                catch (Exception ex)
                {
                    // ★ 한 틱에서 예외가 나도 루프는 계속 돕니다.
                    //   RunAsync 는 아무도 await 하지 않으므로, 예외가 새면 게임이 조용히 멈춥니다.
                    Console.ForegroundColor = ConsoleColor.Red;
                    Console.WriteLine($"[게임 루프 에러] {ex}");
                    Console.ResetColor();
                }
            }
        }

        // ═══════════════════════════════════════
        // 1. 입력 검증 — 클라이언트를 믿지 않습니다
        // ═══════════════════════════════════════
        private void IntakeInputs()
        {
            while (_udp.Inputs.TryDequeue(out InputCommand cmd))
            {
                _inputCount++;

                // ① 접속해서 로그인까지 한 사람인가
                ClientSession? s = GameServer.Instance.FindSession(cmd.PlayerId);
                if (s == null || !s.LoggedIn)
                {
                    _rejectCount++;
                    continue;
                }

                // ② 처음 온 주소를 기억하고, 그 뒤로는 같은 주소만 받습니다 (남의 번호로 조작 막기)
                if (s.UdpEndPoint == null)
                {
                    s.UdpEndPoint = cmd.From;
                    Console.WriteLine($"[UDP] {s.Nickname} 주소 등록 : {cmd.From}");
                    OnPlayerEnterWorld(s);
                }
                else if (!Equals(s.UdpEndPoint, cmd.From))
                {
                    _rejectCount++;
                    continue;
                }

                // ③ 한 번에 한 칸 / 8방향만
                if (Math.Abs(cmd.Dx) > 1 || Math.Abs(cmd.Dy) > 1)
                {
                    _rejectCount++;
                    continue;
                }

                if (cmd.Kind == InputKind.Fire)
                {
                    HandleFire(s, cmd);
                    continue;
                }

                if (cmd.Kind == InputKind.Use)
                {
                    HandleUse(s, cmd);
                    continue;
                }

                // ④ 지난 번호(중복 · 늦게 온 패킷)는 버림
                if (cmd.Seq <= s.LastSeq)
                {
                    _rejectCount++;
                    continue;
                }
                s.LastSeq = cmd.Seq;

                if (!_pending.TryGetValue(cmd.PlayerId, out Queue<InputCommand>? q))
                {
                    q = new Queue<InputCommand>();
                    _pending[cmd.PlayerId] = q;
                }

                // ⑤ 줄이 꽉 차면 가장 오래된 것을 버림 (속도핵이 보내 봐야 쌓이지 않음)
                if (!DefenseOff && q.Count >= MAX_PENDING)
                {
                    q.Dequeue();
                    _dropCount++;
                }

                q.Enqueue(cmd);
            }
        }

        /// <summary>
        /// FIRE 검증
        ///
        ///   번호 · 방향 · 살아 있나 · 쿨타임 · 동시에 띄운 총알 수
        ///   클라가 1초에 100발을 보내도 서버가 만드는 총알은 FIRE_TICKS 마다 한 발입니다.
        /// </summary>
        private void HandleFire(ClientSession s, InputCommand cmd)
        {
            if (cmd.Seq <= s.LastFireSeq)
            {
                _rejectCount++;
                return;
            }
            s.LastFireSeq = cmd.Seq;

            if (cmd.Dx == 0 && cmd.Dy == 0)
            {
                _rejectCount++;
                return;
            }

            // 게임 중이 아니거나 쓰러져 있으면 그냥 무시 (치트는 아님)
            if (!Active || !s.InGame || s.Downed) return;

            bool multi = _tick < s.MultiUntilTick;

            if (!DefenseOff)
            {
                int maxBullets = multi ? MAX_BULLETS_PER_PLAYER * 3 : MAX_BULLETS_PER_PLAYER;
                if (_tick + FIRE_GRACE_TICKS < s.NextFireTick || CountBullets(s.PlayerId) >= maxBullets)
                {
                    _fireBlocked++;
                    return;
                }
            }

            s.NextFireTick = _tick + FIRE_TICKS;
            s.FacingDx = cmd.Dx;
            s.FacingDy = cmd.Dy;

            SpawnBullet(s, cmd.Dx, cmd.Dy);
            if (multi)
            {
                // 멀티샷 : 양옆 45도로 한 발씩 더
                int i = DirIndex(cmd.Dx, cmd.Dy);
                SpawnBullet(s, Dirs8[(i + 1) % 8].dx, Dirs8[(i + 1) % 8].dy);
                SpawnBullet(s, Dirs8[(i + 7) % 8].dx, Dirs8[(i + 7) % 8].dy);
            }
            _shots++;
        }

        private static readonly (int dx, int dy)[] Dirs8 =
            { (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1) };

        private static int DirIndex(int dx, int dy)
        {
            for (int i = 0; i < 8; i++)
                if (Dirs8[i].dx == dx && Dirs8[i].dy == dy) return i;
            return 0;
        }

        private void SpawnBullet(ClientSession s, int dx, int dy)
        {
            var b = new Bullet
            {
                Id           = ++_nextBulletId,
                X            = s.X,
                Y            = s.Y,
                Dx           = dx,
                Dy           = dy,
                OwnerId      = s.PlayerId,
                RangeLeft    = BULLET_RANGE,
                NextStepTick = _tick,          // 이번 틱에 바로 한 칸 나갑니다
            };
            _bullets[b.Id] = b;
        }

        /// <summary>
        /// USE 검증 — 파워업 쓰기
        ///
        ///   번호 · 모드(0 SELF / 1 TEAM) · 게임 중인가 · 정말 들고 있나
        ///   들고 있는지는 서버 기록(HeldItem)으로만 봅니다. 클라가 "멀티샷 썼다" 고 보내도 없으면 무시.
        /// </summary>
        private void HandleUse(ClientSession s, InputCommand cmd)
        {
            if (cmd.Seq <= s.LastUseSeq)
            {
                _rejectCount++;
                return;
            }
            s.LastUseSeq = cmd.Seq;

            if (cmd.Dx < 0 || cmd.Dy != 0)
            {
                _rejectCount++;
                return;
            }

            if (!Active || !s.InGame || s.Downed) return;
            if (s.HeldItem == ItemKind.NONE)
            {
                _useBlocked++;                 // 없는 아이템을 쓰려 함
                return;
            }

            int  kind = s.HeldItem;
            bool team = cmd.Dx == 1;
            s.HeldItem = ItemKind.NONE;

            // 받을 사람 : SELF 는 나, TEAM 은 살아 있는 이번 게임 참가자 모두 (나 포함)
            var targets = new List<ClientSession>();
            if (!team) targets.Add(s);
            else
            {
                foreach (var p in GameServer.Instance.GetSessions())
                    if (p.InGame && !p.Downed && p.UdpEndPoint != null) targets.Add(p);
            }

            int others = 0;     // 나 말고 실제로 효과를 받은 사람 (체력이 가득 · 보호막이 3 이면 안 셈)
            foreach (var t in targets)
            {
                bool changed = true;
                switch (kind)
                {
                    case ItemKind.MULTISHOT:
                        t.MultiUntilTick = Math.Max(t.MultiUntilTick, _tick) + (team ? MULTI_TEAM_TICKS : MULTI_SELF_TICKS);
                        break;
                    case ItemKind.SHIELD:
                        int shield = Math.Min(SHIELD_MAX, t.Shield + (team ? SHIELD_TEAM : SHIELD_SELF));
                        changed  = shield != t.Shield;
                        t.Shield = shield;
                        break;
                    case ItemKind.HEAL:
                        int hp  = Math.Min(PLAYER_MAX_HP, t.Hp + (team ? HEAL_TEAM : HEAL_SELF));
                        changed = hp != t.Hp;
                        t.Hp    = hp;
                        break;
                }
                if (team && changed && t != s) others++;
            }

            if (others > 0)
            {
                s.Score += SHARE_BONUS * others;   // 나눠 준 사람에게 작은 보상
                _scoreDirty = true;
            }

            string mode = team ? "TEAM" : "SELF";
            AddEvent("use", s.Nickname, enemy: ItemKind.Code[kind], points: targets.Count, target: mode);

            string effect = kind switch
            {
                ItemKind.MULTISHOT => team ? $"3방향 발사 {MULTI_TEAM_TICKS / TICKS_PER_SEC}초" : $"3방향 발사 {MULTI_SELF_TICKS / TICKS_PER_SEC}초",
                ItemKind.SHIELD    => team ? $"보호막 {SHIELD_TEAM}회" : $"보호막 {SHIELD_SELF}회",
                _                  => team ? $"체력 +{HEAL_TEAM}" : $"체력 +{HEAL_SELF}",
            };
            string msg = team
                ? $"{s.Nickname} → 팀 {targets.Count}명에게 {ItemKind.Name[kind]} ({effect})" + (others > 0 ? $" · 나눔 +{SHARE_BONUS * others}" : "")
                : $"{s.Nickname} → 자신에게 {ItemKind.Name[kind]} ({effect})";

            GameServer.Instance.Broadcast(new EventPacket
            {
                Kind     = team ? "use_team" : "use_self",
                PlayerId = s.PlayerId,
                Nickname = s.Nickname,
                Message  = msg,
            });
        }

        private int CountBullets(int ownerId)
        {
            int n = 0;
            foreach (var b in _bullets.Values)
                if (b.OwnerId == ownerId) n++;
            return n;
        }

        // ═══════════════════════════════════════
        // 2. 게임 단계
        // ═══════════════════════════════════════
        private void UpdatePhase(List<ClientSession> players)
        {
            switch (_phase)
            {
                case Phase.Waiting:
                    if (players.Count > 0) StartGame(players);
                    break;

                case Phase.Prepare:
                    if (_tick >= _phaseEndTick) StartWave(players);
                    break;

                case Phase.Result:
                    if (_tick >= _phaseEndTick)
                    {
                        _phase = Phase.Waiting;
                        if (players.Count > 0) StartGame(players);
                    }
                    break;
            }
        }

        private void StartGame(List<ClientSession> players)
        {
            _roundNo++;
            _wave          = 0;
            _toSpawn       = 0;
            _coreHp        = CORE_MAX_HP;
            _gameStartedAt = DateTime.Now;
            _events        = new List<RoundEvent>();
            _enemies.Clear();
            _bullets.Clear();
            _items.Clear();
            _roster.Clear();                       // 새 판 = 새 명단

            for (int i = 0; i < players.Count; i++)
                PlaceForGame(players[i], i);

            _phase        = Phase.Prepare;
            _phaseEndTick = _tick + FIRST_WAVE_READY_TICKS;

            Console.ForegroundColor = ConsoleColor.Cyan;
            Console.WriteLine($"[게임] {_roundNo}번째 게임 시작 — {players.Count}명 · 웨이브 {WaveCount}개 · 코어 HP {CORE_MAX_HP}");
            Console.ResetColor();

            GameServer.Instance.Broadcast(new RoundStartPacket
            {
                RoundNo   = _roundNo,
                Wave      = 0,
                WaveCount = WaveCount,
                CoreMaxHp = CORE_MAX_HP,
            });

            int sec = FIRST_WAVE_READY_TICKS / TICKS_PER_SEC;
            GameServer.Instance.Broadcast(new WavePacket
            {
                Kind      = "ready",
                Wave      = 1,
                WaveCount = WaveCount,
                Seconds   = sec,
                Message   = $"{sec}초 뒤 웨이브 1 시작 — 코어를 지켜라!",
            });

            _scoreDirty = true;
        }

        /// <summary>게임 시작 또는 중간 참가 — 코어 옆 자리에 세우고 기록을 0 으로</summary>
        private void PlaceForGame(ClientSession s, int slot)
        {
            (int x, int y) = SpawnSlots[slot % SpawnSlots.Length];

            s.X               = x;
            s.Y               = y;
            s.Hp              = PLAYER_MAX_HP;
            s.Downed          = false;
            s.ReviveTicks     = 0;
            s.InvulnUntilTick = _tick + 60;
            s.NextFireTick    = 0;
            s.Score           = 0;
            s.Kills           = 0;
            s.Revives         = 0;
            s.Downs           = 0;
            s.HeldItem        = ItemKind.NONE;
            s.Shield          = 0;
            s.MultiUntilTick  = 0;
            s.InGame          = true;

            DropQueuedMoves(s);
        }

        /// <summary>
        /// 순간이동 · 쓰러짐 때 쌓인 걸음을 버립니다
        ///
        ///   AckSeq 를 받은 번호까지 올려 둬야 클라이언트가 버려진 입력을 다시 적용(보정)하지 않습니다.
        /// </summary>
        private void DropQueuedMoves(ClientSession s)
        {
            if (_pending.TryGetValue(s.PlayerId, out Queue<InputCommand>? q)) q.Clear();
            s.AckSeq = s.LastSeq;
        }

        /// <summary>UDP 첫 패킷이 온 순간 — 게임 중이면 바로 참가시킵니다</summary>
        private void OnPlayerEnterWorld(ClientSession s)
        {
            int inGame = 0;
            foreach (var p in GameServer.Instance.GetSessions())
                if (p != s && p.InGame && p.UdpEndPoint != null) inGame++;

            // 이미 누가 서 있는 자리는 피합니다
            int slot = inGame;
            for (int i = 0; i < SpawnSlots.Length; i++)
            {
                (int x, int y) = SpawnSlots[(inGame + i) % SpawnSlots.Length];
                if (!IsPlayerAt(x, y, s)) { slot = inGame + i; break; }
            }

            // 이번 판 명단에 있는데 지금 그 자리를 쓰는 사람이 없으면 = 나갔다 다시 들어온 사람
            //   ★ Left 표시만 보면 안 됩니다. 한 틱(33ms) 안에 끊고 다시 들어오면 SyncRoster 가 아직 "나감" 을 못 적었습니다.
            //     같은 계정의 예전 접속은 로그인 전에 이미 빠지므로(ReleaseAccount) "지금 쓰는 사람 없음" 으로 판단합니다.
            string key = RosterKey(s);
            bool returning = Active
                && _roster.ContainsKey(key)
                && !GameServer.Instance.GetSessions().Exists(p => p != s && p.InGame && p.UdpEndPoint != null && RosterKey(p) == key);

            if (returning)
            {
                RoundStat back = _roster[key];
                // 이번 판에 있다가 나갔던 사람 (R 재접속 등) — 나가기 전 상태 그대로 돌려놓습니다
                //   쓰러진 채 나갔으면 쓰러진 채로 돌아옵니다. 재접속으로 부활하거나 무적을 얻을 수 없습니다.
                PlaceForGame(s, slot);
                if (!IsPlayerAt(back.X, back.Y, s)) (s.X, s.Y) = (back.X, back.Y);
                s.Hp              = back.Hp;
                s.Downed          = back.Downed;
                s.Score           = back.Score;
                s.Kills           = back.Kills;
                s.Revives         = back.Revives;
                s.Downs           = back.Downs;
                s.HeldItem        = back.HeldItem;
                s.Shield          = back.Shield;
                s.MultiUntilTick  = back.MultiLeft > 0 ? _tick + back.MultiLeft : 0;
                s.InvulnUntilTick = _tick;            // 시작할 때 주는 2초 무적은 주지 않음
                back.Left = false;

                AddEvent("rejoin", s.Nickname, x: s.X, y: s.Y);
                Console.WriteLine($"[게임] {s.Nickname} 다시 들어옴 — 나가기 전 상태로 (HP {s.Hp}{(s.Downed ? " · 쓰러진 채" : "")} · {s.Score}점)");
                _scoreDirty = true;
            }
            else if (Active)
            {
                PlaceForGame(s, slot);
                AddEvent("join", s.Nickname, wave: _wave);
                Console.WriteLine(_wave == 0 ? $"[게임] {s.Nickname} 참가 (웨이브 1 시작 전)" : $"[게임] {s.Nickname} 중간 참가 (웨이브 {_wave})");
                _scoreDirty = true;
            }
            else
            {
                // 대기 · 결과 화면 중 — 자리만 잡아 두고 다음 게임부터 참가
                (s.X, s.Y) = SpawnSlots[slot % SpawnSlots.Length];
                s.Hp     = PLAYER_MAX_HP;
                s.Downed = false;
            }
        }

        private static bool IsPlayerAt(int x, int y, ClientSession except)
        {
            foreach (var p in GameServer.Instance.GetSessions())
                if (p != except && p.UdpEndPoint != null && p.X == x && p.Y == y) return true;
            return false;
        }

        private void StartWave(List<ClientSession> players)
        {
            int inGame = players.FindAll(p => p.InGame).Count;

            _wave++;
            _phase         = Phase.Fighting;
            _toSpawn       = WaveSize(_wave, Math.Max(1, inGame));
            _nextSpawnTick = _tick;

            AddEvent("wave_start", "", wave: _wave);
            Console.WriteLine($"[웨이브] {_roundNo}번째 게임 · 웨이브 {_wave}/{WaveCount} 시작 — 적 {_toSpawn}마리 · {inGame}명");

            GameServer.Instance.Broadcast(new WavePacket
            {
                Kind      = "start",
                Wave      = _wave,
                WaveCount = WaveCount,
                Message   = $"웨이브 {_wave}/{WaveCount} 시작! 적 {_toSpawn}마리",
            });
        }

        /// <summary>웨이브 크기 — 웨이브가 갈수록, 사람이 많을수록 많아집니다</summary>
        public static int WaveSize(int wave, int players) => 4 + wave * 2 + (players - 1) * 2;

        /// <summary>적이 나오는 간격 (틱) — 뒤 웨이브일수록 촘촘</summary>
        private static int SpawnInterval(int wave) => Math.Max(12, 40 - wave * 5);

        private void WaveClear(List<ClientSession> inGame)
        {
            foreach (var p in inGame) p.Score += WAVE_CLEAR_BONUS;
            _scoreDirty = true;

            AddEvent("wave_clear", "", wave: _wave);
            Console.WriteLine($"[웨이브] 웨이브 {_wave} 클리어 (코어 HP {_coreHp})");

            if (_wave >= WaveCount)
            {
                EndGame(true, $"웨이브 {WaveCount}개를 모두 막아냈습니다");
                return;
            }

            _phase        = Phase.Prepare;
            _phaseEndTick = _tick + WAVE_BREAK_TICKS;

            int sec = WAVE_BREAK_TICKS / TICKS_PER_SEC;
            GameServer.Instance.Broadcast(new WavePacket
            {
                Kind      = "clear",
                Wave      = _wave,
                WaveCount = WaveCount,
                Seconds   = sec,
                Message   = $"웨이브 {_wave} 클리어! +{WAVE_CLEAR_BONUS} · {sec}초 뒤 웨이브 {_wave + 1}",
            });
        }

        // ═══════════════════════════════════════
        // 3. 걸음 — 6주차 그대로 + 코어 칸은 못 지나감 + 쓰러지면 못 움직임
        // ═══════════════════════════════════════
        private void StepPlayers(List<ClientSession> sessions)
        {
            foreach (var s in sessions)
            {
                if (!DefenseOff && _tick < s.NextStepTick) continue;

                if (!_pending.TryGetValue(s.PlayerId, out Queue<InputCommand>? q)) continue;
                if (q.Count == 0) continue;

                InputCommand cmd = q.Dequeue();
                s.NextStepTick = _tick + STEP_TICKS;
                s.AckSeq       = cmd.Seq;              // 영수증은 쓰러져 있어도 줍니다 (클라 보정이 맞도록)

                if (s.Downed) continue;

                if (cmd.Dx != 0 || cmd.Dy != 0)
                {
                    s.FacingDx = cmd.Dx;
                    s.FacingDy = cmd.Dy;
                }

                (s.X, s.Y) = StepGrid(s.X, s.Y, cmd.Dx, cmd.Dy);
            }

            // 나간 사람의 입력 줄 정리
            if (_pending.Count > sessions.Count)
            {
                var live = new HashSet<int>();
                foreach (var s in sessions) live.Add(s.PlayerId);

                var gone = new List<int>();
                foreach (int id in _pending.Keys)
                    if (!live.Contains(id)) gone.Add(id);

                foreach (int id in gone) _pending.Remove(id);
            }
        }

        /// <summary>
        /// 한 걸음 계산 — 클라이언트 GameManager.StepGrid 와 글자 그대로 같아야 예측이 맞습니다
        /// </summary>
        public static (int x, int y) StepGrid(int x, int y, int dx, int dy)
        {
            int nx = Math.Clamp(x + dx, 0, MAP_W - 1);
            int ny = Math.Clamp(y + dy, 0, MAP_H - 1);
            if (IsCore(nx, ny)) return (x, y);     // 코어 칸은 막혀 있음
            return (nx, ny);
        }

        public static bool IsCore(int x, int y)
            => x >= CORE_X0 && x <= CORE_X1 && y >= CORE_Y0 && y <= CORE_Y1;

        // ═══════════════════════════════════════
        // 4. 총알
        // ═══════════════════════════════════════
        private void StepBullets()
        {
            if (_bullets.Count == 0) return;

            var gone = new List<int>();
            foreach (var b in _bullets.Values)
            {
                if (_tick < b.NextStepTick) continue;
                b.NextStepTick = _tick + BULLET_STEP_TICKS;

                b.X += b.Dx;
                b.Y += b.Dy;
                b.RangeLeft--;

                bool outside = b.X < 0 || b.X >= MAP_W || b.Y < 0 || b.Y >= MAP_H;
                if (outside || IsCore(b.X, b.Y) || b.RangeLeft < 0) gone.Add(b.Id);
            }
            foreach (int id in gone) _bullets.Remove(id);
        }

        /// <summary>총알과 적이 같은 칸이면 명중 — 적 HP 0 이면 처치</summary>
        private void ResolveBulletHits()
        {
            if (_bullets.Count == 0 || _enemies.Count == 0) return;

            var used = new List<int>();
            foreach (var b in _bullets.Values)
            {
                Enemy? target = null;
                foreach (var e in _enemies.Values)
                {
                    if (e.X == b.X && e.Y == b.Y) { target = e; break; }
                }
                if (target == null) continue;

                used.Add(b.Id);
                target.Hitters.Add(b.OwnerId);
                target.Hp--;
                if (target.Hp <= 0) KillEnemy(target, b.OwnerId);
            }
            foreach (int id in used) _bullets.Remove(id);
        }

        private void KillEnemy(Enemy e, int ownerId)
        {
            _enemies.Remove(e.Id);

            int points = EnemyKind.Points[e.Kind];
            ClientSession? owner = GameServer.Instance.FindSession(ownerId);
            string who = owner?.Nickname ?? "?";

            if (owner != null && owner.InGame)
            {
                owner.Kills++;
                owner.Score += points;
                _scoreDirty = true;
            }

            AddEvent("kill", who, enemy: EnemyKind.Code[e.Kind], points: points, x: e.X, y: e.Y);

            GameServer.Instance.Broadcast(new EventPacket
            {
                Kind     = "kill",
                PlayerId = ownerId,
                Nickname = who,
                Message  = $"{who} → {EnemyKind.Name[e.Kind]} 처치 +{points}",
            });

            bool combo = GiveComboBonus(e);

            // 협동 콤보로 잡았거나 브루트를 잡으면 그 자리에 파워업이 떨어집니다
            if (combo || e.Kind == EnemyKind.BRUTE) DropItem(e.X, e.Y);
        }

        /// <summary>
        /// 협동 콤보 : 두 명 이상이 같은 적을 맞혀 잡으면 맞힌 사람 모두 +COMBO_BONUS.
        /// 마지막 한 발을 쏜 사람만 처치 점수를 받으니, 함께 때린 사람도 몫을 받게 한다.
        /// </summary>
        private bool GiveComboBonus(Enemy e)
        {
            if (e.Hitters.Count < 2) return false;

            var team = new List<ClientSession>();
            foreach (int id in e.Hitters)
            {
                ClientSession? s = GameServer.Instance.FindSession(id);
                if (s != null && s.InGame) team.Add(s);   // 그새 나간 사람은 빼고
            }
            if (team.Count < 2) return false;

            foreach (var s in team) s.Score += COMBO_BONUS;
            _scoreDirty = true;

            string who = string.Join("+", team.ConvertAll(s => s.Nickname));
            AddEvent("combo", who, enemy: EnemyKind.Code[e.Kind], points: COMBO_BONUS, x: e.X, y: e.Y);

            GameServer.Instance.Broadcast(new EventPacket
            {
                Kind     = "combo",
                PlayerId = 0,
                Nickname = who,
                Message  = $"협동 콤보! {who} 각자 +{COMBO_BONUS}",
            });
            return true;
        }

        // ═══════════════════════════════════════
        // 파워업 — 떨어뜨리기 · 줍기 · 사라지기
        // ═══════════════════════════════════════
        private void DropItem(int x, int y)
        {
            if (_items.Count >= MAX_ITEMS) return;
            foreach (var it in _items.Values)
                if (it.X == x && it.Y == y) return;          // 한 칸에 하나만

            var item = new Item
            {
                Id         = ++_nextItemId,
                X          = x,
                Y          = y,
                Kind       = _rng.Next(3),
                ExpireTick = _tick + ITEM_LIFE_TICKS,
            };
            _items[item.Id] = item;
            AddEvent("drop", "", enemy: ItemKind.Code[item.Kind], x: x, y: y);
        }

        /// <summary>
        /// 줍기는 서버가 판정합니다 — 플레이어가 서 있는 칸 = 서버가 계산한 칸이므로
        /// "멀리서 주웠다" 는 요청 자체가 없습니다. 이미 하나 들고 있으면 못 줍고 바닥에 남습니다.
        /// </summary>
        private void UpdateItems(List<ClientSession> players)
        {
            if (_items.Count == 0) return;

            var gone = new List<int>();
            foreach (var it in _items.Values)
            {
                if (_tick >= it.ExpireTick) { gone.Add(it.Id); continue; }

                foreach (var s in players)
                {
                    if (!s.InGame || s.Downed || s.HeldItem != ItemKind.NONE) continue;
                    if (s.X != it.X || s.Y != it.Y) continue;

                    s.HeldItem = it.Kind;
                    gone.Add(it.Id);
                    AddEvent("pickup", s.Nickname, enemy: ItemKind.Code[it.Kind], x: it.X, y: it.Y);

                    GameServer.Instance.Broadcast(new EventPacket
                    {
                        Kind     = "pickup",
                        PlayerId = s.PlayerId,
                        Nickname = s.Nickname,
                        Message  = $"{s.Nickname} : {ItemKind.Name[it.Kind]} 획득",
                    });
                    break;
                }
            }
            foreach (int id in gone) _items.Remove(id);
        }

        // ═══════════════════════════════════════
        // 5~6. 적
        // ═══════════════════════════════════════
        private void SpawnEnemies(List<ClientSession> players)
        {
            if (_toSpawn <= 0 || _tick < _nextSpawnTick) return;
            _nextSpawnTick = _tick + SpawnInterval(_wave);

            (int x, int y) = PickSpawnCell(players);

            // 마지막 웨이브의 마지막 적은 브루트
            int kind = (_wave == WaveCount && _toSpawn == 1) ? EnemyKind.BRUTE : PickKind(_wave);

            var e = new Enemy
            {
                Id           = ++_nextEnemyId,
                X            = x,
                Y            = y,
                Kind         = kind,
                Hp           = EnemyKind.MaxHp[kind],
                NextStepTick = _tick + EnemyKind.StepTicks[kind],
            };
            _enemies[e.Id] = e;
            _toSpawn--;
        }

        /// <summary>가장자리 한 칸 — 플레이어 바로 옆(3칸 이내)에는 안 나오게</summary>
        private (int x, int y) PickSpawnCell(List<ClientSession> players)
        {
            int x = 0, y = 0;
            for (int attempt = 0; attempt < 20; attempt++)
            {
                switch (_rng.Next(4))
                {
                    case 0:  x = _rng.Next(MAP_W); y = 0;          break;
                    case 1:  x = _rng.Next(MAP_W); y = MAP_H - 1;  break;
                    case 2:  x = 0;         y = _rng.Next(MAP_H);  break;
                    default: x = MAP_W - 1; y = _rng.Next(MAP_H);  break;
                }

                bool near = false;
                foreach (var p in players)
                    if (Math.Abs(p.X - x) <= 3 && Math.Abs(p.Y - y) <= 3) { near = true; break; }

                if (!near) break;
            }
            return (x, y);
        }

        /// <summary>웨이브별 적 구성 — 2웨이브부터 러너, 3웨이브부터 브루트</summary>
        private int PickKind(int wave)
        {
            int brute  = wave >= 3 ? Math.Min(10 + (wave - 3) * 8, 35) : 0;
            int runner = wave >= 2 ? Math.Min(25 + (wave - 2) * 5, 40) : 0;

            int r = _rng.Next(100);
            if (r < brute)          return EnemyKind.BRUTE;
            if (r < brute + runner) return EnemyKind.RUNNER;
            return EnemyKind.SLIME;
        }

        /// <summary>
        /// 적 이동 — 코어에서 가장 가까운 칸을 향해 한 칸 (대각선 포함)
        /// 코어 바로 옆에 도착하면 다음 걸음에 코어를 공격하고 사라집니다.
        /// </summary>
        private void StepEnemies()
        {
            if (_enemies.Count == 0) return;

            var attackers = new List<Enemy>();
            foreach (var e in _enemies.Values)
            {
                if (_tick < e.NextStepTick) continue;
                e.NextStepTick = _tick + EnemyKind.StepTicks[e.Kind];

                int tx = Math.Clamp(e.X, CORE_X0, CORE_X1);
                int ty = Math.Clamp(e.Y, CORE_Y0, CORE_Y1);

                if (Math.Abs(tx - e.X) <= 1 && Math.Abs(ty - e.Y) <= 1)
                {
                    attackers.Add(e);
                    continue;
                }

                e.X += Math.Sign(tx - e.X);
                e.Y += Math.Sign(ty - e.Y);
            }

            foreach (var e in attackers) HitCore(e);
        }

        private void HitCore(Enemy e)
        {
            _enemies.Remove(e.Id);

            int dmg = EnemyKind.CoreDamage[e.Kind];
            _coreHp = Math.Max(0, _coreHp - dmg);

            AddEvent("core_hit", "", enemy: EnemyKind.Code[e.Kind], x: e.X, y: e.Y, coreHp: _coreHp);

            GameServer.Instance.Broadcast(new EventPacket
            {
                Kind    = "core",
                Message = $"코어 피격! {EnemyKind.Name[e.Kind]} -{dmg} (코어 HP {_coreHp}/{CORE_MAX_HP})",
            });
        }

        // ═══════════════════════════════════════
        // 7. 피격 · 쓰러짐
        // ═══════════════════════════════════════
        private void CheckContacts(List<ClientSession> players)
        {
            if (_enemies.Count == 0) return;

            foreach (var s in players)
            {
                if (!s.InGame || s.Downed) continue;
                if (_tick < s.InvulnUntilTick) continue;

                Enemy? hit = null;
                foreach (var e in _enemies.Values)
                {
                    if (e.X == s.X && e.Y == s.Y) { hit = e; break; }
                }
                if (hit == null) continue;

                // 부딪힌 적은 터집니다 (처치 점수는 없음)
                _enemies.Remove(hit.Id);
                s.InvulnUntilTick = _tick + HURT_INVULN_TICKS;

                if (s.Shield > 0)
                {
                    s.Shield--;                                   // 보호막이 대신 맞음
                    AddEvent("block", s.Nickname, enemy: EnemyKind.Code[hit.Kind], x: s.X, y: s.Y);
                    continue;
                }

                s.Hp--;

                if (s.Hp <= 0) Down(s);
            }
        }

        private void Down(ClientSession s)
        {
            s.Hp          = 0;
            s.Downed      = true;
            s.ReviveTicks = 0;
            s.Downs++;
            DropQueuedMoves(s);

            AddEvent("down", s.Nickname, x: s.X, y: s.Y);
            Console.WriteLine($"[게임] {s.Nickname} 쓰러짐 ({s.X},{s.Y})");

            GameServer.Instance.Broadcast(new EventPacket
            {
                Kind     = "down",
                PlayerId = s.PlayerId,
                Nickname = s.Nickname,
                Message  = $"{s.Nickname} 쓰러짐! 옆에 {REVIVE_TICKS / TICKS_PER_SEC}초 서 있으면 살릴 수 있습니다",
            });
        }

        // ═══════════════════════════════════════
        // 8. 부활 — 서버가 위치로 판정합니다 (클라가 "살렸다" 고 주장할 수 없음)
        // ═══════════════════════════════════════
        private void UpdateRevives(List<ClientSession> players)
        {
            foreach (var d in players)
            {
                if (!d.InGame || !d.Downed) continue;

                ClientSession? helper = null;
                foreach (var p in players)
                {
                    if (p == d || !p.InGame || p.Downed) continue;
                    if (Math.Abs(p.X - d.X) <= REVIVE_RANGE && Math.Abs(p.Y - d.Y) <= REVIVE_RANGE)
                    {
                        helper = p;
                        break;
                    }
                }

                if (helper == null)
                {
                    d.ReviveTicks = Math.Max(0, d.ReviveTicks - 2);    // 떠나면 게이지가 천천히 줄어듦
                    continue;
                }

                d.ReviveTicks++;
                if (d.ReviveTicks < REVIVE_TICKS) continue;

                d.Downed          = false;
                d.Hp              = REVIVE_HP;
                d.ReviveTicks     = 0;
                d.InvulnUntilTick = _tick + 60;

                helper.Revives++;
                helper.Score += REVIVE_BONUS;
                _scoreDirty = true;

                AddEvent("revive", helper.Nickname, target: d.Nickname, x: d.X, y: d.Y);
                Console.WriteLine($"[게임] {helper.Nickname} → {d.Nickname} 부활");

                GameServer.Instance.Broadcast(new EventPacket
                {
                    Kind     = "revive",
                    PlayerId = d.PlayerId,
                    Nickname = d.Nickname,
                    Message  = $"{helper.Nickname} 님이 {d.Nickname} 님을 살렸습니다! +{REVIVE_BONUS}",
                });
            }
        }

        // ═══════════════════════════════════════
        // 9. 이번 판 명단
        // ═══════════════════════════════════════

        /// <summary>명단 키 — DB 계정이면 계정 번호, DB 없이 돌 때는 닉네임 (접속 번호는 재접속하면 바뀌므로 쓰지 않음)</summary>
        private static string RosterKey(ClientSession s)
            => s.DbPlayerId != 0 ? $"db:{s.DbPlayerId}" : $"nick:{s.Nickname}";

        /// <summary>
        /// 매 틱 — 게임 중인 사람의 상태를 명단에 적고, 명단에 있는데 사라진 사람은 "나감" 으로 표시합니다
        ///
        ///   접속이 끊기는 일은 TCP 쪽 스레드에서 일어나므로 거기서 게임 상태를 건드리지 않고,
        ///   틱 스레드가 "지난 틱에 있던 사람이 이번 틱에 없다" 로 알아챕니다.
        /// </summary>
        private void SyncRoster(List<ClientSession> players)
        {
            var here = new HashSet<string>();
            foreach (var s in players)
            {
                if (!s.InGame) continue;
                string key = RosterKey(s);
                here.Add(key);

                if (!_roster.TryGetValue(key, out RoundStat? r))
                {
                    r = new RoundStat { Key = key };
                    _roster[key] = r;
                }
                r.DbPlayerId = s.DbPlayerId;
                r.Nickname   = s.Nickname;
                r.X          = s.X;
                r.Y          = s.Y;
                r.Hp         = s.Hp;
                r.Downed     = s.Downed;
                r.Score      = s.Score;
                r.Kills      = s.Kills;
                r.Revives    = s.Revives;
                r.Downs      = s.Downs;
                r.HeldItem   = s.HeldItem;
                r.Shield     = s.Shield;
                r.MultiLeft  = Math.Max(0, s.MultiUntilTick - _tick);
                r.Left       = false;
            }

            foreach (RoundStat r in _roster.Values)
            {
                if (r.Left || here.Contains(r.Key)) continue;
                r.Left = true;
                AddEvent("leave", r.Nickname, x: r.X, y: r.Y);
                Console.WriteLine($"[게임] {r.Nickname} 나감 — 기록은 남겨 둡니다 (이번 판에 다시 들어오면 이어서)");
            }
        }

        // ═══════════════════════════════════════
        // 10. 승패
        // ═══════════════════════════════════════
        private void CheckEnd(List<ClientSession> players)
        {
            List<ClientSession> inGame = players.FindAll(p => p.InGame);

            if (inGame.Count == 0)               { EndGame(false, "모두 나갔습니다");   return; }
            if (_coreHp <= 0)                    { EndGame(false, "코어가 파괴됐습니다"); return; }
            if (inGame.TrueForAll(p => p.Downed)) { EndGame(false, "모두 쓰러졌습니다"); return; }

            if (_phase == Phase.Fighting && _toSpawn == 0 && _enemies.Count == 0)
                WaveClear(inGame);
        }

        /// <summary>
        /// 게임 끝 — 순위를 정해 알리고, 결과는 저장 큐에 "넣기만" 합니다 (8주차)
        ///   저장 큐 → MySQL(트랜잭션) → Redis(랭킹) → MongoDB(게임 로그)
        /// </summary>
        private void EndGame(bool win, string reason)
        {
            _phase        = Phase.Result;
            _phaseEndTick = _tick + BREAK_SECONDS * TICKS_PER_SEC;

            List<ClientSession> inGame = GameServer.Instance.GetSessions().FindAll(p => p.InGame && p.UdpEndPoint != null);

            if (win)
                foreach (var p in inGame) p.Score += WIN_BONUS;      // 승리 보너스는 끝까지 남은 사람만

            // 순위표 = 끝까지 남은 사람 + 이번 판에 있다가 나간 사람 (명단)
            var rows = new List<RoundStat>();
            var here = new HashSet<string>();
            foreach (var p in inGame)
            {
                string key = RosterKey(p);
                here.Add(key);
                rows.Add(new RoundStat
                {
                    Key = key, DbPlayerId = p.DbPlayerId, Nickname = p.Nickname,
                    Score = p.Score, Kills = p.Kills, Revives = p.Revives, Downs = p.Downs,
                });
            }
            foreach (RoundStat r in _roster.Values)
            {
                if (here.Contains(r.Key)) continue;
                if (!r.Left)
                {
                    r.Left = true;                                // 마지막 틱에 나간 사람
                    AddEvent("leave", r.Nickname, x: r.X, y: r.Y);
                }
                rows.Add(r);
            }

            rows.Sort((a, b) =>
                b.Score != a.Score ? b.Score.CompareTo(a.Score) :
                b.Kills != a.Kills ? b.Kills.CompareTo(a.Kills) :
                a.Left  != b.Left  ? a.Left.CompareTo(b.Left) :
                string.CompareOrdinal(a.Nickname, b.Nickname));

            int leftCount = rows.FindAll(r => r.Left).Count;

            var board = new StringBuilder();
            for (int i = 0; i < rows.Count; i++)
            {
                if (board.Length > 0) board.Append('|');
                string name = rows[i].Left ? rows[i].Nickname + "(나감)" : rows[i].Nickname;
                board.Append($"{i + 1},{name},{rows[i].Score},{rows[i].Kills},{rows[i].Revives}");
            }

            string result = win ? "WIN" : "LOSE";
            AddEvent(win ? "win" : "lose", "", wave: _wave, coreHp: _coreHp);

            // 버틴 시간 (설계의 S2C_GAME_RESULT "생존 시간") — DB 에는 matches.started_at · ended_at 으로 남습니다
            DateTime endedAt = DateTime.Now;
            TimeSpan played  = endedAt - _gameStartedAt;
            string playedText = $"{(int)played.TotalMinutes}분 {played.Seconds}초";

            Console.ForegroundColor = win ? ConsoleColor.Green : ConsoleColor.Yellow;
            Console.WriteLine($"[게임] {_roundNo}번째 게임 {(win ? "승리" : "패배")} — {reason} · 웨이브 {_wave}/{WaveCount} · 코어 HP {_coreHp} · {playedText} · {rows.Count}명" +
                              (leftCount > 0 ? $" (중간에 나간 {leftCount}명 포함)" : "") +
                              (rows.Count > 0 ? $" · 1위 {rows[0].Nickname} {rows[0].Score}점" : ""));
            Console.ResetColor();

            GameServer.Instance.Broadcast(new RoundEndPacket
            {
                RoundNo   = _roundNo,
                Board     = board.ToString(),
                NextInSec = BREAK_SECONDS,
                Result    = result,
                Wave      = _wave,
                WaveCount = WaveCount,
                Reason    = $"{reason} · {playedText}",
            });

            var record = new MatchRecord
            {
                RoundNo     = _roundNo,
                StartedAt   = _gameStartedAt,
                EndedAt     = endedAt,
                Result      = result,
                WaveReached = _wave,
                CoreHp      = _coreHp,
                PlayerCount = rows.Count,
                Events      = _events,
            };

            var seen = new HashSet<int>();
            for (int i = 0; i < rows.Count; i++)
            {
                RoundStat r = rows[i];
                if (r.DbPlayerId == 0) continue;           // 손님은 저장하지 않음
                if (!seen.Add(r.DbPlayerId)) continue;

                record.Entries.Add(new MatchEntry
                {
                    PlayerId = r.DbPlayerId,
                    Nickname = r.Nickname,
                    Score    = r.Score,
                    Ranking  = i + 1,
                    Kills    = r.Kills,
                    Revives  = r.Revives,
                    Downs    = r.Downs,
                    Left     = r.Left,
                });
            }

            if (record.Entries.Count > 0)
            {
                if (SlowDbDemo) BlockingSaveForDemo(record);
                else
                {
                    _saveQueue.Enqueue(record);            // ✓ 넣고 바로 다음 틱으로
                    Console.WriteLine($"[게임] {_roundNo}번째 게임 결과를 저장 큐에 넣었습니다 ({record.Entries.Count}명)");
                }
            }

            _enemies.Clear();
            _bullets.Clear();
            _items.Clear();
            _toSpawn = 0;
            foreach (var p in GameServer.Instance.GetSessions()) p.InGame = false;
            _scoreDirty = true;
        }

        /// <summary>--slowdb : 틱 안에서 저장을 기다리면 게임 전체가 멈추는 것을 보여 줍니다</summary>
        private void BlockingSaveForDemo(MatchRecord record)
        {
            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine("[게임] ✗ 틱 안에서 저장을 기다립니다 (--slowdb) — 게임이 멈춥니다");
            Console.ResetColor();

            var sw = Stopwatch.StartNew();
            System.Threading.Thread.Sleep(2000);
            try { MatchRepository.SaveAsync(record).GetAwaiter().GetResult(); }
            catch (Exception ex) { Console.WriteLine($"[게임] 저장 실패 : {ex.Message}"); }

            Console.ForegroundColor = ConsoleColor.Red;
            Console.WriteLine($"[게임] ✗ 저장이 끝났습니다 — {sw.ElapsedMilliseconds}ms 동안 틱이 멈춰 있었습니다");
            Console.ResetColor();
        }

        /// <summary>로그인 직후 — 게임 중이면 지금 웨이브를 알려 줍니다 (TCP)</summary>
        public async Task SendRoundInfoAsync(ClientSession s)
        {
            if (!Active) return;

            await s.SendAsync(new RoundStartPacket
            {
                RoundNo   = _roundNo,
                Wave      = _wave,
                WaveCount = WaveCount,
                CoreMaxHp = CORE_MAX_HP,
            });
        }

        // ═══════════════════════════════════════
        // 게임 로그 (MongoDB 로 갑니다)
        // ═══════════════════════════════════════
        private void AddEvent(string type, string who, int? wave = null, string? enemy = null, int? points = null,
                              int? x = null, int? y = null, int? coreHp = null, string? target = null)
        {
            if (_events.Count >= 5000) return;     // 문서가 끝없이 커지지 않게

            _events.Add(new RoundEvent
            {
                T      = Math.Round((DateTime.Now - _gameStartedAt).TotalSeconds, 1),
                Type   = type,
                Who    = who,
                Wave   = wave ?? _wave,
                Enemy  = enemy,
                Points = points,
                X      = x,
                Y      = y,
                CoreHp = coreHp,
                Target = target,
            });
        }

        // ═══════════════════════════════════════
        // 10. 보내기
        // ═══════════════════════════════════════

        /// <summary>점수판 (TCP) — "id,닉네임,점수|..."</summary>
        private void BroadcastScore(List<ClientSession> players)
        {
            var sb = new StringBuilder();
            foreach (var s in players)
            {
                if (sb.Length > 0) sb.Append('|');
                sb.Append($"{s.PlayerId},{s.Nickname},{s.Score}");
            }
            GameServer.Instance.Broadcast(new ScorePacket { Board = sb.ToString() });
        }

        /// <summary>
        /// 매 틱 UDP 로 보내는 것
        ///
        ///   STATE|ack|id,닉,x,y,hp,쓰러짐,부활%,점수|...     ← ack 만 사람마다 다름
        ///   GAME|단계|웨이브|총웨이브|코어HP|코어최대|남은적|남은초
        ///   ENEMIES|id,x,y,종류,hp|...
        ///   BULLETS|id,x,y,쏜사람|...
        /// </summary>
        private async Task BroadcastAsync(List<ClientSession> players)
        {
            if (players.Count == 0) return;

            var body = new StringBuilder();
            foreach (var s in players)
            {
                int revivePct = s.ReviveTicks * 100 / REVIVE_TICKS;
                long multiSec  = s.MultiUntilTick > _tick ? (s.MultiUntilTick - _tick + TICKS_PER_SEC - 1) / TICKS_PER_SEC : 0;
                body.Append($"|{s.PlayerId},{s.Nickname},{s.X},{s.Y},{s.Hp},{(s.Downed ? 1 : 0)},{revivePct},{s.Score},{s.HeldItem},{s.Shield},{multiSec}");
            }
            string bodyMsg = body.ToString();

            string gameMsg = $"{UdpPacket.GAME}|{(int)_phase}|{_wave}|{WaveCount}|{_coreHp}|{CORE_MAX_HP}|{_toSpawn + _enemies.Count}|{RemainSeconds}";

            var enemies = new StringBuilder(UdpPacket.ENEMIES);
            foreach (var e in _enemies.Values)
                enemies.Append($"|{e.Id},{e.X},{e.Y},{e.Kind},{e.Hp}");
            string enemiesMsg = enemies.ToString();

            var bullets = new StringBuilder(UdpPacket.BULLETS);
            foreach (var b in _bullets.Values)
                bullets.Append($"|{b.Id},{b.X},{b.Y},{b.OwnerId}");
            string bulletsMsg = bullets.ToString();

            var items = new StringBuilder(UdpPacket.ITEMS);
            foreach (var it in _items.Values)
                items.Append($"|{it.Id},{it.X},{it.Y},{it.Kind}");
            string itemsMsg = items.ToString();

            foreach (var s in players)
            {
                if (s.UdpEndPoint == null) continue;

                await _udp.SendToAsync(s.UdpEndPoint, $"{UdpPacket.STATE}|{s.AckSeq}{bodyMsg}");
                await _udp.SendToAsync(s.UdpEndPoint, gameMsg);
                await _udp.SendToAsync(s.UdpEndPoint, enemiesMsg);
                await _udp.SendToAsync(s.UdpEndPoint, bulletsMsg);
                await _udp.SendToAsync(s.UdpEndPoint, itemsMsg);
            }
        }
    }
}
