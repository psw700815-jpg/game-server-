using System;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Tasks;

namespace BattleArenaServer
{
    /// <summary>입력 종류</summary>
    public enum InputKind
    {
        Move = 0,   // MOVE|id|seq|dx|dy
        Fire = 1,   // FIRE|id|seq|dx|dy   (dx, dy = 조준 방향)
        Use  = 2,   // USE|id|seq|mode|0   (mode 0 = SELF 나에게 · 1 = TEAM 팀에게)
    }

    /// <summary>
    /// UDP 로 받은 입력 하나
    ///
    /// 받은 그대로 큐에 넣고, 판정은 GameLoop 가 틱 안에서 합니다.
    /// 여기서는 "모양이 맞는지" 만 봅니다. 믿어도 되는지는 GameLoop 가 봅니다.
    /// </summary>
    public struct InputCommand
    {
        public InputKind Kind;
        public int       PlayerId;
        public int       Seq;
        public int       Dx;
        public int       Dy;
        public EndPoint  From;      // 실제로 패킷이 날아온 주소
    }

    /// <summary>
    /// UDP 입출력 담당 (포트 7778)
    ///
    ///   받기   MOVE · FIRE · USE 를 파싱해서 Inputs 큐에 넣기만 합니다
    ///   보내기 GameLoop 가 만든 STATE · GAME · ENEMIES · BULLETS · ITEMS 를 보냅니다
    ///
    /// 받는 쪽(UdpServer)과 판정하는 쪽(GameLoop)을 떼어 놓은 구조는 6주차 그대로입니다.
    /// </summary>
    public class UdpServer
    {
        public const int UDP_PORT = 7778;

        private Socket _socket = null!;

        public readonly ConcurrentQueue<InputCommand> Inputs = new ConcurrentQueue<InputCommand>();

        /// <summary>모양이 틀려서 큐에도 못 들어간 패킷 수</summary>
        public long Malformed;

        public Task StartAsync()
        {
            _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
            _socket.Bind(new IPEndPoint(IPAddress.Any, UDP_PORT));

            // Windows : 상대가 꺼져 있을 때 오는 ICMP 때문에 수신이 멈추는 것 막기
            try
            {
                _socket.IOControl((IOControlCode)(-1744830452), new byte[] { 0, 0, 0, 0 }, null);
            }
            catch { }

            Console.WriteLine($"[UDP] 포트 {UDP_PORT}번에서 조작(MOVE · FIRE · USE)을 기다립니다");

            _ = ReceiveLoopAsync();
            return Task.CompletedTask;
        }

        private async Task ReceiveLoopAsync()
        {
            byte[] buffer = new byte[1024];
            EndPoint from = new IPEndPoint(IPAddress.Any, 0);

            while (true)
            {
                try
                {
                    var r = await _socket.ReceiveFromAsync(new ArraySegment<byte>(buffer), SocketFlags.None, from);
                    string msg = Encoding.UTF8.GetString(buffer, 0, r.ReceivedBytes);
                    Enqueue(msg, r.RemoteEndPoint);
                }
                catch (SocketException se) when (se.SocketErrorCode == SocketError.ConnectionReset)
                {
                    // 클라이언트 하나가 꺼진 것뿐 — 계속 받습니다
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"[UDP 수신 에러] {ex.Message}");
                    await Task.Delay(100);
                }
            }
        }

        /// <summary>MOVE|id|seq|dx|dy · FIRE|id|seq|dx|dy · USE|id|seq|mode|0</summary>
        private void Enqueue(string msg, EndPoint from)
        {
            string[] parts = msg.Split('|');
            if (parts.Length != 5) { Malformed++; return; }

            InputKind kind;
            if      (parts[0] == UdpPacket.MOVE) kind = InputKind.Move;
            else if (parts[0] == UdpPacket.FIRE) kind = InputKind.Fire;
            else if (parts[0] == UdpPacket.USE)  kind = InputKind.Use;
            else { Malformed++; return; }

            if (!int.TryParse(parts[1], out int playerId) ||
                !int.TryParse(parts[2], out int seq)      ||
                !int.TryParse(parts[3], out int dx)       ||
                !int.TryParse(parts[4], out int dy))
            {
                Malformed++;
                return;
            }

            Inputs.Enqueue(new InputCommand
            {
                Kind     = kind,
                PlayerId = playerId,
                Seq      = seq,
                Dx       = dx,
                Dy       = dy,
                From     = from,
            });
        }

        public async Task SendToAsync(EndPoint to, string msg)
        {
            try
            {
                byte[] data = Encoding.UTF8.GetBytes(msg);
                await _socket.SendToAsync(new ArraySegment<byte>(data), SocketFlags.None, to);
            }
            catch
            {
                // UDP 는 실패해도 넘어갑니다. 다음 틱에 최신 상태가 또 갑니다.
            }
        }
    }
}
