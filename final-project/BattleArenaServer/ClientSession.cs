using System;
using System.Net.Sockets;
using System.Threading.Tasks;
using Newtonsoft.Json;

namespace BattleArenaServer
{
    /// <summary>
    /// 클라이언트 한 명과의 연결 (TCP) + 그 플레이어의 게임 상태
    ///
    /// 접속할 때마다 하나씩 만들어집니다.
    /// 수신 루프(RunAsync)는 이 사람 전용이라, 여기서 DB 를 await 해도 게임 루프는 멈추지 않습니다.
    /// </summary>
    public class ClientSession
    {
        public int    PlayerId { get; private set; }
        public string Nickname { get; private set; } = "Unknown";

        /// <summary>로그인을 마쳤나 — 안 마친 접속 번호로 온 UDP 는 받지 않습니다</summary>
        public bool LoggedIn { get; private set; }

        // ── 위치 · 입력 (5~6주차) ──
        public int X { get; set; }
        public int Y { get; set; }

        /// <summary>이 플레이어의 UDP 주소 — 첫 MOVE/FIRE 가 오면 등록, 그 뒤로는 다른 주소를 거부</summary>
        public System.Net.EndPoint? UdpEndPoint { get; set; }

        /// <summary>받아 본 가장 큰 MOVE 번호 — 중복 · 역순 패킷 거르기</summary>
        public int LastSeq { get; set; }

        /// <summary>걸음에 실제로 쓴 MOVE 번호 — STATE 로 돌려주는 영수증 (클라 예측 보정용)</summary>
        public int AckSeq { get; set; }

        /// <summary>다음 걸음이 가능한 틱 — 속도핵 방어</summary>
        public long NextStepTick { get; set; }

        // ── 기말 : 사격 ──

        /// <summary>받아 본 가장 큰 FIRE 번호 (MOVE 와 따로 셉니다)</summary>
        public int LastFireSeq { get; set; }

        /// <summary>다음 사격이 가능한 틱 — 연사핵 방어</summary>
        public long NextFireTick { get; set; }

        /// <summary>바라보는 방향 (마지막으로 움직인 방향)</summary>
        public int FacingDx { get; set; } = 1;
        public int FacingDy { get; set; }

        // ── 기말 : 체력 · 쓰러짐 · 부활 ──

        public int  Hp     { get; set; }
        public bool Downed { get; set; }

        /// <summary>동료가 옆에 서 있던 틱 수 (REVIVE_TICKS 가 되면 부활)</summary>
        public int ReviveTicks { get; set; }

        /// <summary>이 틱까지는 맞아도 안 다침 (연속 피격 방지)</summary>
        public long InvulnUntilTick { get; set; }

        /// <summary>이번 게임 참가자인가 (게임 중간에 들어오면 다음 위치 배정 때 true)</summary>
        public bool InGame { get; set; }

        // ── 기말 : 파워업 (서버만 바꿉니다) ──

        /// <summary>들고 있는 파워업 (ItemKind, 없으면 -1) — 한 개만 들 수 있음</summary>
        public int  HeldItem       { get; set; } = -1;

        /// <summary>남은 보호막 횟수 (적과 부딪혀도 체력 대신 이게 깎임)</summary>
        public int  Shield         { get; set; }

        /// <summary>이 틱까지 3방향 발사</summary>
        public long MultiUntilTick { get; set; }

        /// <summary>받아 본 가장 큰 USE 번호</summary>
        public int  LastUseSeq     { get; set; }

        // ── 기말 : 이번 게임 기록 (서버만 바꿉니다) ──
        public int Score   { get; set; }
        public int Kills   { get; set; }
        public int Revives { get; set; }
        public int Downs   { get; set; }

        // ── DB (8주차) ──

        /// <summary>DB 의 players.id — 0 이면 DB 없이 들어온 손님 (결과 저장 안 함)</summary>
        public int DbPlayerId { get; set; }

        public int BestScore { get; set; }
        public int BestWave  { get; set; }

