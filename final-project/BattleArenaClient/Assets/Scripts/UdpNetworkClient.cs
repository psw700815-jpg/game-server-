using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;

namespace BattleArena
{
    /// <summary>STATE 한 줄 — id,닉,x,y,hp,쓰러짐,부활%,점수,보유파워업,보호막,멀티샷초</summary>
    public class RemotePlayer
    {
        public int    PlayerId;
        public string Nickname;
        public int    X;
        public int    Y;
        public int    Hp;
        public bool   Downed;
        public int    RevivePct;
        public int    Score;
        public int    Item = -1;  // 들고 있는 파워업 (-1 없음 · 0 멀티샷 · 1 보호막 · 2 회복)
        public int    Shield;     // 남은 보호막 횟수
        public int    MultiSec;   // 멀티샷 남은 초
    }

    /// <summary>ITEMS 한 줄 — id,x,y,종류 (바닥에 떨어진 파워업)</summary>
    public class RemoteItem
    {
        public int Id;
        public int X;
        public int Y;
        public int Kind;     // 0 멀티샷 · 1 보호막 · 2 회복
    }

    /// <summary>ENEMIES 한 줄 — id,x,y,종류,hp</summary>
    public class RemoteEnemy
    {
        public int Id;
        public int X;
        public int Y;
        public int Kind;     // 0 슬라임 · 1 러너 · 2 브루트
        public int Hp;
    }

    /// <summary>BULLETS 한 줄 — id,x,y,쏜사람</summary>
    public class RemoteBullet
    {
        public int Id;
        public int X;
        public int Y;
        public int OwnerId;
    }

    /// <summary>GAME|단계|웨이브|총웨이브|코어HP|코어최대|남은적|남은초</summary>
    public class GameInfo
    {
        public int Phase;        // 0 대기 · 1 준비 · 2 전투 · 3 결과
        public int Wave;
        public int WaveCount;
        public int CoreHp;
        public int CoreMaxHp;
        public int EnemiesLeft;
        public int RemainSec;
    }

    /// <summary>
    /// UDP 담당 — 조작(MOVE · FIRE · USE)을 보내고 매 틱 상태를 받습니다
    ///
    ///   보내는 것   MOVE|id|seq|dx|dy     방향만 (좌표 X)
    ///               FIRE|id|seq|dx|dy     쏘는 방향만 (맞았는지는 서버가 판정)
    ///               USE|id|seq|mode|0     파워업 쓰기 (0 나에게 · 1 팀에게) — 들고 있는지는 서버가 확인
    ///
    ///   받는 것     STATE · GAME · ENEMIES · BULLETS · ITEMS  (초당 30번)
    ///               쌓인 것 중 "가장 최근 것" 만 씁니다.
    /// </summary>
    public class UdpNetworkClient
    {
        private Socket _socket;
        private IPEndPoint _serverEndPoint;
        private bool _isRunning;

        private int _playerId;
        private int _moveSeq;
        private int _fireSeq;
        private int _useSeq;

        // 받는 쓰레드 → 메인 쓰레드 (Unity 는 다른 쓰레드에서 GameObject 를 못 건드립니다)
        private readonly ConcurrentQueue<string> _stateQueue   = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> _gameQueue    = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> _enemyQueue   = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> _bulletQueue  = new ConcurrentQueue<string>();
        private readonly ConcurrentQueue<string> _itemQueue    = new ConcurrentQueue<string>();

        public bool IsRunning => _isRunning;

        // ═══════════════════════════════════════
        // 시작
        // ═══════════════════════════════════════
        public void Start(int playerId)
        {
            _playerId = playerId;
            try
            {
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                // 받으려면 Bind 가 필요합니다 (5주차 내용)
                _socket.Bind(new IPEndPoint(IPAddress.Any, 0));
                IgnoreServerDownError();

                _serverEndPoint = new IPEndPoint(IPAddress.Parse(GameConfig.ServerIp), GameConfig.UDP_PORT);
                _isRunning = true;
                _ = ReceiveLoopAsync();

                // 첫 UDP 로 내 주소를 서버에 등록합니다 (제자리 MOVE)
                //   서버는 처음 온 주소를 기억하고, 그 뒤로는 그 주소에서 온 패킷만 받습니다.
                SendDirection(0, 0);

                Debug.Log($"[UDP] 시작 (PlayerId {playerId})");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[UDP] 시작 실패 : {ex.Message}");
                _isRunning = false;
            }
        }

