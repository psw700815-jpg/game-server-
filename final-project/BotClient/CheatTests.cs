using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;

namespace BotClient
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  치트 점검 — 6주차 "서버 권위" 를 내 게임에 다시 확인
    ///
    ///    1. 순간이동      MOVE 에 DX=20            → 한 칸 / 8방향 검사
    ///    2. 남의 번호     공격자 소켓 + 피해자 ID   → 처음 등록한 주소만 받기
    ///    3. 속도핵        DX=1 을 쉬지 않고 보냄    → 입력 줄 5개 + 4틱에 한 걸음
    ///    4. 연사핵        FIRE 를 초당 100번        → 사격 쿨타임 + 동시 총알 4발
    ///    5. 이상한 방향   FIRE 에 DX=5             → 8방향 검사
    ///    6. SQL 인젝션    닉네임 ' OR 1=1 #          → 파라미터(@nick)
    ///    7. 없는 아이템   파워업 없이 USE 를 연타    → 서버의 보유 기록(HeldItem)만 믿기
    ///
    ///  서버를 --nodefense 로 켜면 3 · 4 번이 "뚫림" 으로 바뀝니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class CheatTests
    {
        private static int _pass, _fail;

        public static async Task<int> RunAsync()
        {
            Console.WriteLine("  봇 두 명을 접속시킵니다 (피해자 · 공격자)...");
            Bot victim   = await Bot.ConnectAsync("피해자");
            Bot attacker = await Bot.ConnectAsync("공격자");

            if (victim.PlayerId == 0 || attacker.PlayerId == 0)
            {
                Console.WriteLine($"  로그인 실패 : {victim.WelcomeMessage} / {attacker.WelcomeMessage}");
                return 1;
            }

            if (!await WaitInWorldAsync(victim) || !await WaitInWorldAsync(attacker))
            {
                Console.WriteLine("  STATE 에 내 캐릭터가 안 나옵니다. 서버 UDP 를 확인하세요.");
                return 1;
            }
            Console.WriteLine($"  피해자 id={victim.PlayerId} {Pos(victim.Me())} · 공격자 id={attacker.PlayerId} {Pos(attacker.Me())}");
            Console.WriteLine();

            // 공격자를 위쪽 빈 줄(y=2)의 왼쪽 끝으로 정상 속도로 옮겨 둡니다 (코어가 없는 줄)
            await WalkToAsync(attacker, 0, 2);

            await TeleportAsync(attacker);
            await ImpersonateAsync(attacker, victim);
            await SpeedHackAsync(attacker);
            await RapidFireAsync(attacker);
            await BadDirectionAsync(attacker);
            await SqlInjectionAsync();
            await FakeItemUseAsync(attacker, victim);

            Console.WriteLine();
            Console.WriteLine($"  결과 : 차단 {_pass} · 뚫림 {_fail}");
            victim.Close();
            attacker.Close();
            return _fail == 0 ? 0 : 2;
        }

        // ── 1 ──
        private static async Task TeleportAsync(Bot a)
        {
            Console.WriteLine("  [1] 순간이동 — MOVE 에 DX=20 을 적어 보냅니다");
            var before = a.Me();
            await a.MoveAsync(20, 0);
            await Task.Delay(400);
            var after = a.Me();
            Console.WriteLine($"      {Pos(before)} → {Pos(after)}");
            Judge(before != null && after != null && Math.Abs(after.Value.X - before.Value.X) <= 1,
                  "한 칸 · 8방향만 받습니다.", "DX 크기를 검사하지 않습니다.");
        }

        // ── 2 ──
        private static async Task ImpersonateAsync(Bot a, Bot victim)
        {
            Console.WriteLine($"  [2] 남의 번호 — 공격자 소켓으로 피해자(id {victim.PlayerId}) 번호를 적어 MOVE 5번");
            var before = victim.Me();
            for (int i = 0; i < 5; i++)
            {
                await a.MoveAsAsync(victim.PlayerId, 0, -1);
                await Task.Delay(150);
            }
            await Task.Delay(300);
            var after = victim.Me();
            Console.WriteLine($"      피해자 {Pos(before)} → {Pos(after)}");
            Judge(before != null && after != null && after.Value.X == before.Value.X && after.Value.Y == before.Value.Y,
                  "처음 등록한 주소에서 온 패킷만 받습니다.", "패킷의 PlayerId 를 그대로 믿습니다.");
        }

        // ── 3 ──
        private static async Task SpeedHackAsync(Bot a)
        {
            const int WAIT_MS = 600;
            Console.WriteLine("  [3] 속도핵 — DX=1 을 600ms 동안 쉬지 않고 보냅니다");
            var before = a.Me();
            int sent = 0;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < WAIT_MS)
            {
                for (int k = 0; k < 4; k++) { await a.MoveAsync(1, 0); sent++; }
                await Task.Delay(10);
            }
            await Task.Delay(100);   // 마지막 STATE 가 도착할 시간
            var after = a.Me();
            int honest = (WAIT_MS + 100) / 132;   // 기다린 100ms 포함
            int moved = (after?.X ?? 0) - (before?.X ?? 0);
            Console.WriteLine($"      MOVE {sent}개 전송 · {Pos(before)} → {Pos(after)} · {moved}칸 (정상 속도면 약 {honest}칸)");
            Judge(before != null && after != null && moved <= honest + 2,
                  "몇 개를 보내든 4틱에 한 걸음입니다.", "보낸 만큼 움직입니다 (입력 줄 · 걸음 쿨타임 확인).");
            await Task.Delay(800);   // 남은 입력 줄 비우기
        }

        // ── 4 ──
        private static async Task RapidFireAsync(Bot a)
        {
            const int WAIT_MS = 1000;
            Console.WriteLine("  [4] 연사핵 — FIRE 를 1초 동안 초당 100번 보냅니다 (위쪽으로)");
            if (a.Phase != 2)
            {
                Console.WriteLine("      웨이브가 시작될 때까지 기다립니다 (사격은 전투 중에만 됩니다)...");
                var wait = Stopwatch.StartNew();
                while (a.Phase != 2 && wait.ElapsedMilliseconds < 15000) await Task.Delay(100);
            }
            var seen = new HashSet<int>();
            int sent = 0;
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < WAIT_MS)
            {
                await a.FireAsync(0, -1);
                sent++;
                foreach (int id in a.MyBulletIds()) seen.Add(id);
                await Task.Delay(10);
            }
            for (int i = 0; i < 10; i++) { foreach (int id in a.MyBulletIds()) seen.Add(id); await Task.Delay(10); }

            // 서버 쿨타임 8틱(264ms) 이지만 네트워크 흔들림 여유 2틱을 봐주므로 가장 빠르면 6틱(198ms) 에 한 발
            int honest = WAIT_MS / 198 + 2;
            Console.WriteLine($"      FIRE {sent}개 전송 · 서버가 만든 총알 {seen.Count}발 (쿨타임대로면 최대 약 {honest}발)");
            Judge(seen.Count > 0 && seen.Count <= honest,
                  "사격 쿨타임만큼만 총알이 나갑니다.",
                  seen.Count == 0 ? "총알이 하나도 안 나왔습니다 (전투 중이 아니거나 쓰러짐)." : "보낸 만큼 총알이 나갑니다.");
        }

        // ── 5 ──
        private static async Task BadDirectionAsync(Bot a)
        {
            Console.WriteLine("  [5] 이상한 방향 — FIRE 에 DX=5 (한 번에 5칸씩 나는 총알?)");
            await Task.Delay(400);   // 쿨타임 풀리기 기다림
            var before = new HashSet<int>(a.MyBulletIds());
            await a.FireAsync(5, 0);
            await Task.Delay(150);
            int made = 0;
            foreach (int id in a.MyBulletIds()) if (!before.Contains(id)) made++;
            Console.WriteLine($"      새 총알 {made}발");
            Judge(made == 0, "8방향이 아니면 버립니다.", "DX 크기를 검사하지 않습니다.");
        }

        // ── 6 ──
        private static async Task SqlInjectionAsync()
        {
            const string payload = "' OR 1=1 #";
            Console.WriteLine($"  [6] SQL 인젝션 — 닉네임 {payload}");
            Bot evil = await Bot.ConnectAsync(payload);
            Console.WriteLine($"      서버 응답 : {evil.WelcomeMessage}");
            Console.WriteLine($"      서버가 정한 이름 : {(evil.ServerNickname.Length > 0 ? evil.ServerNickname : "(없음)")}");
            if (evil.WelcomeMessage.Contains("DB"))
                Console.WriteLine("      → 판정 불가 : 서버가 DB 없이 돌고 있습니다.");
            else
                Judge(evil.ServerNickname == payload, "입력이 닉네임 '값' 으로만 쓰였습니다.", "남의 계정으로 로그인되었습니다.");
            evil.Close();
        }

        // ─────────────────────────────────────────
        private static async Task<bool> WaitInWorldAsync(Bot b)
        {
            var sw = Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < 5000)
            {
                if (b.Me() != null) return true;
                await b.MoveAsync(0, 0);
                await Task.Delay(200);
            }
            return false;
        }

        /// <summary>정상 속도(140ms 간격)로 목표 칸까지 걸어갑니다</summary>
        private static async Task WalkToAsync(Bot b, int tx, int ty)
        {
            for (int i = 0; i < 40; i++)
            {
                var me = b.Me();
                if (me == null) { await Task.Delay(100); continue; }
                int dx = Math.Sign(tx - me.Value.X), dy = Math.Sign(ty - me.Value.Y);
                if (dx == 0 && dy == 0) break;
                // 코어 칸이면 세로 먼저
                if (Bot.IsCore(me.Value.X + dx, me.Value.Y + dy)) dx = 0;
                await b.MoveAsync(dx, dy);
                await Task.Delay(Bot.MOVE_MS + 20);
            }
            await Task.Delay(300);
        }

        // ── 7 ──
        private static async Task FakeItemUseAsync(Bot a, Bot victim)
        {
            Console.WriteLine("  [7] 없는 아이템 — 파워업 없이 USE(나에게 · 팀에게) 를 20번 보냅니다");
            PlayerView? me = a.Me();
            if (me == null || me.Value.Item >= 0)
            {
                Console.WriteLine("      → 판정 불가 : 공격자가 진짜 파워업을 들고 있습니다.");
                return;
            }
            for (int i = 0; i < 20; i++) { await a.UseAsync(i % 2 == 1); await Task.Delay(20); }
            await Task.Delay(200);

            PlayerView? m = a.Me(), v = victim.Me();
            int shield = (m?.Shield ?? 0) + (v?.Shield ?? 0);
            int multi  = (m?.MultiSec ?? 0) + (v?.MultiSec ?? 0);
            Console.WriteLine($"      공격자 보호막 {m?.Shield ?? 0} · 멀티샷 {m?.MultiSec ?? 0}초 / 피해자 보호막 {v?.Shield ?? 0} · 멀티샷 {v?.MultiSec ?? 0}초");
            Judge(shield == 0 && multi == 0, "서버가 들고 있다고 기록한 아이템만 쓸 수 있습니다.", "없는 아이템의 효과가 생겼습니다.");
        }

        private static void Judge(bool blocked, string ok, string bad)
        {
            if (blocked)
            {
                _pass++;
                Console.ForegroundColor = ConsoleColor.Green;
                Console.WriteLine($"      → 차단 : {ok}");
            }
            else
            {
                _fail++;
                Console.ForegroundColor = ConsoleColor.Red;
                Console.WriteLine($"      → 뚫림 : {bad}");
            }
            Console.ResetColor();
        }

        private static string Pos(PlayerView? p) => p == null ? "(모름)" : $"({p.Value.X},{p.Value.Y})";
    }
}