        /// <summary>닉네임 최대 길이 — players.nickname VARCHAR(20) 과 같아야 합니다</summary>
        public const int MAX_NICKNAME = 20;

        /// <summary>채팅은 0.3초에 한 번까지 (도배 막기)</summary>
        private const int CHAT_INTERVAL_MS = 300;
        private long _lastChatMs = -CHAT_INTERVAL_MS;

        private readonly Socket _socket;
        private volatile bool _isConnected = true;

        public ClientSession(Socket socket, int playerId)
        {
            _socket  = socket;
            PlayerId = playerId;
        }

        // ═══════════════════════════════════════
        // 수신 루프
        // ═══════════════════════════════════════
        public async Task RunAsync()
        {
            Console.WriteLine($"[접속] ID:{PlayerId}  {_socket.RemoteEndPoint}");

            try
            {
                while (_isConnected)
                {
                    string? json = await PacketHelper.ReceiveAsync(_socket);
                    if (json == null) break;

                    await HandlePacketAsync(json);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[에러] ID:{PlayerId}  {ex.Message}");
            }
            finally
            {
                Disconnect();
            }
        }

        private async Task HandlePacketAsync(string json)
        {
            int type;
            try
            {
                dynamic? packet = JsonConvert.DeserializeObject(json);
                if (packet == null) return;
                type = (int)packet.Type;
            }
            catch (Exception)
            {
                Console.WriteLine($"[경고] ID:{PlayerId} JSON 이 아닌 패킷 — 무시");
                return;
            }

            switch (type)
            {
                case PacketType.LOGIN:
                    Console.WriteLine($"[수신] ID:{PlayerId}  {json}");
                    await HandleLoginAsync(json);
                    break;

                case PacketType.CHAT:
                    HandleChat(json);
                    break;

                default:
                    Console.WriteLine($"[경고] 모르는 패킷 타입: {type}");
                    break;
            }
        }

        /// <summary>
        /// 닉네임 정리
        ///
        ///   ',' 와 '|' 는 UDP 메시지의 칸 구분자입니다.
        ///   닉네임에 들어 있으면 STATE 를 받는 모든 클라이언트의 파싱이 깨집니다.
        ///   '<' '>' 는 Unity 글자 꾸밈 태그(<size=150> 등)라 빼 둡니다 (남의 화면을 덮지 못하게).
        /// </summary>
        public static string CleanNickname(string? raw, int playerId)
        {
            string nick = StripTags((raw ?? "").Trim()).Replace(",", "_").Replace("|", "_");
            if (nick.Length == 0)           nick = $"Player{playerId}";
            if (nick.Length > MAX_NICKNAME) nick = nick.Substring(0, MAX_NICKNAME);
            return nick;
        }

        /// <summary>Unity 리치 텍스트 태그(<color=red> 등)를 통째로 지우고, 남은 '<' '>' 도 지웁니다 (닉네임 · 채팅)</summary>
        private static string StripTags(string text)
            => System.Text.RegularExpressions.Regex.Replace(text, "<[^<>]*>", "").Replace("<", "").Replace(">", "");

        /// <summary>
        /// 로그인 — DB 에서 찾거나 만들고, 순위(Redis) · 지난 게임(MongoDB)을 붙여 인사합니다
        /// </summary>
        private async Task HandleLoginAsync(string json)
        {
            if (LoggedIn) return;      // 로그인은 한 번만

            LoginPacket? login;
            try { login = JsonConvert.DeserializeObject<LoginPacket>(json); }
            catch (Exception) { return; }
            if (login == null) return;

            // 자리가 다 찼으면 거부 (코어 옆 시작 자리만큼)
            if (GameServer.Instance.GetSessions().FindAll(p => p.LoggedIn).Count >= GameLoop.MAX_PLAYERS)
            {
                Console.WriteLine($"[로그인] 거부 — 자리가 다 찼습니다 ({GameLoop.MAX_PLAYERS}명)");
                await SendAsync(new NoticePacket
                {
                    Type    = PacketType.PLAYER_OUT,
                    Message = $"자리가 다 찼습니다 (최대 {GameLoop.MAX_PLAYERS}명). 다음에 다시 접속해 주세요."
                });
                Disconnect();
                return;
            }

            string nick = CleanNickname(login.Nickname, PlayerId);

            Nickname = nick;
            string greeting;

            if (Db.IsAvailable)
            {
                try
                {
                    PlayerRecord player = await PlayerRepository.LoginAsync(nick);

                    // 같은 계정이 이미 접속해 있으면 거부 (한 게임에 같은 사람이 두 줄이면 저장이 깨짐)
                    //   R 재접속은 "예전 접속 끊기" 와 "새 로그인" 이 거의 동시에 옵니다.
                    //   예전 접속이 계정을 내려놓을 때까지 최대 1초 기다려 보고, 그래도 쥐고 있으면 거부합니다.
                    bool claimed = GameServer.Instance.TryClaimAccount(player.Id, PlayerId);
                    for (int i = 0; !claimed && i < 10 && _isConnected; i++)
                    {
                        await Task.Delay(100);
                        claimed = GameServer.Instance.TryClaimAccount(player.Id, PlayerId);
                    }
                    if (claimed && !_isConnected)
                    {
                        GameServer.Instance.ReleaseAccount(player.Id, PlayerId);   // 기다리는 새 이쪽이 끊겼으면 바로 돌려놓기
                        return;
                    }
                    if (!claimed)
                    {
                        Console.WriteLine($"[로그인] 거부 — {player.Nickname} 은(는) 이미 접속 중");
                        await SendAsync(new NoticePacket
                        {
                            Type    = PacketType.PLAYER_OUT,
                            Message = $"{player.Nickname} 계정은 이미 접속 중입니다."
                        });
                        Disconnect();
                        return;
                    }

                    DbPlayerId = player.Id;
                    Nickname   = player.Nickname;
                    BestScore  = player.BestScore;
                    BestWave   = player.BestWave;

                    greeting = player.GamesPlayed == 0
                        ? $"{Nickname}님, 처음 오셨네요! 코어를 지켜 주세요."
                        : $"{Nickname}님, 다시 오셨네요! 최고 {player.BestScore}점 · 최고 웨이브 {player.BestWave} · {player.GamesPlayed}판 {player.Wins}승";

                    greeting += await RankTextAsync(Nickname);        // Redis
                    greeting += await LastMatchTextAsync(Nickname);   // MongoDB
                }
                catch (Exception ex)
                {
                    // DB 가 죽어 있어도 게임은 됩니다. 저장만 안 됩니다.
                    Console.WriteLine($"[DB] 로그인 실패 — 손님으로 입장 : {ex.Message}");
                    DbPlayerId = 0;
                    greeting   = $"{Nickname}님, 환영합니다. (DB 연결 실패 — 이번 게임은 저장되지 않습니다)";
                }
            }
            else
            {
                greeting = $"{Nickname}님, 환영합니다. (DB 없이 실행 중 — 저장되지 않습니다)";
            }

            Console.WriteLine($"[로그인] {Nickname} (접속번호 {PlayerId} · DB id {DbPlayerId})");
            LoggedIn = true;

            await SendAsync(new WelcomePacket
            {
                PlayerId  = PlayerId,
                Message   = greeting,
                Nickname  = Nickname,
                BestScore = BestScore,
                BestWave  = BestWave,
            });

            // 게임이 진행 중이면 지금 상황을 알려 줍니다
            await GameServer.Instance.Loop.SendRoundInfoAsync(this);

            GameServer.Instance.Broadcast(new NoticePacket
            {
                Type    = PacketType.PLAYER_IN,
                Message = $"{Nickname}님이 입장했습니다."
            }, exceptPlayerId: PlayerId);
        }

        /// <summary>
        /// 채팅 — 로그인한 사람만 · 0.3초에 한 번 · 꾸밈 태그를 지우고 · 길이를 잘라 전원에게
        /// </summary>
        private void HandleChat(string json)
        {
            if (!LoggedIn) return;                                       // 로그인 전에는 말할 수 없음

            long now = Environment.TickCount64;
            if (now - _lastChatMs < CHAT_INTERVAL_MS) return;            // 도배 막기
            _lastChatMs = now;

            ChatPacket? chat;
            try { chat = JsonConvert.DeserializeObject<ChatPacket>(json); }
            catch (Exception) { return; }
            if (chat == null || string.IsNullOrWhiteSpace(chat.Message)) return;

            string msg = StripTags(chat.Message).Trim();
            if (msg.Length == 0) return;
            if (msg.Length > 100) msg = msg.Substring(0, 100);

            GameServer.Instance.Broadcast(new ChatEchoPacket { Nickname = Nickname, Message = msg });
        }

        /// <summary>[Redis] " · 전체 2위" — 없거나 실패하면 빈 문자열 (순위 때문에 로그인이 실패하면 안 됨)</summary>
        private static async Task<string> RankTextAsync(string nickname)
        {
            if (!RedisCache.IsAvailable) return "";

            try
            {
                int? rank = await RankingCache.RankOfAsync(nickname);
                return rank == null ? "" : $" · 전체 {rank}위";
            }
            catch (Exception)
            {
                return "";
            }
        }

        /// <summary>[MongoDB] " · 지난 게임 승리 · 웨이브 5 (230점 · 처치 14)"</summary>
        private static async Task<string> LastMatchTextAsync(string nickname)
        {
            if (!MongoStore.IsAvailable) return "";

            try
            {
                var recent = await MatchLogRepository.RecentByNicknameAsync(nickname, 1);
                if (recent.Count == 0) return "";

                LogPlayer? me = recent[0].Players.Find(p => p.Nickname == nickname);
                if (me == null) return "";

                string result = recent[0].Result == "WIN" ? "승리" : "패배";
                return $" · 지난 게임 {result} · 웨이브 {recent[0].WaveReached} ({me.Score}점 · 처치 {me.Kills})";
            }
            catch (Exception)
            {
                return "";
            }
        }

        // ═══════════════════════════════════════
        // 전송 · 종료
        // ═══════════════════════════════════════
        /// <summary>
        /// 한 소켓에 여러 쓰레드가 동시에 보내지 않게 막는 자물쇠
        ///
        ///   게임 루프(처치 알림) · 저장 큐(랭킹 알림) · 로그인 처리가 같은 사람에게 동시에 보낼 수 있습니다.
        ///   보내기가 겹치면 [길이][본문] 이 섞여서 받는 쪽 패킷 경계가 깨집니다.
        /// </summary>
        private readonly System.Threading.SemaphoreSlim _sendLock = new System.Threading.SemaphoreSlim(1, 1);

        public async Task SendAsync(object packet)
        {
            if (!_isConnected) return;

            await _sendLock.WaitAsync();
            try
            {
                await PacketHelper.SendAsync(_socket, packet);
            }
            catch
            {
                Disconnect();
            }
            finally
            {
                _sendLock.Release();
            }
        }

        public void Disconnect()
        {
            if (!_isConnected) return;
            _isConnected = false;

            Console.WriteLine($"[퇴장] {Nickname} (ID:{PlayerId})");

            try
            {
                _socket.Shutdown(SocketShutdown.Both);
                _socket.Close();
            }
            catch { }

            GameServer.Instance.RemoveSession(PlayerId);
            if (DbPlayerId != 0)
                GameServer.Instance.ReleaseAccount(DbPlayerId, PlayerId);

            // 로그인까지 마친 사람만 "나갔습니다" (같은 계정 · 자리 없음으로 거부된 접속은 알리지 않음)
            if (LoggedIn)
            {
                GameServer.Instance.Broadcast(new NoticePacket
                {
                    Type    = PacketType.PLAYER_OUT,
                    Message = $"{Nickname}님이 나갔습니다."
                });
            }
        }
    }
}
