using UnityEngine;

namespace BattleArena
{
    /// <summary>
    /// 게임 전역 설정값
    /// 서버(GameLoop)와 클라이언트가 같은 값을 써야 합니다.
    /// </summary>
    public static class GameConfig
    {
        // ── 접속 ──
        //   기본은 내 PC (127.0.0.1). 다른 PC 의 서버에 붙을 때만 실행 인자로 -ip 192.168.0.5
        public static string ServerIp
        {
            get
            {
                string[] args = System.Environment.GetCommandLineArgs();
                for (int i = 0; i < args.Length - 1; i++)
                    if (args[i] == "-ip" && !string.IsNullOrWhiteSpace(args[i + 1]))
                        return args[i + 1];
                return "127.0.0.1";
            }
        }
        public const int TCP_PORT = 7777;
        public const int UDP_PORT = 7778;

        // ── 맵 크기 (격자 단위) ──
        public const int MAP_WIDTH  = 20;
        public const int MAP_HEIGHT = 12;

        // ── 코어 (맵 가운데 2x2) — 서버 GameLoop.CORE_X0 ~ CORE_Y1 과 같아야 함 ──
        //   플레이어는 코어 칸에 들어갈 수 없습니다. 예측(StepGrid)도 같은 규칙을 씁니다.
        public const int CORE_X0 = 9;
        public const int CORE_Y0 = 5;
        public const int CORE_X1 = 10;
        public const int CORE_Y1 = 6;

        public const int PLAYER_MAX_HP = 3;

        // ── 이동 ──
        //
        //  ★ 이 값은 서버의 GameLoop.STEP_TICKS 와 같아야 합니다
        //
        //      서버   STEP_TICKS = 4   →  4 x 33ms = 132ms
        //      클라   MOVE_COOLDOWN   =  0.132초
        //
        //  클라가 더 빠르면 입력이 서버 버퍼에 쌓여 조작이 밀립니다.
        //  클라가 더 느리면 손해만 봅니다.
        //  예측이 맞으려면 양쪽 속도가 같아야 합니다.
        public const float MOVE_COOLDOWN = 0.132f;

        // ── 사격 ──
        //   서버 FIRE_TICKS = 8 (264ms). 클라는 살짝 느리게 보내서 서버에서 버려지지 않게 합니다.
        //   클라가 더 빨리 보내도 서버가 막습니다 (치트 점검 4번).
        public const float FIRE_COOLDOWN = 0.27f;

        // ── 색상 (플레이어 4명) ──
        public static readonly Color[] PlayerColors = {
            new Color(0.18f, 0.75f, 0.44f),  // 초록 (나)
            new Color(0.98f, 0.38f, 0.40f),  // 빨강
            new Color(0.31f, 0.60f, 0.85f),  // 파랑
            new Color(0.96f, 0.62f, 0.14f),  // 주황
        };

        // ── 적 3종 (서버 EnemyKind 순서) ──
        public static readonly string[] EnemyNames  = { "슬라임", "러너", "브루트" };
        public static readonly Color[]  EnemyColors = {
            new Color(0.55f, 0.85f, 0.35f),  // 슬라임 : 연두
            new Color(0.98f, 0.85f, 0.30f),  // 러너   : 노랑 (빠름)
            new Color(0.70f, 0.40f, 0.95f),  // 브루트 : 보라 (단단함)
        };
        public static readonly float[]  EnemySizes  = { 0.65f, 0.48f, 0.92f };

        // ── 파워업 3종 (서버 ItemKind 순서) ──
        public static readonly string[] ItemNames   = { "멀티샷", "보호막", "회복" };
        public static readonly string[] ItemLetters = { "M", "S", "H" };
        public static readonly Color[]  ItemColors  = {
            new Color(1.00f, 0.60f, 0.25f),  // 멀티샷 : 주황
            new Color(0.45f, 0.80f, 1.00f),  // 보호막 : 하늘
            new Color(0.45f, 0.95f, 0.55f),  // 회복   : 초록
        };
        public static readonly Color ColorShieldRing = new Color(0.45f, 0.80f, 1.00f, 0.45f);

        // ── 색상 (기타) ──
        public static readonly Color ColorBackground = new Color(0.10f, 0.12f, 0.23f);
        public static readonly Color ColorGrid       = new Color(0.16f, 0.19f, 0.32f);
        public static readonly Color ColorCore       = new Color(0.35f, 0.80f, 0.98f);
        public static readonly Color ColorMyBullet   = new Color(1.00f, 0.95f, 0.55f);
        public static readonly Color ColorBullet     = new Color(0.75f, 0.85f, 1.00f);
        public static readonly Color ColorDowned     = new Color(0.45f, 0.45f, 0.50f, 0.85f);

        /// <summary>격자 좌표가 맵 안에 있는지 검사</summary>
        public static bool IsInside(int x, int y)
        {
            return x >= 0 && x < MAP_WIDTH && y >= 0 && y < MAP_HEIGHT;
        }

        /// <summary>코어 칸인가 (서버 GameLoop.IsCore 와 같은 식)</summary>
        public static bool IsCore(int x, int y)
        {
            return x >= CORE_X0 && x <= CORE_X1 && y >= CORE_Y0 && y <= CORE_Y1;
        }
    }
}