        private void IgnoreServerDownError()
        {
            if (_socket == null) return;
            try
            {
                const int SIO_UDP_CONNRESET = -1744830452;   // 0x9800000C
                _socket.IOControl((IOControlCode)SIO_UDP_CONNRESET, new byte[] { 0, 0, 0, 0 }, null);
            }
            catch
            {
                // Windows 외 플랫폼에는 없는 옵션입니다
            }
        }

        // ═══════════════════════════════════════
        // 보내기 — 좌표가 아니라 방향입니다
        // ═══════════════════════════════════════
        public int SendDirection(int dx, int dy)
        {
            if (!_isRunning || _socket == null) return 0;
            _moveSeq++;
            SendRawAsync($"MOVE|{_playerId}|{_moveSeq}|{dx}|{dy}");
            return _moveSeq;
        }

        /// <summary>
        /// 사격 — 방향만 보냅니다. 총알을 만들지, 무엇을 맞혔는지는 서버가 정합니다.
        /// FIRE 번호는 MOVE 와 따로 셉니다 (서버도 LastFireSeq 를 따로 검사).
        /// </summary>
        public void SendFire(int dx, int dy)
        {
            if (!_isRunning || _socket == null) return;
            if (dx == 0 && dy == 0) return;
            _fireSeq++;
            SendRawAsync($"FIRE|{_playerId}|{_fireSeq}|{dx}|{dy}");
        }

        /// <summary>파워업 쓰기 — team 이 false 면 나에게(SELF), true 면 팀에게(TEAM)</summary>
        public void SendUse(bool team)
        {
            if (!_isRunning || _socket == null) return;
            _useSeq++;
            SendRawAsync($"USE|{_playerId}|{_useSeq}|{(team ? 1 : 0)}|0");
        }

        private async void SendRawAsync(string msg)
        {
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(msg);
                await _socket.SendToAsync(new ArraySegment<byte>(data), SocketFlags.None, _serverEndPoint);
            }
            catch
            {
                // UDP 는 실패해도 넘어갑니다
            }
        }

        // ═══════════════════════════════════════
        // 수신
        // ═══════════════════════════════════════
        private async Task ReceiveLoopAsync()
        {
            byte[] buffer = new byte[8192];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);

