using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;

namespace BotClient
{
    /// <summary>서버가 UDP 로 보내 주는 한 사람</summary>
    public struct PlayerView
    {
        public int Id, X, Y, Hp, RevivePct, Score;
        public int Item, Shield, MultiSec;      // 들고 있는 파워업(-1 없음) · 보호막 횟수 · 멀티샷 남은 초
        public bool Down;
        public string Nick;
    }

    /// <summary>바닥의 파워업 하나 (0 멀티샷 · 1 보호막 · 2 회복)</summary>
    public struct ItemView
    {
        public int Id, X, Y, Kind;
    }

    /// <summary>적 하나</summary>
    public struct EnemyView
    {
        public int Id, X, Y, Kind, Hp;
    }

    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  봇 하나 — TCP 로그인 + UDP 조작
    ///
    ///  서버로 보내는 것은 Unity 클라이언트와 똑같습니다.
    ///    TCP  LOGIN (길이 4바이트 + JSON)
    ///    UDP  MOVE|id|seq|dx|dy     방향만
    ///    UDP  FIRE|id|seq|dx|dy     쏘는 방향만 (맞았는지는 서버가 판정)
    ///    UDP  USE|id|seq|mode|0     파워업 쓰기 (0 나에게 · 1 팀에게)
    ///
    ///  서버가 보내는 UDP 는 받는 즉시 "가장 최근 것" 만 남깁니다.
    ///  (초당 30번 오기 때문에 쌓인 옛날 상태로 판단하면 늦습니다)
    /// ═══════════════════════════════════════════════
    /// </summary>
    public class Bot
    {
        public static string ServerIp = "127.0.0.1";
        private const int TCP_PORT = 7777;
        private const int UDP_PORT = 7778;

        // 서버와 같은 값 (GameLoop)
        public const int MAP_W = 20, MAP_H = 12;
        public const int CORE_X0 = 9, CORE_Y0 = 5, CORE_X1 = 10, CORE_Y1 = 6;
        public const int MOVE_MS = 140;    // 서버 걸음 4틱(132ms) 보다 살짝 느리게
        public const int FIRE_MS = 280;    // 서버 사격 8틱(264ms) 보다 살짝 느리게

        private Socket _tcp = null!;
        private Socket _udp = null!;
        private IPEndPoint _server = null!;
        private readonly SemaphoreSlim _tcpSend = new(1, 1);

        private int _moveSeq;
        private int _fireSeq;
        private int _useSeq;

        public int    PlayerId { get; private set; }
        public string Nickname { get; private set; } = "";
        public string ServerNickname { get; private set; } = "";
        public string WelcomeMessage { get; private set; } = "";
        public bool   Verbose { get; set; }
        public bool   Closed { get; private set; }

        // 가장 최근 UDP (받는 스레드가 덮어씀)
        private volatile string _state   = "";
        private volatile string _game    = "";
        private volatile string _enemies = "";
        private volatile string _bullets = "";
        private volatile string _items   = "";

        // TCP 로 받은 것 중 테스트에서 확인할 것
        public volatile string LastRoundEnd = "";
        public int RoundEndCount;
        public int RoundStartCount;
        public readonly List<string> Chats = new();

        public string Tag => $"[{Nickname}]";

        public static async Task<Bot> ConnectAsync(string nickname, bool verbose = false)
        {
            var bot = new Bot { Nickname = nickname, Verbose = verbose };

            bot._tcp = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
            await bot._tcp.ConnectAsync(IPAddress.Parse(ServerIp), TCP_PORT);
            await bot.SendJsonAsync(new { Type = 1, Nickname = nickname });

            // WELCOME 이 올 때까지 (DB 조회 때문에 다른 패킷이 먼저 올 수 있음)
            for (int i = 0; i < 20; i++)
            {
                string? msg = await bot.ReceiveJsonAsync(5000);
                if (msg == null) break;
                JObject p;
                try { p = JObject.Parse(msg); } catch { continue; }

                int type = (int?)p["Type"] ?? 0;
                if (type == 11)
                {
                    bot.PlayerId       = (int?)p["PlayerId"] ?? 0;
                    bot.WelcomeMessage = (string?)p["Message"] ?? "";
                    bot.ServerNickname = (string?)p["Nickname"] ?? "";
                    break;
                }
                if (type == 21 && ((string?)p["Message"] ?? "").Contains("이미 접속 중"))
                {
                    bot.WelcomeMessage = (string?)p["Message"] ?? "";
                    break;
                }
            }

            bot._udp = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            bot._udp.Bind(new IPEndPoint(IPAddress.Any, 0));
            bot._server = new IPEndPoint(IPAddress.Parse(ServerIp), UDP_PORT);

            _ = Task.Run(bot.UdpReceiveLoop);
            _ = bot.TcpReceiveLoopAsync();

            // 첫 UDP 로 내 주소를 서버에 등록 (제자리 MOVE)
            if (bot.PlayerId != 0) await bot.MoveAsync(0, 0);
            return bot;
        }

