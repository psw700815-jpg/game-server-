using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace BotClient
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  봇 클라이언트 — 혼자서도 협동 게임을 시험할 수 있게
    ///
    ///  쓰는 법
    ///    dotnet run                     봇 2명이 접속해서 같이 싸웁니다
    ///    dotnet run -- --bots 1         봇 1명 (Unity 클라 1개 + 봇 1명으로 2인 협동)
    ///    dotnet run -- --games 1        게임 1판이 끝나면 종료
    ///    dotnet run -- --cheat          치트 점검 7가지 (서버 권위 확인)
    ///    dotnet run -- --kamikaze       시험용 : 마지막 봇이 적에게 부딪혀 쓰러짐 → 다른 봇이 부활
    ///    dotnet run -- --ip 192.168.0.5 다른 PC 의 서버에 접속
    ///
    ///  봇이 보내는 것은 Unity 클라이언트와 똑같습니다 (방향만 · 정상 간격만).
    /// ═══════════════════════════════════════════════
    /// </summary>
    public static class Program
    {
        public static async Task<int> Main(string[] args)
        {
            Console.OutputEncoding = Encoding.UTF8;

            int bots = 2, games = 0;
            bool cheat = false, kamikaze = false;
            string name = "봇";

            for (int i = 0; i < args.Length; i++)
            {
                switch (args[i])
                {
                    case "--bots":  if (i + 1 < args.Length) int.TryParse(args[++i], out bots); break;
                    case "--games": if (i + 1 < args.Length) int.TryParse(args[++i], out games); break;
                    case "--name":  if (i + 1 < args.Length) name = args[++i]; break;
                    case "--ip":    if (i + 1 < args.Length) Bot.ServerIp = args[++i]; break;
                    case "--cheat": cheat = true; break;
                    case "--kamikaze": kamikaze = true; break;   // 시험용 : 마지막 봇이 적에게 부딪혀 쓰러짐 → 부활 확인
                }
            }
            bots = Math.Clamp(bots, 1, 4);

            Console.WriteLine("╔══════════════════════════════════════════╗");
            Console.WriteLine("║   배틀아레나 봇 클라이언트                 ║");
            Console.WriteLine("╚══════════════════════════════════════════╝");

            try
            {
                if (cheat) return await CheatTests.RunAsync();
                return await RunBotsAsync(bots, games, name, kamikaze);
            }
            catch (System.Net.Sockets.SocketException ex)
            {
                Console.WriteLine($"  접속 실패 : {ex.Message}");
                Console.WriteLine("  서버(BattleArenaServer)가 먼저 떠 있어야 합니다.");
                return 1;
            }
        }

        private static async Task<int> RunBotsAsync(int count, int games, string name, bool kamikaze)
        {
            var list = new List<Bot>();
            for (int i = 1; i <= count; i++)
            {
                Bot b = await Bot.ConnectAsync($"{name}{i}", verbose: i == 1);
                Console.WriteLine($"  {b.Tag} id={b.PlayerId} · {b.WelcomeMessage}");
                if (b.PlayerId == 0) { Console.WriteLine("  로그인 실패"); return 1; }
                list.Add(b);
            }

            Console.WriteLine(games > 0 ? $"  게임 {games}판이 끝나면 종료합니다." : "  Ctrl+C 로 종료합니다.");
            Console.WriteLine();

            using var cts = new CancellationTokenSource();
            Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

            var tasks = new List<Task>();
            for (int i = 0; i < list.Count; i++)
                tasks.Add(Brain.PlayAsync(list[i], cts.Token, kamikaze && i == list.Count - 1));

            // 상태 한 줄 (3초마다)
            _ = Task.Run(async () =>
            {
                while (!cts.IsCancellationRequested)
                {
                    await Task.Delay(3000);
                    int[] g = list[0].Game();
                    string phase = g[0] switch { 0 => "대기", 1 => "준비", 2 => "전투", 3 => "결과", _ => "?" };
                    var sb = new StringBuilder($"  · {phase} 웨이브 {g[1]}/{g[2]} 코어 {g[3]}/{g[4]} 남은 적 {g[5]} |");
                    foreach (var p in list[0].Players())
                        sb.Append($" {p.Nick}({p.X},{p.Y}) HP{p.Hp}{(p.Down ? " 쓰러짐" : "")} {p.Score}점");
                    Console.WriteLine(sb.ToString());
                }
            });

            if (games > 0)
            {
                while (!cts.IsCancellationRequested && list[0].RoundEndCount < games && !list[0].Closed)
                    await Task.Delay(200);
                await Task.Delay(1500);   // 저장 결과(채팅) 받을 시간
                lock (list[0].Chats)
                    foreach (string c in list[0].Chats) Console.WriteLine($"  [서버 알림] {c}");
                cts.Cancel();
            }

            await Task.WhenAll(tasks);
            foreach (var b in list) b.Close();
            return 0;
        }
    }
}
