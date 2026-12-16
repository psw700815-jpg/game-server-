using UnityEngine;

namespace BattleArena
{
    /// <summary>
    /// 플레이어 한 명의 상태
    ///
    ///   좌표 · HP · 쓰러짐 · 점수는 전부 서버가 정합니다 (STATE 로 받음).
    ///   내 좌표만 예측으로 먼저 움직이고, 서버 답이 오면 맞춰 봅니다.
    /// </summary>
    public class PlayerState
    {
        public int    PlayerId  { get; set; }
        public string Nickname  { get; set; } = "Player";
        public int    X         { get; set; }
        public int    Y         { get; set; }
        public int    Hp        { get; set; } = GameConfig.PLAYER_MAX_HP;
        public bool   Downed    { get; set; }
        public int    RevivePct { get; set; }
        public int    Score     { get; set; }
        public bool   IsLocal   { get; set; }   // 내 캐릭터인가?

        /// <summary>마지막으로 움직인 방향 (스페이스 사격 방향)</summary>
        public int FacingDx { get; set; } = 0;
        public int FacingDy { get; set; } = 1;

        /// <summary>격자 좌표를 월드 좌표로 변환</summary>
        public Vector3 WorldPosition
        {
            get { return GridToWorld(X, Y); }
        }

        /// <summary>격자 좌표 → 월드 좌표 (맵 중앙 정렬)</summary>
        public static Vector3 GridToWorld(int x, int y)
        {
            float offsetX = (GameConfig.MAP_WIDTH  - 1) * 0.5f;
            float offsetY = (GameConfig.MAP_HEIGHT - 1) * 0.5f;
            return new Vector3(x - offsetX, y - offsetY, 0f);
        }

        /// <summary>월드 좌표 → 격자 좌표 (마우스 조준용)</summary>
        public static Vector2 WorldToGrid(Vector3 world)
        {
            float offsetX = (GameConfig.MAP_WIDTH  - 1) * 0.5f;
            float offsetY = (GameConfig.MAP_HEIGHT - 1) * 0.5f;
            return new Vector2(world.x + offsetX, world.y + offsetY);
        }
    }
}