            while (_isRunning)
            {
                try
                {
                    var result = await _socket.ReceiveFromAsync(new ArraySegment<byte>(buffer), SocketFlags.None, from);
                    string msg = Encoding.UTF8.GetString(buffer, 0, result.ReceivedBytes);

                    if      (msg.StartsWith("STATE"))   _stateQueue.Enqueue(msg);
                    else if (msg.StartsWith("GAME"))    _gameQueue.Enqueue(msg);
                    else if (msg.StartsWith("ENEMIES")) _enemyQueue.Enqueue(msg);
                    else if (msg.StartsWith("BULLETS")) _bulletQueue.Enqueue(msg);
                    else if (msg.StartsWith("ITEMS"))   _itemQueue.Enqueue(msg);
                }
                catch (SocketException se) when (se.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // 서버가 잠깐 꺼진 것일 뿐입니다. 여기서 break 하면 안 됩니다.
                    continue;
                }
                catch (Exception ex)
                {
                    if (_isRunning) Debug.LogWarning($"[UDP] 수신 중단 : {ex.Message}");
                    break;
                }
            }
        }

        // ═══════════════════════════════════════
        // 메인 쓰레드에서 호출 — 최신 것만 꺼내기
        // ═══════════════════════════════════════
        private static string Latest(ConcurrentQueue<string> q)
        {
            string latest = null;
            while (q.TryDequeue(out string msg)) latest = msg;
            return latest;
        }

        public bool TryGetLatestState(out List<RemotePlayer> players, out int ackSeq)
        {
            players = null;
            ackSeq  = 0;
            string latest = Latest(_stateQueue);
            if (latest == null) return false;

            // 머리글 바로 뒤가 AckSeq 입니다 (서버가 내 MOVE 를 몇 번까지 처리했나)
            string[] head = latest.Split('|');
            if (head.Length >= 2) int.TryParse(head[1], out ackSeq);

            players = new List<RemotePlayer>();
            foreach (string[] f in Rows(latest, 2))
            {
                if (f.Length < 8) continue;
                if (!int.TryParse(f[0], out int id)) continue;
                players.Add(new RemotePlayer
                {
                    PlayerId  = id,
                    Nickname  = f[1],
                    X         = Int(f[2]),
                    Y         = Int(f[3]),
                    Hp        = Int(f[4]),
                    Downed    = f[5] == "1",
                    RevivePct = Int(f[6]),
                    Score     = Int(f[7]),
                    Item      = f.Length > 8  ? Int(f[8])  : -1,
                    Shield    = f.Length > 9  ? Int(f[9])  : 0,
                    MultiSec  = f.Length > 10 ? Int(f[10]) : 0,
                });
            }
            return true;
        }

        public bool TryGetLatestGame(out GameInfo info)
        {
            info = null;
            string latest = Latest(_gameQueue);
            if (latest == null) return false;

            string[] p = latest.Split('|');
            if (p.Length < 8) return false;
            info = new GameInfo
            {
                Phase       = Int(p[1]),
                Wave        = Int(p[2]),
                WaveCount   = Int(p[3]),
                CoreHp      = Int(p[4]),
                CoreMaxHp   = Int(p[5]),
                EnemiesLeft = Int(p[6]),
                RemainSec   = Int(p[7]),
            };
            return true;
        }

        public bool TryGetLatestEnemies(out List<RemoteEnemy> enemies)
        {
            enemies = null;
            string latest = Latest(_enemyQueue);
            if (latest == null) return false;

            enemies = new List<RemoteEnemy>();
            foreach (string[] f in Rows(latest))
            {
                if (f.Length < 5) continue;
                if (!int.TryParse(f[0], out int id)) continue;
                enemies.Add(new RemoteEnemy { Id = id, X = Int(f[1]), Y = Int(f[2]), Kind = Int(f[3]), Hp = Int(f[4]) });
            }
            return true;
        }

        public bool TryGetLatestBullets(out List<RemoteBullet> bullets)
        {
            bullets = null;
            string latest = Latest(_bulletQueue);
            if (latest == null) return false;

            bullets = new List<RemoteBullet>();
            foreach (string[] f in Rows(latest))
            {
                if (f.Length < 4) continue;
                if (!int.TryParse(f[0], out int id)) continue;
                bullets.Add(new RemoteBullet { Id = id, X = Int(f[1]), Y = Int(f[2]), OwnerId = Int(f[3]) });
            }
            return true;
        }

        public bool TryGetLatestItems(out List<RemoteItem> items)
        {
            items = null;
            string latest = Latest(_itemQueue);
            if (latest == null) return false;

            items = new List<RemoteItem>();
            foreach (string[] f in Rows(latest))
            {
                if (f.Length < 4) continue;
                if (!int.TryParse(f[0], out int id)) continue;
                items.Add(new RemoteItem { Id = id, X = Int(f[1]), Y = Int(f[2]), Kind = Int(f[3]) });
            }
            return true;
        }

        private static int Int(string s) => int.TryParse(s, out int v) ? v : 0;

        /// <summary>
        /// 머리글|행|행|행 형태를 잘라서 돌려줍니다
        ///   STATE|152|1,홍길동,10,7,3,0,0,40|...   skip = 2  (AckSeq 가 하나 더 있음)
        ///   ENEMIES|7,3,9,0,2|...                  skip = 1
        /// </summary>
        private static IEnumerable<string[]> Rows(string packet, int skip = 1)
        {
            string[] parts = packet.Split('|');
            for (int i = skip; i < parts.Length; i++)
            {
                if (parts[i].Length == 0) continue;
                yield return parts[i].Split(',');
            }
        }

        // ═══════════════════════════════════════
        // 종료
        // ═══════════════════════════════════════
        public void Stop()
        {
            _isRunning = false;
            try { _socket?.Close(); } catch { }
            _socket = null;
            Debug.Log("[UDP] 종료");
        }
    }
}