        // ═══════════════════════════════════════════
        // 보내기
        // ═══════════════════════════════════════════
        public Task MoveAsync(int dx, int dy) => SendUdpAsync($"MOVE|{PlayerId}|{++_moveSeq}|{dx}|{dy}");
        public Task FireAsync(int dx, int dy) => SendUdpAsync($"FIRE|{PlayerId}|{++_fireSeq}|{dx}|{dy}");
        public Task UseAsync(bool team)       => SendUdpAsync($"USE|{PlayerId}|{++_useSeq}|{(team ? 1 : 0)}|0");

        /// <summary>치트 테스트용 — 남의 번호를 적어서 보냄</summary>
        public Task MoveAsAsync(int playerId, int dx, int dy) => SendUdpAsync($"MOVE|{playerId}|{++_moveSeq}|{dx}|{dy}");

        public Task SendRawUdpAsync(string text) => SendUdpAsync(text);

        public Task ChatAsync(string text) => SendJsonAsync(new { Type = 2, Message = text });

        private async Task SendUdpAsync(string text)
        {
            if (Closed) return;
            byte[] d = Encoding.UTF8.GetBytes(text);
            try { await _udp.SendToAsync(new ArraySegment<byte>(d), SocketFlags.None, _server); }
            catch { }
        }

        // ═══════════════════════════════════════════
        // 받기 — UDP 는 최신 것만 남김
        // ═══════════════════════════════════════════
        private void UdpReceiveLoop()
        {
            byte[] buf = new byte[8192];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);
            while (!Closed)
            {
                int n;
                try { n = _udp.ReceiveFrom(buf, ref from); }
                catch { break; }
                string msg = Encoding.UTF8.GetString(buf, 0, n);
                if      (msg.StartsWith("STATE|"))   _state   = msg;
                else if (msg.StartsWith("GAME|"))    _game    = msg;
                else if (msg.StartsWith("ENEMIES"))  _enemies = msg;
                else if (msg.StartsWith("BULLETS"))  _bullets = msg;
                else if (msg.StartsWith("ITEMS"))    _items   = msg;
            }
        }

        private async Task TcpReceiveLoopAsync()
        {
            while (!Closed)
            {
                string? json = await ReceiveJsonAsync(-1);
                if (json == null) break;
                JObject p;
                try { p = JObject.Parse(json); } catch { continue; }
                int type = (int?)p["Type"] ?? 0;
                switch (type)
                {
                    case 12:
                        lock (Chats) Chats.Add((string?)p["Message"] ?? "");
                        if (Verbose) Console.WriteLine($"{Tag} 채팅 {p["Nickname"]}: {p["Message"]}");
                        break;
                    case 40:
                        Interlocked.Increment(ref RoundStartCount);
                        if (Verbose) Console.WriteLine($"{Tag} 게임 시작 (게임 {p["RoundNo"]} · 웨이브 {p["WaveCount"]}개 · 코어 {p["CoreMaxHp"]})");
                        break;
                    case 41:
                        LastRoundEnd = json;
                        Interlocked.Increment(ref RoundEndCount);
                        if (Verbose) Console.WriteLine($"{Tag} 게임 끝 : {p["Result"]} · 웨이브 {p["Wave"]}/{p["WaveCount"]} · {p["Reason"]}\n        순위 {p["Board"]}");
                        break;
                    case 50:
                        if (Verbose) Console.WriteLine($"{Tag} 웨이브 {p["Kind"]} {p["Wave"]}/{p["WaveCount"]} {p["Message"]}");
                        break;
                    case 51:
                        if (Verbose) Console.WriteLine($"{Tag} 이벤트 {p["Kind"]} : {p["Message"]}");
                        break;
                }
            }
        }

        // ═══════════════════════════════════════════
        // 읽기 도우미
        // ═══════════════════════════════════════════
        public int AckSeq
        {
            get
            {
                string[] parts = _state.Split('|');
                return parts.Length > 1 && int.TryParse(parts[1], out int a) ? a : 0;
            }
        }

        public List<PlayerView> Players()
        {
            var list = new List<PlayerView>();
            string[] parts = _state.Split('|');
            for (int i = 2; i < parts.Length; i++)
            {
                string[] c = parts[i].Split(',');
                if (c.Length < 8) continue;
                if (!int.TryParse(c[0], out int id)) continue;
                list.Add(new PlayerView
                {
                    Id = id, Nick = c[1],
                    X = Int(c[2]), Y = Int(c[3]), Hp = Int(c[4]),
                    Down = c[5] == "1", RevivePct = Int(c[6]), Score = Int(c[7]),
                    Item     = c.Length > 8  ? Int(c[8])  : -1,
                    Shield   = c.Length > 9  ? Int(c[9])  : 0,
                    MultiSec = c.Length > 10 ? Int(c[10]) : 0,
                });
            }
            return list;
        }

