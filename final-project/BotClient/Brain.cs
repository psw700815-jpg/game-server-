using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;

namespace BotClient
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  봇 두뇌 — 사람 대신 협동 플레이를 합니다
    ///
    ///  우선순위
    ///    1. 적이 바로 옆이면 한 칸 피한다
    ///    2. 쓰러진 동료가 있으면 옆으로 가서 3초 서 있는다 (부활)
    ///    3. 가까운(5칸 안) 파워업이 있고 손이 비었으면 주우러 간다
    ///    4. 적과 같은 줄(가로 · 세로 · 대각선)에 서서 쏜다
    ///
    ///  파워업을 주우면 바로 씁니다. 회복은 다친 동료가 있으면 팀에게,
    ///  나머지는 나 · 팀을 번갈아 써서 SELF / TEAM 둘 다 시험합니다.
    ///
    ///  봇도 정상 클라이언트와 같은 간격으로만 보냅니다 (걸음 140ms · 사격 280ms).
    ///  맞았는지 · 죽었는지는 전부 서버가 정합니다. 봇은 방향만 보냅니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class Brain
    {
        private static readonly (int dx, int dy)[] Dirs =
        {
            (0, 0), (1, 0), (-1, 0), (0, 1), (0, -1), (1, 1), (1, -1), (-1, 1), (-1, -1),
        };

        /// <param name="kamikaze">시험용 — 적에게 일부러 부딪혀 쓰러지는 봇 (부활 확인용 · 쏘지 않음)</param>
        public static async Task PlayAsync(Bot bot, CancellationToken ct, bool kamikaze = false)
        {
            var sw = Stopwatch.StartNew();
            long lastMove = -10000, lastFire = -10000, lastHello = 0, lastUse = -10000;
            bool teamNext = bot.PlayerId % 2 == 0;

            while (!ct.IsCancellationRequested && !bot.Closed)
            {
                try { await Task.Delay(30, ct); } catch { break; }
                long now = sw.ElapsedMilliseconds;

                PlayerView? meN = bot.Me();
                if (meN == null)
                {
                    // 아직 월드에 없음 — 주소 등록용 제자리 MOVE 를 가끔 보냄
                    if (now - lastHello > 500) { await bot.MoveAsync(0, 0); lastHello = now; }
                    continue;
                }
                PlayerView me = meN.Value;
                if (me.Down) continue;

                List<PlayerView> players = bot.Players();
                List<EnemyView>  enemies = bot.Enemies();
                bool fighting = bot.Phase == 2;

                // ── 파워업 쓰기 ──
                if (!kamikaze && me.Item >= 0 && now - lastUse > 500)
                {
                    bool team;
                    if (me.Item == 2)   // 회복 : 다친 동료가 있으면 팀에게
                    {
                        team = false;
                        foreach (var p in players)
                            if (p.Id != me.Id && !p.Down && p.Hp < 3) team = true;
                    }
                    else { team = teamNext; teamNext = !teamNext; }

                    await bot.UseAsync(team);
                    lastUse = now;
                }

                // ── 사격 ──
                if (!kamikaze && fighting && now - lastFire >= Bot.FIRE_MS)
                {
                    var shot = PickShot(me.X, me.Y, enemies);
                    if (shot != null)
                    {
                        await bot.FireAsync(shot.Value.dx, shot.Value.dy);
                        lastFire = now;
                    }
                }

                // ── 이동 ──
                if (now - lastMove < Bot.MOVE_MS) continue;
                var (mx, my) = kamikaze ? Chase(me, enemies) : PickMove(me, players, enemies, bot.Items());
                if (mx != 0 || my != 0)
                {
                    await bot.MoveAsync(mx, my);
                    lastMove = now;
                }
            }
        }

        // ─────────────────────────────────────────
        // 쏠 방향 : 같은 줄 · 12칸 안 · 코어에 막히지 않는 가장 가까운 적
        // ─────────────────────────────────────────
        public static (int dx, int dy)? PickShot(int x, int y, List<EnemyView> enemies)
        {
            (int dx, int dy)? best = null;
            int bestDist = int.MaxValue;
            foreach (var e in enemies)
            {
                if (!ClearLine(x, y, e.X, e.Y, out int sx, out int sy, out int dist)) continue;
                if (dist < bestDist) { bestDist = dist; best = (sx, sy); }
            }
            return best;
        }

        /// <summary>같은 줄이고, 사이에 코어가 없고, 사거리 안인가</summary>
        public static bool ClearLine(int x, int y, int tx, int ty, out int sx, out int sy, out int dist)
        {
            int ddx = tx - x, ddy = ty - y;
            sx = Math.Sign(ddx); sy = Math.Sign(ddy);
            dist = Math.Max(Math.Abs(ddx), Math.Abs(ddy));
            if (dist == 0 || dist > 12) return false;
            if (ddx != 0 && ddy != 0 && Math.Abs(ddx) != Math.Abs(ddy)) return false;   // 같은 줄이 아님

            for (int i = 1; i < dist; i++)
                if (Bot.IsCore(x + sx * i, y + sy * i)) return false;
            return true;
        }

        // ─────────────────────────────────────────
        // 갈 방향 : 제자리를 포함한 9칸 중 점수가 가장 좋은 칸
        // ─────────────────────────────────────────
        private static (int dx, int dy) PickMove(PlayerView me, List<PlayerView> players, List<EnemyView> enemies, List<ItemView> items)
        {
            // 주우러 갈 파워업 (손이 비었을 때 · 5칸 안 · 가장 가까운)
            ItemView? item = null;
            if (me.Item < 0)
            {
                int itemDist = 6;
                foreach (var it in items)
                {
                    int d = Cheb(me.X, me.Y, it.X, it.Y);
                    if (d < itemDist) { itemDist = d; item = it; }
                }
            }

            // 쓰러진 동료 (가장 가까운)
            PlayerView? downed = null;
            int downDist = int.MaxValue;
            foreach (var p in players)
            {
                if (p.Id == me.Id || !p.Down) continue;
                int d = Cheb(me.X, me.Y, p.X, p.Y);
                if (d < downDist) { downDist = d; downed = p; }
            }

            // 노릴 적 : 코어에 가장 가까운 적 (가장 급한 적)
            EnemyView? target = null;
            int targetCore = int.MaxValue;
            foreach (var e in enemies)
            {
                int d = CoreDist(e.X, e.Y);
                if (d < targetCore) { targetCore = d; target = e; }
            }

            (int dx, int dy) best = (0, 0);
            double bestScore = double.MaxValue;

            foreach (var (dx, dy) in Dirs)
            {
                int nx = me.X + dx, ny = me.Y + dy;
                if (nx < 0 || ny < 0 || nx >= Bot.MAP_W || ny >= Bot.MAP_H) continue;
                if (Bot.IsCore(nx, ny)) continue;

                double score = 0;

                // 1. 적에게 닿으면 HP 가 깎입니다 — 적 옆 칸은 크게 감점
                foreach (var e in enemies)
                {
                    int d = Cheb(nx, ny, e.X, e.Y);
                    if (d == 0) score += 1000;
                    else if (d == 1) score += 200;
                }

                // 동료와 같은 칸이면 감점 (둘이 겹쳐 서면 같은 적만 쏘게 됨)
                foreach (var p in players)
                    if (p.Id != me.Id && !p.Down && p.X == nx && p.Y == ny) score += 15;

                // 2. 쓰러진 동료 옆 (부활)
                if (downed != null)
                {
                    int d = Cheb(nx, ny, downed.Value.X, downed.Value.Y);
                    score += d <= 1 ? 0 : d * 30;
                }
                // 3. 가까운 파워업
                else if (item != null)
                {
                    score += Cheb(nx, ny, item.Value.X, item.Value.Y) * 25;
                }
                // 4. 적과 같은 줄
                else if (target != null)
                {
                    var t = target.Value;
                    if (ClearLine(nx, ny, t.X, t.Y, out _, out _, out int dist))
                        score += dist < 2 ? 50 : dist * 0.5;
                    else
                    {
                        int ax = Math.Abs(t.X - nx), ay = Math.Abs(t.Y - ny);
                        int miss = Math.Min(Math.Min(ax, ay), Math.Abs(ax - ay));
                        score += 20 + miss * 10 + Math.Max(ax, ay) * 0.5;
                    }
                }
                // 5. 할 일이 없으면 코어 근처에서 대기
                else
                {
                    score += Math.Max(0, CoreDist(nx, ny) - 2) * 5;
                }

                if (dx == 0 && dy == 0) score -= 0.1;   // 비슷하면 가만히
                if (score < bestScore) { bestScore = score; best = (dx, dy); }
            }
            return best;
        }

        /// <summary>가장 가까운 적 쪽으로 한 칸 (코어 칸은 피해서)</summary>
        private static (int dx, int dy) Chase(PlayerView me, List<EnemyView> enemies)
        {
            (int dx, int dy) best = (0, 0);
            int bestD = int.MaxValue;
            foreach (var (dx, dy) in Dirs)
            {
                int nx = me.X + dx, ny = me.Y + dy;
                if (nx < 0 || ny < 0 || nx >= Bot.MAP_W || ny >= Bot.MAP_H || Bot.IsCore(nx, ny)) continue;
                foreach (var e in enemies)
                {
                    int d = Cheb(nx, ny, e.X, e.Y);
                    if (d < bestD) { bestD = d; best = (dx, dy); }
                }
            }
            return best;
        }

        public static int Cheb(int x1, int y1, int x2, int y2) => Math.Max(Math.Abs(x1 - x2), Math.Abs(y1 - y2));

        private static int CoreDist(int x, int y)
        {
            int dx = x < Bot.CORE_X0 ? Bot.CORE_X0 - x : x > Bot.CORE_X1 ? x - Bot.CORE_X1 : 0;
            int dy = y < Bot.CORE_Y0 ? Bot.CORE_Y0 - y : y > Bot.CORE_Y1 ? y - Bot.CORE_Y1 : 0;
            return Math.Max(dx, dy);
        }
    }
}
