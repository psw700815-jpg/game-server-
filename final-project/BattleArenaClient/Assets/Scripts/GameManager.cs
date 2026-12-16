using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace BattleArena
{
    /// <summary>
    /// ═══════════════════════════════════════════════
    ///  배틀아레나 — 코어 디펜스 (협동)  ·  기말 프로젝트 클라이언트
    ///
    ///  2~4명이 맵 가운데 코어를 웨이브 5개 동안 지킵니다.
    ///
    ///    WASD          이동 (방향만 보냄 · 예측 + 보정)
    ///    방향키        그 방향으로 사격 (누르고 있으면 연사)
    ///    스페이스      바라보는 방향으로 사격
    ///    마우스 왼쪽   커서 쪽으로 사격 (8방향)
    ///    1 · 2 · 3     빠른 채팅 (도와줘 · 코어 지켜 · 고마워)
    ///    쓰러진 동료 옆에 3초 서 있으면 부활
    ///
    ///  ★ 클라이언트는 "보여 주기" 만 합니다
    ///     적 위치 · 총알 · 맞았는지 · HP · 부활 · 점수 · 승패 — 전부 서버가 정합니다.
    ///     클라가 보내는 것은 MOVE(방향) · FIRE(방향) · USE(파워업 나에게/팀에게) · CHAT 뿐입니다.
    /// ═══════════════════════════════════════════════
    /// </summary>
    public class GameManager : MonoBehaviour
    {
        // ─────────────────────────────────────────
        // 캐릭터 하나의 화면 표시 (몸 · 이름 · HP 점 3개)
        // ─────────────────────────────────────────
        private class Avatar
        {
            public GameObject   Body;
            public SpriteRenderer Sprite;
            public TextMesh     Label;
            public GameObject[] Pips;
            public GameObject   Ring;          // 보호막이 있으면 보이는 하늘색 고리
            public Color        Color;
            public Vector3      Target;
            public string       Nickname;
        }

        /// <summary>적 · 총알의 화면 표시</summary>
        private class Actor
        {
            public GameObject Body;
            public TextMesh   HpLabel;     // 브루트만 (HP 가 많아서)
            public Vector3    Target;
            public int        Kind;
        }

        // ── 내 캐릭터 ──
        private PlayerState _localPlayer;
        private Avatar      _me;
        private GameObject  _aimDot;
        private bool        _meVisible;

        // ── 게임 진행 (서버가 매 틱 GAME 으로 알려줌) ──
        private GameInfo _game = new GameInfo { CoreHp = 30, CoreMaxHp = 30, WaveCount = 5 };
        private int      _lastPhase = -1;
        private int      _lastCoreHp = -1;
        private int      _roundNo;
        private float    _nextRoundIn;

        private float _moveTimer;
        private float _fireTimer;

        // ── 맵 ──
        private Transform      _boardRoot;
        private GameObject     _coreObject;
        private SpriteRenderer _coreRenderer;
        private TextMesh       _coreLabel;
        private float          _coreFlash;

        // ── 남들 · 적 · 총알 ──
        private readonly Dictionary<int, Avatar> _remotes = new Dictionary<int, Avatar>();
        private readonly Dictionary<int, Actor>  _enemies = new Dictionary<int, Actor>();
        private readonly Dictionary<int, Actor>  _bullets = new Dictionary<int, Actor>();
        private readonly Dictionary<int, Actor>  _items   = new Dictionary<int, Actor>();
        private List<RemotePlayer> _team = new List<RemotePlayer>();

        // ── 내 파워업 (서버 STATE 가 알려준 값 — 클라는 보여 주기만) ──
        private int _myItem = -1;
        private int _myShield;
        private int _myMultiSec;

        // ── UI ──
        private Text  _scoreText;
        private Text  _hpText;
        private Text  _itemText;
        private Text  _waveText;
        private Text  _statusText;
        private Text  _predictText;
        private Text  _teamText;
        private Text  _bannerText;
        private float _bannerTimer;
        private Text  _coreBarText;
        private RectTransform _coreBarFill;
        private Image _coreBarFillImage;
        private Text  _chatLogText;
        private readonly List<string> _chatLines = new List<string>();
        private GameObject _resultPanel;
        private Text  _resultText;
        private Text  _resultHint;

        private const float CORE_BAR_WIDTH = 420f;

        // ── 네트워크 ──
        private NetworkClient    _network;
        private UdpNetworkClient _udp;
        private string _nickname   = "Player";
        private int    _myPlayerId = 0;
        private bool   _wasConnected;

        // ═══════════════════════════════════════
        // 클라이언트 예측 (6주차 그대로)
        //
        //   키를 누름 → 화면을 먼저 움직임 (예측) → 서버로 보냄
        //            → STATE 가 오면 맞춰봄 (보정)
        //
        //   예측은 "서버도 같은 결과를 낼 것이다" 라는 가정입니다.
        //   그래서 StepGrid 는 서버 GameLoop.StepGrid 와 같은 규칙이어야 합니다.
        //   (맵 밖 X · 코어 칸 X)
        // ═══════════════════════════════════════
        private struct PendingInput
        {
            public int Seq;
            public int Dx;
            public int Dy;
        }

        private readonly List<PendingInput> _pendingInputs = new List<PendingInput>();
        private bool _predictOn = true;
        private int  _corrections;
        private int  _lastAck;

        // ═══════════════════════════════════════
        // 시작
        // ═══════════════════════════════════════
        private void Start()
        {
            SetupCamera();
            BuildBoard();
            BuildUI();
            CreateLocalPlayer();
            ShowPanel("서버에 접속하는 중...", "");
            ConnectToServer();
        }

        private async void ConnectToServer()
        {
            // ★ 재접속이면 이전 연결을 먼저 정리합니다
            //   안 하면 서버에 옛 TCP 세션이 유령으로 남습니다.
            _network?.Disconnect();
            _udp?.Stop();
            _udp        = null;
            _myPlayerId = 0;
            _wasConnected = false;
            ClearWorld();

            _nickname = ChooseNickname();
            SetStatus("● 서버 접속 중...", new Color(0.98f, 0.80f, 0.40f));

            _network = new NetworkClient();
            bool ok = await _network.ConnectAsync(_nickname);

            if (ok)
            {
                _wasConnected = true;
                SetStatus("● 서버 연결됨 · " + _nickname, new Color(0.18f, 0.75f, 0.44f));
            }
            else
            {
                SetStatus("● 서버 미연결 (서버를 켜주세요)", new Color(0.98f, 0.45f, 0.45f));
                ShowPanel("서버에 접속하지 못했습니다", "BattleArenaServer 를 실행한 뒤 R 키를 눌러주세요");
                AddChat("서버에 접속하지 못했습니다.");
            }
        }

        /// <summary>
        /// 닉네임 — 실행 인자 -nick 이름 이 있으면 그것, 없으면 Player123
        ///   빌드한 exe 두 개를 띄울 때 : BattleArena.exe -nick 철수
        /// </summary>
        private static string ChooseNickname()
        {
            string[] args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++)
                if (args[i] == "-nick" && !string.IsNullOrWhiteSpace(args[i + 1]))
                    return args[i + 1];

#if UNITY_EDITOR
            string saved = PlayerPrefs.GetString("BattleArena.Nickname", "");
            if (string.IsNullOrEmpty(saved))
            {
                saved = "Player" + UnityEngine.Random.Range(100, 999);
                PlayerPrefs.SetString("BattleArena.Nickname", saved);
                PlayerPrefs.Save();
            }
            return saved;
#else
            return "Player" + UnityEngine.Random.Range(100, 999);
#endif
        }

        // ═══════════════════════════════════════
        // 매 프레임
        // ═══════════════════════════════════════
        private void Update()
        {
            ProcessServerMessages();   // TCP : 환영 · 채팅 · 게임 시작/끝 · 웨이브 · 사건
            ProcessGameInfo();         // UDP : 단계 · 웨이브 · 코어 HP
            ProcessPlayers();          // UDP : 전원 위치 · HP · 쓰러짐 (내 것은 보정)
            ProcessEnemies();          // UDP : 적
            ProcessBullets();          // UDP : 총알
            ProcessItems();            // UDP : 바닥의 파워업
            Animate();                 // 부드럽게 이동 · 깜빡임
            CheckConnection();

            if (Input.GetKeyDown(KeyCode.Escape))
            {
#if UNITY_EDITOR
                UnityEditor.EditorApplication.isPlaying = false;
#else
                Application.Quit();
#endif
                return;
            }

            // P : 예측 끄기 / 켜기 — 끄면 서버 답을 기다려서 조작이 무거워집니다
            if (Input.GetKeyDown(KeyCode.P))
            {
                _predictOn = !_predictOn;
                _corrections = 0;
                AddChat(_predictOn ? "예측 ON — 키를 누르면 바로 움직입니다"
                                   : "예측 OFF — 서버 답이 와야 움직입니다");
            }
            UpdatePredictText();

            if (Input.GetKeyDown(KeyCode.R))
            {
                ConnectToServer();
                return;
            }

            // 결과 화면의 "다음 게임까지 N초"
            if (_nextRoundIn > 0f && _resultPanel.activeSelf)
            {
                _nextRoundIn -= Time.deltaTime;
                _resultHint.text = $"다음 게임까지 {Mathf.CeilToInt(Mathf.Max(0f, _nextRoundIn))}초";
            }

            HandleQuickChat();
            HandleMove();
            HandleFire();
            HandleItemUse();

            // 이번 프레임에 내 캐릭터가 한 칸 움직였으면(예측) 이름 · HP 점 · 보호막 고리 · 조준점도 바로 따라가게
            PlaceMe();
        }

        // ═══════════════════════════════════════
        // TCP 메시지
        // ═══════════════════════════════════════
        private void ProcessServerMessages()
        {
            if (_network == null) return;

            while (_network.TryGetMessage(out string json))
            {
                int type = JsonUtilityWrapper.GetInt(json, "Type");

                switch (type)
                {
                    case 11:  // 환영 — 서버가 정한 내 번호로 UDP 시작
                    {
                        AddChat(JsonUtilityWrapper.GetString(json, "Message"));

                        string serverNick = JsonUtilityWrapper.GetString(json, "Nickname");
                        if (!string.IsNullOrEmpty(serverNick)) _nickname = serverNick;
                        SetStatus("● 서버 연결됨 · " + _nickname, new Color(0.18f, 0.75f, 0.44f));

                        _myPlayerId = JsonUtilityWrapper.GetInt(json, "PlayerId");
                        if (_myPlayerId > 0)
                        {
                            // ★ 재접속 대비 : 이전 UDP 를 반드시 닫습니다 (옛 포트로 STATE 가 가는 문제)
                            _udp?.Stop();
                            _udp = new UdpNetworkClient();
                            _udp.Start(_myPlayerId);

                            // 새 연결이면 번호가 1부터 다시 시작 → 예전 입력 기록은 버립니다
                            _pendingInputs.Clear();
                            _corrections = 0;
                            _lastAck     = 0;
                            _localPlayer.PlayerId = _myPlayerId;
                            _localPlayer.Nickname = _nickname;
                            _me.Nickname = _nickname;
                            ShowPanel("게임 준비 중...", "곧 게임이 시작됩니다");
                        }
                        break;
                    }

                    case 20:  // 입장
                    case 21:  // 퇴장
                        AddChat(JsonUtilityWrapper.GetString(json, "Message"));
                        break;

                    case 12:  // 채팅 · 서버 알림 ("랭킹 : 전체 3위 ...")
                    {
                        string nick = JsonUtilityWrapper.GetString(json, "Nickname");
                        string msg  = JsonUtilityWrapper.GetString(json, "Message");
                        AddChat(string.IsNullOrEmpty(nick) ? msg : $"{nick} : {msg}");
                        break;
                    }

                    case 31:  // 점수판 — 점수는 STATE 에도 있어서 여기서는 따로 할 일 없음
                        break;

                    case 40:  // 게임 시작 (중간에 들어와도 옵니다)
                    {
                        _roundNo = JsonUtilityWrapper.GetInt(json, "RoundNo");
                        int waves = JsonUtilityWrapper.GetInt(json, "WaveCount");
                        int coreMax = JsonUtilityWrapper.GetInt(json, "CoreMaxHp");
                        if (waves > 0)   _game.WaveCount = waves;
                        if (coreMax > 0) _game.CoreMaxHp = coreMax;
                        _nextRoundIn = 0f;
                        HidePanel();
                        AddChat($"── {_roundNo}번째 게임 시작! 웨이브 {_game.WaveCount}개 동안 코어를 지키세요 ──");
                        ShowBanner("코어를 지켜라!", new Color(0.55f, 0.85f, 0.98f));
                        break;
                    }

                    case 41:  // 게임 끝 — 승패 · 순위는 서버가 정합니다
                    {
                        _nextRoundIn = JsonUtilityWrapper.GetInt(json, "NextInSec");
                        ShowResult(json);
                        break;
                    }

                    case 50:  // 웨이브 준비 · 시작 · 클리어
                    {
                        string kind = JsonUtilityWrapper.GetString(json, "Kind");
                        string msg  = JsonUtilityWrapper.GetString(json, "Message");
                        AddChat(msg);
                        if (kind == "start")      ShowBanner($"웨이브 {JsonUtilityWrapper.GetInt(json, "Wave")} 시작!", new Color(0.98f, 0.62f, 0.40f));
                        else if (kind == "clear") ShowBanner($"웨이브 {JsonUtilityWrapper.GetInt(json, "Wave")} 클리어!", new Color(0.55f, 0.95f, 0.55f));
                        break;
                    }

                    case 51:  // 사건 — 처치 · 쓰러짐 · 부활 · 코어 피격
                        HandleEvent(json);
                        break;
                }
            }
        }

        private void HandleEvent(string json)
        {
            string kind = JsonUtilityWrapper.GetString(json, "Kind");
            string msg  = JsonUtilityWrapper.GetString(json, "Message");
            int    who  = JsonUtilityWrapper.GetInt(json, "PlayerId");

            switch (kind)
            {
                case "kill":
                    if (who == _myPlayerId) AddChat(msg);      // 남의 처치까지 다 띄우면 채팅이 넘칩니다
                    break;
                case "down":
                    AddChat(msg);
                    if (who == _myPlayerId)
                        ShowBanner("쓰러졌습니다! 동료가 옆에 3초 서 있으면 부활", new Color(0.98f, 0.45f, 0.45f));
                    else
                        ShowBanner($"{JsonUtilityWrapper.GetString(json, "Nickname")} 쓰러짐! 옆으로 가서 살려 주세요", new Color(0.98f, 0.70f, 0.40f));
                    break;
                case "revive":
                    AddChat(msg);
                    if (who == _myPlayerId) ShowBanner("동료를 살렸습니다! +15", new Color(0.55f, 0.95f, 0.55f));
                    break;
                case "pickup":
                    AddChat(msg);
                    if (who == _myPlayerId)
                        ShowBanner(msg.Substring(msg.IndexOf(':') + 1).Trim() + "!  Q 나에게 · E 팀에게", new Color(1f, 0.85f, 0.45f));
                    break;
                case "use_self":
                    AddChat(msg);
                    break;
                case "use_team":
                    AddChat(msg);
                    if (who != _myPlayerId)
                        ShowBanner($"{JsonUtilityWrapper.GetString(json, "Nickname")} 님이 팀에게 나눠 줬습니다!", new Color(0.55f, 0.95f, 0.75f));
                    break;
                case "combo":                                  // 협동 콤보 — 함께 때린 사람 모두 보너스
                    AddChat(msg);
                    if (System.Array.IndexOf(JsonUtilityWrapper.GetString(json, "Nickname").Split('+'), _nickname) >= 0)
                        ShowBanner("협동 콤보! +10", new Color(0.55f, 0.85f, 1f));
                    break;
                case "core":
                    _coreFlash = 0.25f;                        // 코어 피격은 깜빡임으로만
                    break;
            }
        }

        // ═══════════════════════════════════════
        // UDP : GAME — 단계 · 웨이브 · 코어
        // ═══════════════════════════════════════
        private void ProcessGameInfo()
        {
            if (_udp == null || !_udp.IsRunning) return;
            if (!_udp.TryGetLatestGame(out GameInfo g)) return;

            _game = g;

            if (g.Phase != _lastPhase)
            {
                // 준비 · 전투로 들어오면 대기 · 결과 화면을 닫습니다
                if ((g.Phase == 1 || g.Phase == 2) && _lastPhase != 1 && _lastPhase != 2) HidePanel();
                if (g.Phase == 0) ShowPanel("게임 준비 중...", "곧 게임이 시작됩니다");
                if (g.Phase == 3 && !_resultPanel.activeSelf) ShowPanel("다음 게임을 기다리는 중...", "");   // 결과 화면 중에 들어옴
                _lastPhase = g.Phase;
            }

            if (_lastCoreHp >= 0 && g.CoreHp < _lastCoreHp) _coreFlash = 0.25f;
            _lastCoreHp = g.CoreHp;

            // 상단 가운데 글자
            switch (g.Phase)
            {
                case 0: _waveText.text = "대기 중"; break;
                case 1:
                    _waveText.text = g.Wave == 0
                        ? $"{g.RemainSec}초 뒤 웨이브 1 시작"
                        : $"웨이브 {g.Wave}/{g.WaveCount} 클리어 · {g.RemainSec}초 뒤 다음 웨이브";
                    break;
                case 2: _waveText.text = $"웨이브 {g.Wave}/{g.WaveCount}  ·  남은 적 {g.EnemiesLeft}"; break;
                case 3: _waveText.text = "게임 끝"; break;
            }

            // 코어 HP 막대
            float ratio = g.CoreMaxHp > 0 ? Mathf.Clamp01((float)g.CoreHp / g.CoreMaxHp) : 0f;
            _coreBarFill.sizeDelta = new Vector2(CORE_BAR_WIDTH * ratio, _coreBarFill.sizeDelta.y);
            _coreBarFillImage.color = CoreColor(ratio);
            _coreBarText.text = $"코어 HP  {g.CoreHp} / {g.CoreMaxHp}";
            _coreLabel.text = g.CoreHp.ToString();
        }

        private static Color CoreColor(float ratio)
        {
            // 가득 → 하늘색, 절반 → 노랑, 거의 없음 → 빨강
            Color low = new Color(0.98f, 0.30f, 0.30f);
            Color mid = new Color(0.98f, 0.85f, 0.35f);
            return ratio > 0.5f
                ? Color.Lerp(mid, GameConfig.ColorCore, (ratio - 0.5f) * 2f)
                : Color.Lerp(low, mid, ratio * 2f);
        }

        // ═══════════════════════════════════════
        // UDP : STATE — 전원 위치 · HP · 쓰러짐 · 점수
        // ═══════════════════════════════════════
        private void ProcessPlayers()
        {
            if (_udp == null || !_udp.IsRunning) return;
            if (!_udp.TryGetLatestState(out List<RemotePlayer> players, out int ackSeq)) return;
            if (players == null) return;

            _lastAck = ackSeq;
            _team = players;

            HashSet<int> alive = new HashSet<int>();
            foreach (var p in players)
            {
                if (p.PlayerId == _myPlayerId)
                {
                    ApplyMyState(p, ackSeq);
                    continue;
                }

                alive.Add(p.PlayerId);
                if (!_remotes.TryGetValue(p.PlayerId, out Avatar a))
                {
                    Color color = GameConfig.PlayerColors[1 + (p.PlayerId % (GameConfig.PlayerColors.Length - 1))];
                    a = CreateAvatar($"Remote_{p.PlayerId}", color, PlayerState.GridToWorld(p.X, p.Y), 9);
                    _remotes[p.PlayerId] = a;
                    AddChat($"{p.Nickname}님이 보이기 시작했습니다.");
                }
                a.Nickname = p.Nickname;
                a.Target   = PlayerState.GridToWorld(p.X, p.Y);
                StyleAvatar(a, p.Hp, p.Downed, p.RevivePct, p.Shield, p.MultiSec);
            }

            // 목록에서 사라진 플레이어는 지웁니다
            var gone = new List<int>();
            foreach (int id in _remotes.Keys) if (!alive.Contains(id)) gone.Add(id);
            foreach (int id in gone)
            {
                DestroyAvatar(_remotes[id]);
                _remotes.Remove(id);
            }

            UpdateHud();
        }

        private void ApplyMyState(RemotePlayer p, int ackSeq)
        {
            bool wasDowned = _localPlayer.Downed;

            _localPlayer.Hp        = p.Hp;
            _localPlayer.Downed    = p.Downed;
            _localPlayer.RevivePct = p.RevivePct;
            _localPlayer.Score     = p.Score;
            _myItem     = p.Item;
            _myShield   = p.Shield;
            _myMultiSec = p.MultiSec;

            if (!_meVisible)
            {
                // 처음 받은 내 자리 (서버가 정한 시작 칸)
                _meVisible = true;
                _me.Body.SetActive(true);
                _aimDot.SetActive(true);
                _localPlayer.X = p.X;
                _localPlayer.Y = p.Y;
                _pendingInputs.Clear();
            }

            // 쓰러지면 서버가 내 입력 줄을 버립니다 → 예측 기록도 버리고 서버 자리로
            if (p.Downed || wasDowned)
            {
                _pendingInputs.Clear();
                _localPlayer.X = p.X;
                _localPlayer.Y = p.Y;
                DrawLocalPlayer();
            }
            else
            {
                ReconcileLocal(p.X, p.Y, ackSeq);
            }

            StyleAvatar(_me, p.Hp, p.Downed, p.RevivePct, p.Shield, p.MultiSec);
        }

        // ═══════════════════════════════════════
        // UDP : ENEMIES · BULLETS — 받아서 그리기만
        // ═══════════════════════════════════════
        private void ProcessEnemies()
        {
            if (_udp == null || !_udp.IsRunning) return;
            if (!_udp.TryGetLatestEnemies(out List<RemoteEnemy> list)) return;

            var alive = new HashSet<int>();
            foreach (var e in list)
            {
                alive.Add(e.Id);
                Vector3 pos = PlayerState.GridToWorld(e.X, e.Y);
                if (!_enemies.TryGetValue(e.Id, out Actor a))
                {
                    int kind = Mathf.Clamp(e.Kind, 0, GameConfig.EnemyColors.Length - 1);
                    a = new Actor { Kind = kind, Target = pos };
                    a.Body = SpriteFactory.CreateSpriteObject(
                        $"Enemy_{e.Id}",
                        kind == 2 ? SpriteFactory.Square : SpriteFactory.Circle,
                        GameConfig.EnemyColors[kind], pos, GameConfig.EnemySizes[kind], 8, null);
                    if (kind == 2) a.HpLabel = CreateLabel($"EnemyHp_{e.Id}", pos, Color.white, 0.07f);
                    _enemies[e.Id] = a;
                }
                a.Target = pos;
                if (a.HpLabel != null) a.HpLabel.text = e.Hp.ToString();
            }

            RemoveMissing(_enemies, alive, true);
        }

        private void ProcessBullets()
        {
            if (_udp == null || !_udp.IsRunning) return;
            if (!_udp.TryGetLatestBullets(out List<RemoteBullet> list)) return;

            var alive = new HashSet<int>();
            foreach (var b in list)
            {
                alive.Add(b.Id);
                Vector3 pos = PlayerState.GridToWorld(b.X, b.Y);
                if (!_bullets.TryGetValue(b.Id, out Actor a))
                {
                    bool mine = b.OwnerId == _myPlayerId;
                    a = new Actor { Target = pos };
                    a.Body = SpriteFactory.CreateSpriteObject(
                        $"Bullet_{b.Id}", SpriteFactory.Circle,
                        mine ? GameConfig.ColorMyBullet : GameConfig.ColorBullet, pos, 0.24f, 12, null);
                    _bullets[b.Id] = a;
                }
                a.Target = pos;
            }

            RemoveMissing(_bullets, alive, false);
        }

        /// <summary>바닥의 파워업 — 마름모 + 글자 (M 멀티샷 · S 보호막 · H 회복). 줍기는 서버가 판정합니다.</summary>
        private void ProcessItems()
        {
            if (_udp == null || !_udp.IsRunning) return;
            if (!_udp.TryGetLatestItems(out List<RemoteItem> list)) return;

            var alive = new HashSet<int>();
            foreach (var it in list)
            {
                alive.Add(it.Id);
                if (_items.ContainsKey(it.Id)) continue;      // 파워업은 움직이지 않습니다

                int kind = Mathf.Clamp(it.Kind, 0, GameConfig.ItemColors.Length - 1);
                Vector3 pos = PlayerState.GridToWorld(it.X, it.Y);
                var a = new Actor { Kind = kind, Target = pos };
                a.Body = SpriteFactory.CreateSpriteObject(
                    $"Item_{it.Id}", SpriteFactory.Square, GameConfig.ItemColors[kind], pos, 0.5f, 7, null);
                a.Body.transform.rotation = Quaternion.Euler(0f, 0f, 45f);
                a.HpLabel = CreateLabel($"ItemLabel_{it.Id}", pos, new Color(0.10f, 0.12f, 0.23f), 0.06f);
                a.HpLabel.text = GameConfig.ItemLetters[kind];
                _items[it.Id] = a;
            }

            RemoveMissing(_items, alive, false);
        }

        // ═══════════════════════════════════════
        // 입력 — 파워업 쓰기 (Q 나에게 · E 팀에게)
        //   보내는 것은 "쓰겠다" 뿐입니다. 들고 있는지 · 효과는 서버가 정합니다.
        // ═══════════════════════════════════════
        private void HandleItemUse()
        {
            if (_udp == null || !_udp.IsRunning || !_meVisible) return;
            if (_localPlayer.Downed || (_game.Phase != 1 && _game.Phase != 2)) return;

            bool self = Input.GetKeyDown(KeyCode.Q);
            bool team = Input.GetKeyDown(KeyCode.E);
            if (!self && !team) return;

            if (_myItem < 0)
            {
                AddChat("들고 있는 파워업이 없습니다 (협동 콤보 · 브루트 처치 때 떨어집니다)");
                return;
            }
            _udp.SendUse(team);
        }

        private void RemoveMissing(Dictionary<int, Actor> dict, HashSet<int> alive, bool pop)
        {
            var gone = new List<int>();
            foreach (var kv in dict) if (!alive.Contains(kv.Key)) gone.Add(kv.Key);
            foreach (int id in gone)
            {
                Actor a = dict[id];
                if (pop && a.Body != null)
                {
                    // 사라질 때 잠깐 번쩍 (맞아서 죽었거나 코어에 부딪힘)
                    GameObject flash = SpriteFactory.CreateSpriteObject(
                        "Pop", SpriteFactory.Circle, new Color(1f, 1f, 1f, 0.7f),
                        a.Body.transform.position, 0.9f, 13, null);
                    Destroy(flash, 0.12f);
                }
                if (a.Body != null) Destroy(a.Body);
                if (a.HpLabel != null) Destroy(a.HpLabel.gameObject);
                dict.Remove(id);
            }
        }

        // ═══════════════════════════════════════
        // 부드럽게 이동 (5주차 Lerp) · 깜빡임
        // ═══════════════════════════════════════
        private void Animate()
        {
            foreach (var a in _remotes.Values)
            {
                if (a.Body == null) continue;
                a.Body.transform.position = Vector3.Lerp(a.Body.transform.position, a.Target, Time.deltaTime * 12f);
                PlaceAvatarParts(a);
            }
            PlaceMe();

            foreach (var a in _enemies.Values)
            {
                if (a.Body == null) continue;
                a.Body.transform.position = Vector3.Lerp(a.Body.transform.position, a.Target, Time.deltaTime * 10f);
                if (a.HpLabel != null) a.HpLabel.transform.position = a.Body.transform.position;
            }
            foreach (var a in _bullets.Values)
            {
                if (a.Body == null) continue;
                a.Body.transform.position = Vector3.Lerp(a.Body.transform.position, a.Target, Time.deltaTime * 25f);
            }

            // 파워업은 살짝 숨 쉬듯 커졌다 작아졌다
            float pulse = 0.5f + Mathf.Sin(Time.time * 6f) * 0.05f;
            foreach (var a in _items.Values)
                if (a.Body != null) a.Body.transform.localScale = Vector3.one * pulse;

            // 코어 피격 깜빡임
            float ratio = _game.CoreMaxHp > 0 ? Mathf.Clamp01((float)_game.CoreHp / _game.CoreMaxHp) : 0f;
            Color c = CoreColor(ratio);
            if (_coreFlash > 0f)
            {
                _coreFlash -= Time.deltaTime;
                c = Color.Lerp(c, Color.white, 0.7f);
            }
            _coreRenderer.color = c;

            // 가운데 큰 글자는 2.5초 뒤 사라짐
            if (_bannerTimer > 0f)
            {
                _bannerTimer -= Time.deltaTime;
                Color bc = _bannerText.color;
                bc.a = Mathf.Clamp01(_bannerTimer / 0.5f);
                _bannerText.color = bc;
            }
        }

        // ═══════════════════════════════════════
        // 입력 — 이동
        // ═══════════════════════════════════════
        private void HandleMove()
        {
            _moveTimer -= Time.deltaTime;
            if (_moveTimer > 0f) return;
            if (_udp == null || !_udp.IsRunning || !_meVisible) return;
            if (_localPlayer.Downed) return;         // 쓰러지면 못 움직입니다 (서버도 무시)

            int dx = 0, dy = 0;
            if (Input.GetKey(KeyCode.W)) dy =  1;
            if (Input.GetKey(KeyCode.S)) dy = -1;
            if (Input.GetKey(KeyCode.A)) dx = -1;
            if (Input.GetKey(KeyCode.D)) dx =  1;
            if (dx == 0 && dy == 0) return;

            _moveTimer = GameConfig.MOVE_COOLDOWN;
            _localPlayer.FacingDx = dx;
            _localPlayer.FacingDy = dy;

            int seq = _udp.SendDirection(dx, dy);
            if (seq == 0) return;

            // 서버가 "이 번호까지 처리했다" 고 알려줄 때까지 기억해 둡니다
            _pendingInputs.Add(new PendingInput { Seq = seq, Dx = dx, Dy = dy });

            // ★ 예측 : 서버와 같은 계산(StepGrid)을 먼저 해서 화면에 반영
            if (_predictOn)
            {
                StepGrid(_localPlayer, dx, dy);
                DrawLocalPlayer();
            }
        }

        /// <summary>서버 GameLoop.StepGrid 와 같은 규칙 — 맵 밖 X · 코어 칸 X</summary>
        private static void StepGrid(PlayerState p, int dx, int dy)
        {
            int nx = Mathf.Clamp(p.X + dx, 0, GameConfig.MAP_WIDTH  - 1);
            int ny = Mathf.Clamp(p.Y + dy, 0, GameConfig.MAP_HEIGHT - 1);
            if (GameConfig.IsCore(nx, ny)) return;   // 코어 칸은 막혀 있음
            p.X = nx;
            p.Y = ny;
        }

        private void DrawLocalPlayer()
        {
            if (_me == null || _me.Body == null) return;
            _me.Body.transform.position = PlayerState.GridToWorld(_localPlayer.X, _localPlayer.Y);
        }

        // ═══════════════════════════════════════
        // 보정 (Server Reconciliation) — 6주차 그대로
        //
        //    1. 서버가 처리했다는 입력은 목록에서 지운다
        //    2. 서버가 알려준 좌표를 출발점으로 삼는다      ← 서버가 진실
        //    3. 아직 확인 안 된 입력을 다시 적용한다
        // ═══════════════════════════════════════
        private void ReconcileLocal(int serverX, int serverY, int ackSeq)
        {
            _pendingInputs.RemoveAll(i => i.Seq <= ackSeq);

            if (!_predictOn)
            {
                _localPlayer.X = serverX;
                _localPlayer.Y = serverY;
                DrawLocalPlayer();
                return;
            }

            int beforeX = _localPlayer.X;
            int beforeY = _localPlayer.Y;

            _localPlayer.X = serverX;
            _localPlayer.Y = serverY;
            for (int i = 0; i < _pendingInputs.Count; i++)
                StepGrid(_localPlayer, _pendingInputs[i].Dx, _pendingInputs[i].Dy);

            if (_localPlayer.X != beforeX || _localPlayer.Y != beforeY) _corrections++;
            DrawLocalPlayer();
        }

        // ═══════════════════════════════════════
        // 입력 — 사격
        //
        //   보내는 것은 방향뿐입니다. 총알은 서버가 만들고, 맞았는지도 서버가 봅니다.
        //   여기서 쿨타임을 지키는 건 "패킷 낭비를 줄이려고" 일 뿐,
        //   클라가 더 빨리 보내도 서버가 FIRE_TICKS 로 막습니다.
        // ═══════════════════════════════════════
        private void HandleFire()
        {
            _fireTimer -= Time.deltaTime;
            if (_fireTimer > 0f) return;
            if (_udp == null || !_udp.IsRunning || !_meVisible) return;
            if (_localPlayer.Downed || _game.Phase != 2) return;   // 전투 중에만

            int dx = 0, dy = 0;

            // 방향키 : 그 방향 (두 개 같이 누르면 대각선)
            if (Input.GetKey(KeyCode.UpArrow))    dy =  1;
            if (Input.GetKey(KeyCode.DownArrow))  dy = -1;
            if (Input.GetKey(KeyCode.LeftArrow))  dx = -1;
            if (Input.GetKey(KeyCode.RightArrow)) dx =  1;

            // 스페이스 : 바라보는 방향
            if (dx == 0 && dy == 0 && Input.GetKey(KeyCode.Space))
            {
                dx = _localPlayer.FacingDx;
                dy = _localPlayer.FacingDy;
            }

            // 마우스 왼쪽 : 커서 쪽으로 8방향
            if (dx == 0 && dy == 0 && Input.GetMouseButton(0) && Camera.main != null)
            {
                Vector3 world = Camera.main.ScreenToWorldPoint(Input.mousePosition);
                Vector2 grid  = PlayerState.WorldToGrid(world);
                Vector2 d     = new Vector2(grid.x - _localPlayer.X, grid.y - _localPlayer.Y);
                if (d.sqrMagnitude > 0.04f) SnapTo8(d, out dx, out dy);
            }

            if (dx == 0 && dy == 0) return;

            _fireTimer = GameConfig.FIRE_COOLDOWN;
            _localPlayer.FacingDx = dx;
            _localPlayer.FacingDy = dy;
            _udp.SendFire(dx, dy);
        }

        /// <summary>방향을 가장 가까운 8방향으로 (45도 단위)</summary>
        private static void SnapTo8(Vector2 d, out int dx, out int dy)
        {
            float angle = Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg;      // -180 ~ 180
            int sector = Mathf.RoundToInt(angle / 45f);                 // -4 ~ 4
            float rad = sector * 45f * Mathf.Deg2Rad;
            dx = Mathf.RoundToInt(Mathf.Cos(rad));
            dy = Mathf.RoundToInt(Mathf.Sin(rad));
        }

        // ═══════════════════════════════════════
        // 빠른 채팅 (협동용) — 서버 CHAT 패킷 그대로
        // ═══════════════════════════════════════
        private void HandleQuickChat()
        {
            if (_network == null || !_network.IsConnected || _myPlayerId == 0) return;

            string msg = null;
            if (Input.GetKeyDown(KeyCode.Alpha1)) msg = "도와줘! 나 좀 살려 줘";
            if (Input.GetKeyDown(KeyCode.Alpha2)) msg = "코어 쪽 적 막아 줘!";
            if (Input.GetKeyDown(KeyCode.Alpha3)) msg = "고마워!";
            if (msg != null) _ = _network.SendAsync(new { Type = 2, Message = msg });
        }

        private void CheckConnection()
        {
            if (!_wasConnected || _network == null || _network.IsConnected) return;
            _wasConnected = false;
            SetStatus("● 서버 연결 끊김 (R 재접속)", new Color(0.98f, 0.45f, 0.45f));
            ShowPanel("서버와 연결이 끊겼습니다", "R 키를 눌러 다시 접속하세요");
            AddChat("서버와 연결이 끊겼습니다.");
        }

        // ═══════════════════════════════════════
        // 결과 화면
        //   Board = "순위,닉네임,점수,처치,부활|..."
        // ═══════════════════════════════════════
        private void ShowResult(string json)
        {
            string result = JsonUtilityWrapper.GetString(json, "Result");
            string reason = JsonUtilityWrapper.GetString(json, "Reason");
            string board  = JsonUtilityWrapper.GetString(json, "Board");
            int wave      = JsonUtilityWrapper.GetInt(json, "Wave");
            int waveCount = JsonUtilityWrapper.GetInt(json, "WaveCount");
            int roundNo   = JsonUtilityWrapper.GetInt(json, "RoundNo");
            bool win      = result == "WIN";

            var sb = new System.Text.StringBuilder();
            sb.Append(win ? "<color=#8CF28C>승리!</color>\n" : "<color=#FA6E6E>패배</color>\n");
            sb.Append($"<size=20>{reason} · 웨이브 {wave}/{waveCount}</size>\n\n");
            sb.Append("<size=22>");
            int shown = 0;
            if (!string.IsNullOrEmpty(board))
            {
                foreach (string row in board.Split('|'))
                {
                    string[] f = row.Split(',');
                    if (f.Length < 5) continue;
                    bool me = f[1] == _nickname;
                    string line = $"{f[0]}위  {f[1]}   {f[2]}점 · 처치 {f[3]} · 부활 {f[4]}";
                    sb.Append(me ? $"<color=#FAE894>{line}  ← 나</color>\n" : line + "\n");
                    if (++shown >= 6) break;
                }
            }
            if (shown == 0) sb.Append("참가자 없음\n");
            sb.Append("</size>");

            ShowPanel(sb.ToString(), $"다음 게임까지 {Mathf.CeilToInt(_nextRoundIn)}초");
            AddChat($"── {roundNo}번째 게임 끝 : {(win ? "승리" : "패배")} ──");
        }

        private void ShowPanel(string text, string hint)
        {
            if (_resultPanel == null) return;
            _resultText.text = text;
            _resultHint.text = hint;
            _resultPanel.SetActive(true);
        }

        private void HidePanel()
        {
            if (_resultPanel != null) _resultPanel.SetActive(false);
        }

        private void ShowBanner(string text, Color color)
        {
            _bannerText.text  = text;
            _bannerText.color = color;
            _bannerTimer = 2.5f;
        }

        // ═══════════════════════════════════════
        // HUD
        // ═══════════════════════════════════════
        private void UpdateHud()
        {
            _scoreText.text = $"점수  {_localPlayer.Score}";

            if (_localPlayer.Downed)
            {
                _hpText.text  = $"쓰러짐 · 부활 {_localPlayer.RevivePct}%";
                _hpText.color = new Color(0.98f, 0.45f, 0.45f);
            }
            else
            {
                _hpText.text  = "HP " + new string('●', Mathf.Max(0, _localPlayer.Hp))
                                      + new string('○', Mathf.Max(0, GameConfig.PLAYER_MAX_HP - _localPlayer.Hp));
                _hpText.color = _localPlayer.Hp <= 1 ? new Color(0.98f, 0.55f, 0.45f) : new Color(0.98f, 0.75f, 0.75f);
            }

            // 내 파워업
            string held = _myItem >= 0 && _myItem < GameConfig.ItemNames.Length
                ? $"<b>{GameConfig.ItemNames[_myItem]}</b> 보유 — Q 나에게 · E 팀에게"
                : "파워업 없음";
            if (_myShield > 0)   held += $"   보호막 {_myShield}";
            if (_myMultiSec > 0) held += $"   3방향 {_myMultiSec}초";
            _itemText.text = held;

            // 오른쪽 팀 목록
            var sb = new System.Text.StringBuilder("<b>팀</b>\n");
            foreach (var p in _team)
            {
                string state = p.Downed ? $"<color=#FA7070>쓰러짐 {p.RevivePct}%</color>" : $"HP {p.Hp}";
                if (!p.Downed && p.Shield > 0)   state += $" <color=#73CCFF>S{p.Shield}</color>";
                if (!p.Downed && p.MultiSec > 0) state += " <color=#FF9940>x3</color>";
                string name  = p.PlayerId == _myPlayerId ? $"<color=#8CF28C>{p.Nickname}</color>" : p.Nickname;
                sb.Append($"{name}  {state}  {p.Score}점\n");
            }
            _teamText.text = sb.ToString();
        }

        private void UpdatePredictText()
        {
            if (_predictText == null) return;
            if (_predictOn)
            {
                _predictText.text  = $"예측 ON    확인 안 됨 {_pendingInputs.Count}    보정 {_corrections}회    서버 확인 번호 {_lastAck}";
                _predictText.color = new Color(0.55f, 0.85f, 0.98f);
            }
            else
            {
                _predictText.text  = "예측 OFF   (서버 답을 기다립니다 — 조작이 무거워집니다)";
                _predictText.color = new Color(0.98f, 0.62f, 0.14f);
            }
        }

        private void SetStatus(string text, Color color)
        {
            if (_statusText == null) return;
            _statusText.text  = text;
            _statusText.color = color;
        }

        private void AddChat(string line)
        {
            if (string.IsNullOrEmpty(line)) return;
            _chatLines.Add(line);
            if (_chatLines.Count > 4) _chatLines.RemoveAt(0);
            if (_chatLogText != null) _chatLogText.text = string.Join("\n", _chatLines);
        }

        // ═══════════════════════════════════════
        // 캐릭터 그리기
        // ═══════════════════════════════════════
        private void CreateLocalPlayer()
        {
            _localPlayer = new PlayerState { IsLocal = true, Nickname = _nickname };
            _me = CreateAvatar("LocalPlayer", GameConfig.PlayerColors[0], Vector3.zero, 10);
            _me.Body.SetActive(false);                    // 서버가 자리를 알려줄 때까지 숨김

            _aimDot = SpriteFactory.CreateSpriteObject(
                "AimDot", SpriteFactory.Circle, new Color(1f, 1f, 1f, 0.85f), Vector3.zero, 0.16f, 11, null);
            _aimDot.SetActive(false);
            _meVisible = false;
        }

        private Avatar CreateAvatar(string name, Color color, Vector3 pos, int order)
        {
            var a = new Avatar { Color = color, Target = pos };
            a.Body   = SpriteFactory.CreateSpriteObject(name, SpriteFactory.Circle, color, pos, 0.8f, order, null);
            a.Sprite = a.Body.GetComponent<SpriteRenderer>();
            a.Label  = CreateLabel(name + "_Label", pos + Vector3.up * 0.65f, color, 0.08f);
            a.Ring   = SpriteFactory.CreateSpriteObject(name + "_Shield", SpriteFactory.Circle, GameConfig.ColorShieldRing, pos, 1.05f, order - 1, null);
            a.Ring.SetActive(false);

            a.Pips = new GameObject[GameConfig.PLAYER_MAX_HP];
            for (int i = 0; i < a.Pips.Length; i++)
                a.Pips[i] = SpriteFactory.CreateSpriteObject(
                    name + "_Hp" + i, SpriteFactory.Circle, new Color(0.98f, 0.35f, 0.35f), pos, 0.15f, order + 1, null);
            return a;
        }

        /// <summary>HP · 쓰러짐 · 부활 게이지를 모양으로</summary>
        private void StyleAvatar(Avatar a, int hp, bool downed, int revivePct, int shield, int multiSec)
        {
            if (a == null || a.Body == null) return;

            a.Sprite.color = downed ? GameConfig.ColorDowned : a.Color;
            a.Body.transform.localScale = Vector3.one * (downed ? 0.6f : 0.8f);
            a.Label.text = downed ? $"{a.Nickname}  [부활 {revivePct}%]"
                                  : (multiSec > 0 ? $"{a.Nickname} x3" : a.Nickname);
            a.Ring.SetActive(shield > 0 && !downed && a.Body.activeSelf);
            a.Label.color = downed ? new Color(0.98f, 0.55f, 0.55f) : a.Color;

            for (int i = 0; i < a.Pips.Length; i++)
            {
                var sr = a.Pips[i].GetComponent<SpriteRenderer>();
                sr.color = i < hp ? new Color(0.98f, 0.35f, 0.35f) : new Color(0.25f, 0.25f, 0.32f);
                a.Pips[i].SetActive(!downed && a.Body.activeSelf);
            }
        }

        /// <summary>내 캐릭터의 이름 · HP 점 · 보호막 고리 · 조준점을 몸 위치에 맞춤</summary>
        private void PlaceMe()
        {
            if (_me == null || _me.Body == null) return;
            PlaceAvatarParts(_me);
            _aimDot.transform.position = _me.Body.transform.position
                + new Vector3(_localPlayer.FacingDx, _localPlayer.FacingDy, 0f).normalized * 0.5f;
            _aimDot.SetActive(_meVisible && !_localPlayer.Downed);
        }

        private static void PlaceAvatarParts(Avatar a)
        {
            Vector3 p = a.Body.transform.position;
            a.Label.transform.position = p + Vector3.up * 0.65f;
            a.Label.gameObject.SetActive(a.Body.activeSelf);
            a.Ring.transform.position = p;
            if (!a.Body.activeSelf) a.Ring.SetActive(false);
            for (int i = 0; i < a.Pips.Length; i++)
                a.Pips[i].transform.position = p + new Vector3((i - (a.Pips.Length - 1) * 0.5f) * 0.22f, -0.55f, 0f);
        }

        private void DestroyAvatar(Avatar a)
        {
            if (a.Body != null) Destroy(a.Body);
            if (a.Label != null) Destroy(a.Label.gameObject);
            if (a.Ring != null) Destroy(a.Ring);
            foreach (var pip in a.Pips) if (pip != null) Destroy(pip);
        }

        private static TextMesh CreateLabel(string name, Vector3 pos, Color color, float size)
        {
            GameObject go = new GameObject(name);
            go.transform.position = pos;
            TextMesh tm = go.AddComponent<TextMesh>();
            tm.text = "";
            tm.font = UIBuilder.DefaultFont;          // UI 글자와 같은 내장 글꼴 (Unity 6 : LegacyRuntime.ttf)
            tm.fontSize = 48;
            tm.characterSize = size;
            tm.anchor = TextAnchor.MiddleCenter;
            tm.color = color;
            MeshRenderer mr = go.GetComponent<MeshRenderer>();
            if (mr != null)
            {
                if (tm.font != null) mr.material = tm.font.material;   // 글꼴의 글자 그림을 쓰는 재질 (없으면 글자가 안 보임)
                mr.sortingOrder = 20;
            }
            return tm;
        }

        /// <summary>재접속할 때 남은 것 정리</summary>
        private void ClearWorld()
        {
            foreach (var a in _remotes.Values) DestroyAvatar(a);
            _remotes.Clear();
            RemoveMissing(_enemies, new HashSet<int>(), false);
            RemoveMissing(_bullets, new HashSet<int>(), false);
            RemoveMissing(_items, new HashSet<int>(), false);
            _team = new List<RemotePlayer>();
            _myItem = -1; _myShield = 0; _myMultiSec = 0;
            _pendingInputs.Clear();
            _lastPhase  = -1;
            _lastCoreHp = -1;
            if (_me != null)
            {
                _meVisible = false;
                _me.Body.SetActive(false);
                _me.Label.gameObject.SetActive(false);
                foreach (var pip in _me.Pips) pip.SetActive(false);
                _me.Ring.SetActive(false);
                _aimDot.SetActive(false);
                _localPlayer.Downed = false;
            }
        }

        private void OnApplicationQuit()
        {
            _network?.Disconnect();
            _udp?.Stop();
        }

        private void OnDestroy()
        {
            _network?.Disconnect();
            _udp?.Stop();
        }

        // ═══════════════════════════════════════
        // 카메라 · 맵
        // ═══════════════════════════════════════
        private void SetupCamera()
        {
            Camera cam = Camera.main;
            if (cam == null)
            {
                GameObject camObj = new GameObject("Main Camera");
                camObj.tag = "MainCamera";
                cam = camObj.AddComponent<Camera>();
            }
            cam.orthographic       = true;
            cam.orthographicSize   = GameConfig.MAP_HEIGHT * 0.5f + 3.2f;   // 위아래 UI 가 맵을 가리지 않게
            cam.transform.position = new Vector3(0, -0.3f, -10);
            cam.backgroundColor    = GameConfig.ColorBackground;
            cam.clearFlags         = CameraClearFlags.SolidColor;
        }

        private void BuildBoard()
        {
            _boardRoot = new GameObject("Board").transform;

            GameObject bg = SpriteFactory.CreateSpriteObject(
                "Background", SpriteFactory.Square, new Color(0.07f, 0.09f, 0.18f),
                Vector3.zero, 1f, -10, _boardRoot);
            bg.transform.localScale = new Vector3(GameConfig.MAP_WIDTH + 0.6f, GameConfig.MAP_HEIGHT + 0.6f, 1f);

            for (int y = 0; y < GameConfig.MAP_HEIGHT; y++)
                for (int x = 0; x < GameConfig.MAP_WIDTH; x++)
                    SpriteFactory.CreateSpriteObject(
                        $"Grid_{x}_{y}", SpriteFactory.Circle, GameConfig.ColorGrid,
                        PlayerState.GridToWorld(x, y), 0.12f, -5, _boardRoot);

            // 코어 — 2x2 칸 가운데
            Vector3 corePos = (PlayerState.GridToWorld(GameConfig.CORE_X0, GameConfig.CORE_Y0)
                             + PlayerState.GridToWorld(GameConfig.CORE_X1, GameConfig.CORE_Y1)) * 0.5f;
            _coreObject = SpriteFactory.CreateSpriteObject(
                "Core", SpriteFactory.Square, GameConfig.ColorCore, corePos, 1.7f, 4, _boardRoot);
            _coreRenderer = _coreObject.GetComponent<SpriteRenderer>();

            GameObject ring = SpriteFactory.CreateSpriteObject(
                "CoreRing", SpriteFactory.Square, new Color(0.35f, 0.80f, 0.98f, 0.18f), corePos, 2.1f, 3, _boardRoot);
            ring.transform.localScale = Vector3.one * 2.1f;

            _coreLabel = CreateLabel("CoreLabel", corePos, new Color(0.05f, 0.08f, 0.18f), 0.11f);
            _coreLabel.text = "30";
        }

        // ═══════════════════════════════════════
        // UI
        // ═══════════════════════════════════════
        private void BuildUI()
        {
            Canvas canvas = UIBuilder.CreateCanvas("GameCanvas");
            Transform root = canvas.transform;

            // 상단 바
            UIBuilder.CreatePanel(root, "TopBar", new Color(0.11f, 0.14f, 0.28f, 0.95f),
                new Vector2(0, 1), new Vector2(1, 1), new Vector2(0.5f, 1), Vector2.zero, new Vector2(0, 70));

            _scoreText = UIBuilder.CreateText(root, "ScoreText", "점수  0", 30, new Color(0.98f, 0.91f, 0.58f),
                new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1),
                new Vector2(30, -16), new Vector2(220, 40), TextAnchor.MiddleLeft, FontStyle.Bold);

            _hpText = UIBuilder.CreateText(root, "HpText", "HP ●●●", 26, new Color(0.98f, 0.75f, 0.75f),
                new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1),
                new Vector2(250, -18), new Vector2(260, 36), TextAnchor.MiddleLeft, FontStyle.Bold);

            // 내 파워업 (상단 바 아래 왼쪽)
            _itemText = UIBuilder.CreateText(root, "ItemText", "파워업 없음", 18, new Color(1f, 0.85f, 0.55f),
                new Vector2(0, 1), new Vector2(0, 1), new Vector2(0, 1),
                new Vector2(30, -78), new Vector2(390, 30), TextAnchor.MiddleLeft);

            _waveText = UIBuilder.CreateText(root, "WaveText", "대기 중", 28, Color.white,
                new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1),
                new Vector2(60, -16), new Vector2(520, 40), TextAnchor.MiddleCenter, FontStyle.Bold);

            _statusText = UIBuilder.CreateText(root, "StatusText", "● 서버 접속 중...", 18, new Color(0.98f, 0.45f, 0.45f),
                new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1),
                new Vector2(-24, -20), new Vector2(360, 30), TextAnchor.MiddleRight);

            // 코어 HP 막대 (상단 바 아래 가운데)
            UIBuilder.CreatePanel(root, "CoreBarBg", new Color(0.05f, 0.06f, 0.14f, 0.9f),
                new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1),
                new Vector2(0, -78), new Vector2(CORE_BAR_WIDTH + 8, 30));
            _coreBarFillImage = UIBuilder.CreatePanel(root, "CoreBarFill", GameConfig.ColorCore,
                new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0, 1),
                new Vector2(-CORE_BAR_WIDTH * 0.5f, -82), new Vector2(CORE_BAR_WIDTH, 22));
            _coreBarFill = _coreBarFillImage.rectTransform;
            _coreBarText = UIBuilder.CreateText(root, "CoreBarText", "코어 HP  30 / 30", 18, Color.white,
                new Vector2(0.5f, 1), new Vector2(0.5f, 1), new Vector2(0.5f, 1),
                new Vector2(0, -78), new Vector2(CORE_BAR_WIDTH, 30), TextAnchor.MiddleCenter, FontStyle.Bold);

            // 팀 목록 (오른쪽 위)
            _teamText = UIBuilder.CreateText(root, "TeamText", "", 18, new Color(0.85f, 0.88f, 0.96f),
                new Vector2(1, 1), new Vector2(1, 1), new Vector2(1, 1),
                new Vector2(-24, -80), new Vector2(300, 140), TextAnchor.UpperRight);

            // 가운데 큰 알림 (웨이브 시작 · 쓰러짐)
            _bannerText = UIBuilder.CreateText(root, "Banner", "", 40, Color.white,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0, 190), new Vector2(1000, 60), TextAnchor.MiddleCenter, FontStyle.Bold);

            // 예측 상태 · 조작 안내 · 채팅
            _predictText = UIBuilder.CreateText(root, "PredictText", "예측 ON", 16, new Color(0.55f, 0.85f, 0.98f),
                new Vector2(1, 0), new Vector2(1, 0), new Vector2(1, 0),
                new Vector2(-24, 58), new Vector2(520, 26), TextAnchor.MiddleRight);

            UIBuilder.CreateText(root, "HelpText",
                "WASD 이동 · 방향키/스페이스/마우스 사격 · Q/E 파워업 나에게/팀에게 · 동료 옆 3초 = 부활 · 1~3 채팅 · P 예측 · R 재접속 · ESC",
                17, new Color(0.55f, 0.60f, 0.75f),
                new Vector2(0.5f, 0), new Vector2(0.5f, 0), new Vector2(0.5f, 0),
                new Vector2(0, 18), new Vector2(1240, 30), TextAnchor.MiddleCenter);

            _chatLogText = UIBuilder.CreateText(root, "ChatLog", "", 17, new Color(0.75f, 0.80f, 0.92f),
                new Vector2(0, 0), new Vector2(0, 0), new Vector2(0, 0),
                new Vector2(24, 46), new Vector2(640, 90), TextAnchor.LowerLeft);

            // 결과 · 대기 패널
            Image panel = UIBuilder.CreatePanel(root, "ResultPanel", new Color(0.05f, 0.06f, 0.14f, 0.92f),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                Vector2.zero, new Vector2(640, 440));
            _resultPanel = panel.gameObject;

            _resultText = UIBuilder.CreateText(_resultPanel.transform, "ResultText", "", 34, Color.white,
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0, 30), new Vector2(600, 340), TextAnchor.MiddleCenter, FontStyle.Bold);
            _resultText.supportRichText = true;

            _resultHint = UIBuilder.CreateText(_resultPanel.transform, "ResultHint", "", 22, new Color(0.60f, 0.65f, 0.80f),
                new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f), new Vector2(0.5f, 0.5f),
                new Vector2(0, -185), new Vector2(600, 40), TextAnchor.MiddleCenter);

            _resultPanel.SetActive(false);
        }
    }
}