        public PlayerView? Me()
        {
            foreach (var p in Players())
                if (p.Id == PlayerId) return p;
            return null;
        }

        public PlayerView? Find(int id)
        {
            foreach (var p in Players())
                if (p.Id == id) return p;
            return null;
        }

        public List<EnemyView> Enemies()
        {
            var list = new List<EnemyView>();
            string[] parts = _enemies.Split('|');
            for (int i = 1; i < parts.Length; i++)
            {
                string[] c = parts[i].Split(',');
                if (c.Length < 5) continue;
                list.Add(new EnemyView { Id = Int(c[0]), X = Int(c[1]), Y = Int(c[2]), Kind = Int(c[3]), Hp = Int(c[4]) });
            }
            return list;
        }

        public List<ItemView> Items()
        {
            var list = new List<ItemView>();
            string[] parts = _items.Split('|');
            for (int i = 1; i < parts.Length; i++)
            {
                string[] c = parts[i].Split(',');
                if (c.Length < 4) continue;
                list.Add(new ItemView { Id = Int(c[0]), X = Int(c[1]), Y = Int(c[2]), Kind = Int(c[3]) });
            }
            return list;
        }

        /// <summary>지금 화면에 있는 내 총알 수와 번호들</summary>
        public List<int> MyBulletIds()
        {
            var list = new List<int>();
            string[] parts = _bullets.Split('|');
            for (int i = 1; i < parts.Length; i++)
            {
                string[] c = parts[i].Split(',');
                if (c.Length < 4) continue;
                if (Int(c[3]) == PlayerId) list.Add(Int(c[0]));
            }
            return list;
        }

        /// <summary>GAME|phase|wave|waveCount|coreHp|coreMax|enemiesLeft|remainSec</summary>
        public int[] Game()
        {
            string[] parts = _game.Split('|');
            var r = new int[7];
            for (int i = 1; i < parts.Length && i <= 7; i++) r[i - 1] = Int(parts[i]);
            return r;
        }

        public int Phase => Game()[0];

        private static int Int(string s) => int.TryParse(s, out int v) ? v : 0;

        public static bool IsCore(int x, int y) => x >= CORE_X0 && x <= CORE_X1 && y >= CORE_Y0 && y <= CORE_Y1;

        // ═══════════════════════════════════════════
        // TCP 길이 프리픽스
        // ═══════════════════════════════════════════
        private async Task SendJsonAsync(object packet)
        {
            string json = Newtonsoft.Json.JsonConvert.SerializeObject(packet);
            byte[] body = Encoding.UTF8.GetBytes(json);
            byte[] full = new byte[4 + body.Length];
            BitConverter.GetBytes(body.Length).CopyTo(full, 0);
            body.CopyTo(full, 4);

            await _tcpSend.WaitAsync();
            try
            {
                int sent = 0;
                while (sent < full.Length)
                    sent += await _tcp.SendAsync(new ArraySegment<byte>(full, sent, full.Length - sent), SocketFlags.None);
            }
            finally { _tcpSend.Release(); }
        }

        private async Task<string?> ReceiveJsonAsync(int timeoutMs)
        {
            byte[] header = new byte[4];
            if (!await ReadExactAsync(header, 4, timeoutMs)) return null;
            int len = BitConverter.ToInt32(header, 0);
            if (len <= 0 || len > 65536) return null;
            byte[] body = new byte[len];
            if (!await ReadExactAsync(body, len, timeoutMs)) return null;
            return Encoding.UTF8.GetString(body, 0, len);
        }

        private async Task<bool> ReadExactAsync(byte[] buf, int size, int timeoutMs)
        {
            int read = 0;
            while (read < size)
            {
                int n;
                try
                {
                    Task<int> recv = _tcp.ReceiveAsync(new ArraySegment<byte>(buf, read, size - read), SocketFlags.None);
                    if (timeoutMs > 0)
                    {
                        Task done = await Task.WhenAny(recv, Task.Delay(timeoutMs));
                        if (done != (Task)recv) return false;
                    }
                    n = await recv;
                }
                catch { return false; }
                if (n == 0) return false;
                read += n;
            }
            return true;
        }

        public void Close()
        {
            Closed = true;
            try { _tcp.Shutdown(SocketShutdown.Both); } catch { }
            try { _tcp.Close(); } catch { }
            try { _udp.Close(); } catch { }
        }
    }
}
