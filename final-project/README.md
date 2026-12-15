# 배틀아레나 — 코어 디펜스 (협동)

**게임 서버 프로그래밍 기말 프로젝트 (TICKET-100)** · 22220311 박성원

- GitHub : https://github.com/psw700815-jpg/game-server-  (이 폴더 : `final-project/`)
- 게임 설계 (7주차) : 저장소 맨 위 README — https://github.com/psw700815-jpg/game-server-/blob/main/README.md — 2~4인 협동 탑다운 슈터 · 웨이브 생존 · 코어 방어
- AI 사용 기록 : [`prompts.md`](prompts.md)

10주차까지 만든 배틀아레나를 **처음부터 새로 짜지 않고** 내 게임으로 바꿨습니다.
아이템 줍기 경쟁 게임 → **2~4명이 맵 가운데 코어를 웨이브 5개 동안 함께 지키는 협동 게임**.

---

## 1. 게임 소개

| 항목 | 내용 |
|---|---|
| 인원 | 2~4명 협동 (혼자도 가능). 서버는 코어 옆 시작 자리 8칸만큼 **최대 8명** 까지 받고 9번째는 거부. 게임 중간에 들어와도 바로 참가 |
| 목표 | 맵(20x12) 가운데 **코어(2x2 · HP 30)** 를 웨이브 5개 동안 지키기 |
| 적 | 슬라임(HP 2 · 보통) · 러너(HP 1 · 빠름 · 2웨이브부터) · 브루트(HP 6 · 느림 · 코어 -3 · 3웨이브부터) |
| 공격 | 8방향 사격. 총알·명중·처치는 **전부 서버가 판정** |
| 협동 | 적과 부딪히면 HP -1 → HP 0 이면 **쓰러짐**. 동료가 **옆 칸에 3초** 서 있으면 부활 (부활시킨 사람 +15점) |
| 협동 콤보 | **2명 이상이 같은 적을 맞혀** 잡으면 맞힌 사람 모두 **+10점** · 그 자리에 **파워업** 이 떨어짐 (브루트를 잡아도 떨어짐) |
| 파워업 (자원 공유) | 그 칸에 들어가면 자동으로 주움 (한 번에 1개). **Q = 나에게(SELF)** 세게 · **E = 팀에게(TEAM)** 살아 있는 모두에게 조금씩 (나 말고 **실제로 효과를 받은** 사람 1명당 +5점 — HP 가 가득이거나 보호막이 3 이면 안 셈) |
| 승리 | 웨이브 5개를 모두 막으면 승리 (+50점씩) |
| 패배 | 코어 파괴 · 전원 쓰러짐 · 전원 퇴장 (모두 나간 판도 패배로 저장) |
| 중간 퇴장 · 재접속 | 나간 사람의 기록(점수 · 처치 · 쓰러짐)도 그 판 결과에 저장 (승리 수에는 안 셈 · 순위표에 `(나감)`). 같은 판에 다시 들어오면 **나가기 전 상태 그대로** (쓰러진 채 나갔으면 쓰러진 채 — R 재접속으로 부활할 수 없음) |
| 점수 | 처치 (슬라임 10 · 러너 15 · 브루트 40) · 협동 콤보 +10 · 웨이브 클리어 +20 · 부활 +15 · 팀에게 나눔 +5/명 (효과 있을 때) · 승리 +50 (끝까지 남은 사람) |

### 파워업 3종

| 파워업 | 바닥 표시 | Q 나에게 (SELF) | E 팀에게 (TEAM, 나 포함 살아 있는 전원) |
|---|---|---|---|
| 멀티샷 `MultiShot` | 주황 마름모 **M** | 10초 동안 3방향 발사 | 5초씩 |
| 보호막 `Shield` | 하늘 마름모 **S** | 2번 막음 (부딪혀도 HP 대신 보호막이 깎임 · 최대 3번까지 쌓임) | 1번씩 |
| 회복 `Heal` | 초록 마름모 **H** | HP +2 | HP +1씩 |

바닥에는 4개까지, 15초가 지나면 사라집니다. 쓰러진 동료는 TEAM 대상이 아닙니다 (부활부터).

### 조작 (Unity 클라이언트)

| 키 | 동작 |
|---|---|
| W A S D | 이동 (대각선 가능) |
| 방향키 | 그 방향으로 사격 (누르고 있으면 연사) |
| 스페이스 | 바라보는 방향으로 사격 |
| 마우스 왼쪽 | 커서 쪽으로 사격 (8방향) |
| Q | 들고 있는 파워업을 **나에게** (SELF) |
| E | 들고 있는 파워업을 **팀에게** 나눠 쓰기 (TEAM) |
| 1 · 2 · 3 | 빠른 채팅 (도와줘 · 코어 쪽 막아 줘 · 고마워) |
| P | 클라이언트 예측 끄기/켜기 |
| R | 재접속 |
| ESC | 종료 |

---

## 2. 폴더 구성

```
final-project/
├─ README.md                 이 파일
├─ prompts.md                AI 사용 기록
├─ BattleArena.sln           서버 + 봇 클라이언트 (Visual Studio)
├─ BattleArenaServer/        게임 서버 (.NET 8 콘솔)
│   ├─ dbsettings.json       DB 접속 정보 (★ 제출 압축 파일에만 있음 · GitHub 에는 없음)
│   └─ dbsettings.sample.json  견본 (비밀번호 자리만 비움)
├─ BotClient/                봇 클라이언트 (혼자 2인 협동 시험 · 치트 점검)
├─ BattleArenaClient/        Unity 클라이언트 (Unity 6000.0.23f1)
└─ sql/
    ├─ schema.sql            DB · 테이블 · 샘플 데이터       ← 1번으로 실행
    ├─ account.sql           게임 서버 전용 계정 (★ 압축 파일에만 있음)  ← 2번으로 실행
    └─ account.sample.sql    계정 견본 (GitHub 용, 비밀번호 자리만 비움)
```

비밀번호가 든 `dbsettings.json` · `sql/account.sql` 은 GitHub 에 올리지 않고 (`.gitignore`) 제출 압축 파일에만 넣었습니다.

---

## 3. DB

전부 **내 PC(localhost)** 기준입니다. 다른 경로·다른 비밀번호에 묶여 있지 않습니다.

| DB | 주소 | 이름 | 내용 |
|---|---|---|---|
| MySQL | `localhost:3306` | DB **`battlearena_final`** · 계정 **`ba_final`** (SELECT · INSERT · UPDATE 만) | `players` · `matches` · `match_results` |
| Redis | `127.0.0.1:6379` | 키 **`ba:final:best`** (최고 점수 Sorted Set) · **`ba:final:kills`** (누적 처치 Sorted Set) | 실시간 랭킹 (MySQL 의 복사본) |
| MongoDB | `127.0.0.1:27017` | DB **`battlearena_final`** · 컬렉션 **`match_logs`** | 게임 1판 = 문서 1개 (참가자 · 사건 목록) |

- 테이블 만드는 SQL : **`sql/schema.sql`** (테이블 3개 + 샘플 데이터 + `idx_rank` 인덱스)
- 서버 계정 SQL : **`sql/account.sql`** (압축 파일) / `sql/account.sample.sql` (GitHub)
- 접속 정보 : **`BattleArenaServer/dbsettings.json`** — 비밀번호는 `account.sql` 과 같은 값
- Redis 랭킹은 서버가 켜질 때 비어 있으면 MySQL 에서 자동으로 채웁니다 (`rebuild` 명령으로 다시 채우기).
- MongoDB 컬렉션 · 인덱스(`uq_match_id` · `ix_player_recent`)는 서버가 처음 켜질 때 자동으로 만듭니다.

### MySQL 테이블 (7주차 ERD 그대로 · 협동 게임에 맞게 컬럼 추가)

| 테이블 | 주요 컬럼 |
|---|---|
| `players` | id · nickname(UNIQUE) · best_score · **best_wave** · total_score · **total_kills** · games_played · **wins** · created_at · last_login_at · `idx_rank (best_score DESC, id)` |
| `matches` | id · started_at · ended_at · **result**(WIN/LOSE) · **wave_reached** · **core_hp** · **player_count** |
| `match_results` | (match_id, player_id) 복합 PK · score · ranking · **kills** · **revives** · **downs** · FK 2개 |

---

## 4. 실행 순서 (교수님 확인 순서 그대로)

### ① DB 3개 켜기
- MySQL 8 (서비스 `MySQL80` 또는 `MySQL84`) · Redis (`redis-server`) · MongoDB (`mongod`) — 모두 기본 포트

### ② DB 만들기 (MySQL Workbench 에서 root 로 접속)
1. `sql/schema.sql` 을 열어 전체 실행 → `battlearena_final` DB · 테이블 3개 · 샘플 데이터
2. `sql/account.sql` 을 열어 전체 실행 → 게임 서버 전용 계정 `ba_final`

명령줄로 할 때 (cmd · PowerShell 모두, `final-project` 폴더에서) : `mysql -u root -p -e "source sql/schema.sql"` → `mysql -u root -p -e "source sql/account.sql"`
(`mysql` 이 PATH 에 없으면 `"C:\Program Files\MySQL\MySQL Server 8.0\bin\mysql.exe"` 처럼 전체 경로로. PowerShell 은 `<` 를 지원하지 않아서 `source` 를 씁니다)

### ③ 서버 실행
- Visual Studio 로 `BattleArena.sln` 열기 → 시작 프로젝트 `BattleArenaServer` → 실행 (F5)
- 또는 명령줄 : `cd BattleArenaServer` → `dotnet run`
- 실행 옵션(아래 표)을 줄 때 : 명령줄은 `dotnet run -- --waves 2` · Visual Studio 는 `BattleArenaServer` 프로젝트 속성 → **디버그** → **일반** → "디버그 시작 프로필 UI 열기" → **명령줄 인수** 에 `--waves 2`
- 콘솔에 `[DB] 연결 성공` · `[Redis] 연결 성공` · `[Mongo] 연결 성공` 이 나오면 준비 끝

### ④ 클라이언트 2개 접속해서 플레이
- Unity Hub → **Add project from disk** → `BattleArenaClient` 폴더 (Unity **6000.0.23f1**) → `Assets/Scenes/Main` → **Play**
  (씬이 비어 있어도 `Bootstrap` 이 GameManager 를 자동으로 만듭니다)
- 두 번째 클라이언트는 셋 중 하나
  1. **File → Build Profiles → Windows → Build** 한 exe 를 실행 (여러 개 띄울 때 `BattleArena.exe -nick 철수`)
  2. 봇 동료 : `dotnet run --project BotClient -- --bots 1` (봇 1명이 같이 싸우고, 쓰러지면 살리러 오고, 파워업도 주워서 씀)
  3. 봇끼리만 : `dotnet run --project BotClient` (봇 2명이 한 판을 끝까지 플레이)
- 게임 1판이 끝나면 MySQL · Redis · MongoDB 에 저장되고, 서버 콘솔에서 확인할 수 있습니다.

### 서버 콘솔 명령 (빈 줄 Enter · 모르는 명령 → 명령 목록)

| 명령 | 내용 | DB |
|---|---|---|
| `rank` | 최고 점수 TOP 10 · 누적 처치 TOP 5 | Redis |
| `rankdb` | 랭킹 TOP 10 (최고 웨이브 · 판 수 · 승리 수, 한 판 이상 한 사람만) | MySQL |
| `rebuild` | Redis 랭킹을 MySQL 로 다시 채우기 | MySQL → Redis |
| `who` | 지금 접속자 (위치 · HP · 처치 · 보유 파워업 · 보호막) | — |
| `log 닉네임` | 그 사람의 최근 게임 5개 | MongoDB |
| `replay 판번호` | 그 게임에 일어난 일 (웨이브 · 처치 · 협동 콤보 · 파워업 떨어짐/획득/사용 · 보호막 · 쓰러짐 · 부활 · 코어 피격 · 나감/다시 들어옴) | MongoDB |

**판번호** = 게임이 끝날 때 서버 콘솔에 찍히는 `[저장] N번째 게임 (...) → matches.id 4` 의 **matches.id** 입니다. 샘플 데이터 3판이 있어서 첫 게임은 4번입니다 ("N번째 게임" 은 서버를 켠 뒤 몇 번째 판인지라 다릅니다).

### 서버 실행 옵션

| 옵션 | 내용 |
|---|---|
| `--waves 2` | 웨이브 2개로 끝 (저장 · 랭킹을 빨리 확인할 때) |
| `--nodefense` | 입력 줄 상한 · 걸음/사격 쿨타임 · 동시 총알 상한을 끔 (치트가 뚫리는 것 시연) |
| `--slowdb` | 저장을 틱 안에서 기다림 (저장 큐가 왜 필요한지 시연) |
| `--unsafesql` | 로그인 SQL 을 문자열로 붙임 (SQL 인젝션 시연) |

### 치트 점검 (서버 권위 확인)

`dotnet run --project BotClient -- --cheat`

| # | 공격 | 막는 곳 | 결과 |
|---|---|---|---|
| 1 | MOVE 에 DX=20 (순간이동) | `GameLoop.IntakeInputs` ③ 한 칸 · 8방향 | 차단 |
| 2 | 남의 PlayerId 로 MOVE | `IntakeInputs` ② 처음 등록한 UDP 주소만 | 차단 |
| 3 | MOVE 를 600ms 동안 200개 (속도핵) | 입력 줄 5개 + 4틱에 한 걸음 (`StepPlayers`) | 차단 (6칸 · 정상 5칸) |
| 4 | FIRE 를 초당 100번 (연사핵) | `HandleFire` 사격 쿨타임 + 동시 총알 4발 | 차단 (6발) |
| 5 | FIRE 에 DX=5 | `IntakeInputs` ③ | 차단 |
| 6 | 닉네임 `' OR 1=1 #` (SQL 인젝션) | `PlayerRepository` 파라미터 `@nick` | 차단 |
| 7 | 파워업 없이 USE 20번 (없는 아이템 쓰기) | `HandleUse` 서버의 보유 기록(`HeldItem`)만 믿음 | 차단 (보호막 0 · 멀티샷 0초) |

파워업 **줍기** 는 요청 패킷이 없습니다. 서버가 계산한 내 칸에 아이템이 있을 때만 서버가 주워 주므로 "멀리서 주웠다" 는 치트가 생길 자리가 없습니다.

서버를 `--nodefense` 로 켜면 3번(19칸) · 4번(84발)이 **뚫림** 으로 바뀝니다.

### 문제가 생기면

| 증상 | 확인할 것 |
|---|---|
| `[DB] 1045` | `dbsettings.json` 비밀번호 ↔ `sql/account.sql` 비밀번호 |
| `[DB] 1049` | `sql/schema.sql` 을 먼저 실행했는지 |
| `[DB] 1042` | MySQL 서비스가 켜져 있는지 |
| `[Redis] 연결 실패` · `[Mongo] 연결 실패` | 서버를 켜기 전에 `redis-server` · `mongod` 실행. DB 가 없어도 게임은 되고 저장만 건너뜁니다 |
| `[로그] ... 11000` · `rank` 가 MySQL 과 다름 | `schema.sql` 을 **다시** 실행하면 MySQL 만 처음으로 돌아갑니다. ① MongoDB 로그 비우기 : `mongosh` → `use battlearena_final` → `db.match_logs.drop()` (또는 MongoDB Compass 에서 `match_logs` 삭제) ② 서버 콘솔에 `rebuild` (Redis 랭킹을 새 MySQL 기준으로 다시 채움). 처음 한 번 실행할 때는 필요 없습니다 |
| 같은 닉네임 거부 | 같은 이름으로 두 번 접속하면 두 번째는 서버가 거부합니다 (exe 는 `-nick 이름`). R 재접속은 예전 접속이 끊길 때까지 1초 기다려 주므로 거부되지 않습니다 |
| "자리가 다 찼습니다" | 이미 8명이 접속해 있음 (봇 · 치트 점검 접속도 1명으로 셈) |
| 치트 점검 뒤 계정 3개 | `--cheat` 가 만든 `피해자` · `공격자` · `' OR 1=1 #` 계정이 `players` 에 남습니다 (판을 안 해서 랭킹에는 안 나옴) |

---

## 5. 배운 것이 어디에 쓰였나

| # | 배운 것 (주차) | 이 프로젝트에서 | 파일 |
|---|---|---|---|
| 1 | **TCP · 길이 프리픽스 패킷 · 비동기 다중 접속** (3~4주차) | 로그인 · 채팅 · 게임 시작/끝 · 웨이브 · 사건 알림을 `[길이 4바이트][JSON]` 으로. 접속마다 `async` 세션, `_ =` 로 맡겨 두기, 세션별 송신 잠금(`SemaphoreSlim`) | `PacketHelper.cs` · `GameServer.StartAsync` · `ClientSession.RunAsync / SendAsync` · 클라 `NetworkClient.cs` |
| 2 | **UDP 동기화 · 보간** (5주차) | 매 틱(30fps) `STATE` · `GAME` · `ENEMIES` · `BULLETS` · `ITEMS` 전송. 클라는 최신 것만 쓰고 `Lerp` 로 부드럽게 | `UdpServer.cs` · `GameLoop.BroadcastAsync` · 클라 `UdpNetworkClient.cs` · `GameManager.Animate` |
| 3 | **서버 권위 · 틱 루프 · 치트 방어 · 클라 예측** (6주차) | 클라는 방향 · 의도만 보냄 (MOVE · FIRE · USE). 이동 · 총알 · 명중 · 적 · HP · 부활 · 협동 콤보 · 파워업 줍기/효과 · 승패를 서버 틱 루프가 계산. 주소 등록 · 번호 검사 · 입력 줄 5개 · 걸음/사격 쿨타임 · 동시 총알 4발 · 보유하지 않은 파워업 거부. 클라 예측 + 보정(코어 칸 규칙까지 서버와 같게) | `GameLoop.cs` (`IntakeInputs` · `HandleFire` · `HandleUse` · `StepPlayers` · `ResolveBulletHits` · `GiveComboBonus` · `UpdateItems` · `UpdateRevives` · `CheckEnd`) · 클라 `GameManager.HandleMove / ReconcileLocal` · `BotClient --cheat` |
| 4 | **MySQL 설계 · C# 연동 · 트랜잭션 · 저장 큐** (7~8주차) | ERD 의 3테이블에 협동 기록 컬럼 추가. 로그인 SELECT/INSERT (1062 처리 · 파라미터), 게임 1판 = `matches` + `match_results` + `players` 통계를 **트랜잭션 하나로**. 틱이 멈추지 않게 `Channel` 저장 큐 (실패하면 최대 3번까지 시도). 중간에 나간 사람 · 모두 나간 판도 저장 (이번 판 명단 `RoundStat`). 최소 권한 계정 | `sql/schema.sql` · `Db/PlayerRepository.cs` · `Db/MatchRepository.SaveAsync` · `Db/SaveQueue.cs` · `sql/account.sql` |
| 5 | **Redis 랭킹 · 캐시** (10주차 강의 · W9 실습) | 최고 점수 `ZSCORE` 로 비교 → 새 기록일 때만 `ZADD` · 누적 처치 `ZINCRBY` · `ZREVRANGE` TOP 10 · `ZREVRANK` 내 순위. MySQL 이 원본, Redis 는 복사본 (원본 저장 → 복사본 순서, 비면 `RebuildAsync`) | `Cache/RankingCache.cs` · `SaveQueue.UpdateRankingAsync` · 접속 인사말 순위 |
| 6 | **MongoDB 판 로그** (11주차 강의 · W10 실습) | 게임 1판 = 문서 1개 (참가자 배열 + 사건 배열 : wave_start · wave_clear · kill · combo · drop · pickup · use(SELF/TEAM) · block · core_hit · down · revive · join · leave · rejoin · win/lose). `match_id` 로 MySQL `matches.id` 와 연결, 유니크 인덱스(11000) · 최근 판 인덱스 | `Mongo/MatchLog.cs` · `Mongo/MatchLogRepository.cs` · `GameServer.PrintReplayAsync` · 접속 인사말 "지난 게임" |

> 주차는 강의 자료 기준입니다. 코드 주석의 `[9주차 TODO]` · `[10주차]` 는 실습 폴더 번호(`W9_Student` = Redis, `W10` = MongoDB)를 따른 것입니다.

### 7주차 설계 → 이번 구현

| 설계 (저장소 README) | 구현 | 비고 |
|---|---|---|
| `C2S_LOGIN_REQUEST` / `S2C_LOGIN_RESULT` | TCP `1 LOGIN` / `11 WELCOME` | 닉네임 로그인 (비밀번호 · 해시는 수업 범위 밖) |
| `C2S_MOVE_REQUEST` | UDP `MOVE\|id\|seq\|dx\|dy` | 방향만 · 서버가 위치 계산 |
| `C2S_ATTACK_REQUEST` | UDP `FIRE\|id\|seq\|dx\|dy` | 쿨타임 · 동시 총알 · 명중은 서버 |
| `C2S_REVIVE_REQUEST` | 위치로 서버가 판정 (요청 패킷 없음) | 옆 칸 3초 · 떠나면 게이지 감소 |
| `C2S_ITEM_PICKUP_REQUEST` | 위치로 서버가 판정 (요청 패킷 없음) | 서버가 계산한 칸 = 아이템 칸일 때만 · 손이 비어 있을 때만 |
| `C2S_ITEM_USE_REQUEST` (`SELF` / `TEAM`) | UDP `USE\|id\|seq\|mode\|0` (mode 0 SELF · 1 TEAM) | 보유 여부 · 게임 중 · 쓰러짐을 서버가 검사 |
| 협동 콤보 보너스 (추가 점수 · 아이템 드롭) | `Enemy.Hitters` 로 맞힌 사람 기록 → `GiveComboBonus` | +10점씩 + 파워업 드롭 · MongoDB `combo` 사건 |
| 자원 공유 (`MultiShot` · `Shield` · `Heal`) | `HandleUse` | SELF 는 세게 · TEAM 은 모두에게 조금씩 + 나눔 점수 |
| `S2C_WORLD_STATE` | UDP `STATE` · `GAME` · `ENEMIES` · `BULLETS` · `ITEMS` | 코어 HP · 웨이브 · 남은 적 · 보유 파워업 · 보호막 포함 |
| `S2C_COMBAT_EVENT` · `S2C_REVIVE_EVENT` · `S2C_ITEM_PICKUP_RESULT` · `S2C_ITEM_USE_RESULT` | TCP `51 EVENT` (kill · combo · pickup · use_self · use_team · down · revive · core) · `50 WAVE` | 놓치면 안 되는 알림은 TCP. **성공만 알림** — 설계와 달리 실패 결과 코드는 보내지 않고 서버가 조용히 버리며 횟수만 셈 (`아이템 없이 사용 N`). 클라는 들고 있는 게 없으면 먼저 막고 채팅에 알려 줌 |
| `S2C_GAME_RESULT` | TCP `41 ROUND_END` (승패 · 사유 · 웨이브 · 순위) | 설계의 "생존 시간" 은 `Reason` 끝에 `0분 48초` 로 붙임 (결과 화면에 보임). DB 에는 `matches.started_at` · `ended_at` |
| 세션 재연결 · 현재 게임 상태 동기화 | R = 새 접속 → 같은 판이면 이번 판 명단(`RoundStat`)에서 나가기 전 상태로 되돌림 | 설계에서 "조정할 예정" 이던 부분. 위치 · HP · 쓰러짐 · 점수 · 보유 파워업 · 보호막을 되돌림 (재접속 토큰은 없음) |
| 무기 번호 · 탄약 검사 | 하지 않음 | 무기 1종 · 탄약 없음. 대신 사격 쿨타임 · 동시 총알 4발로 연사 제한 |
| 방 관리 · 역할 분화(탱커 · 딜러 · 힐러) · 스킬 | 이번에는 하지 않음 | 방/매칭은 수업 범위 밖 · 한 서버 = 한 판 · 역할은 대기실(방) 이 있어야 고를 수 있어서 같이 뺐음 |

### 12/04 DB 저장 데이터 목록 → 이번에 한 것 · 뺀 것

저장소 맨 위 README 의 "DB별 저장 데이터 목록" 중 기말 범위("핵심만")에서 한 것과 뺀 것입니다.

| DB | 이번에 한 것 | 뺀 것 (이유) |
|---|---|---|
| Redis | 실시간 랭킹 2개 (최고 점수 `ba:final:best` · 누적 처치 `ba:final:kills`) | 접속 세션 · 방 목록 · 대기실 · 친구 접속/초대 · 로그인 실패 횟수 (방 · 비밀번호 로그인이 없음) · 진행 중 게임 요약 · 부활 진행 (한 서버 = 한 판이라 서버 메모리의 판 명단 `RoundStat` 으로 대신) · 최장 생존 · 역할별 순위 |
| MongoDB | `match_logs` 문서 하나에 : 게임 결과(승패 · 도달 웨이브 · 코어 HP · 참가자별 점수/처치/부활/쓰러짐/나감) · 웨이브 시작/클리어 · 처치 · 협동 콤보 · 파워업 떨어짐/획득/사용(SELF·TEAM) · 보호막 · 쓰러짐 · 부활 · 코어 피격 · 나감/다시 들어옴 | 준 피해 · 받은 피해 · 회복량 · 접속 로그(IP · 버전) · 검증 실패 로그(서버 콘솔 `[통계]` 의 거부 · 폐기 · 차단 숫자로만) · 플레이어 설정 |
| MySQL | 계정(닉네임) · 누적 기록(판 수 · 승리 · 최고 점수 · 최고 웨이브 · 누적 처치 · 총점) · 게임 결과(`matches` · `match_results`) | 비밀번호 · 레벨/경험치 · 역할 · 재화/보유 아이템 · 보상 지급 · 친구 · 시즌 랭킹 · 제재 (기말 범위 밖) |

---

## 6. 패킷 정리

### TCP (길이 4바이트 + JSON, `Type` 번호)

| Type | 방향 | 이름 | 내용 |
|---|---|---|---|
| 1 | C→S | LOGIN | `Nickname` |
| 2 | C→S | CHAT | `Message` (100자) |
| 11 | S→C | WELCOME | `PlayerId` · `Nickname` · `Message`(최고 기록 · 순위 · 지난 게임) |
| 12 | S→C | CHAT_ECHO | 채팅 · 서버 알림(랭킹) |
| 20 / 21 | S→C | PLAYER_IN / OUT | 입장 · 퇴장 |
| 31 | S→C | SCORE | `id,닉네임,점수\|...` |
| 40 | S→C | ROUND_START | `RoundNo` · `WaveCount` · `CoreMaxHp` |
| 41 | S→C | ROUND_END | `Result` · `Reason` · `Wave` · `Board`(순위,닉,점수,처치,부활) · `NextInSec` |
| 50 | S→C | WAVE | `Kind`(ready · start · clear) · `Wave` · `Message` |
| 51 | S→C | EVENT | `Kind`(kill · combo · pickup · use_self · use_team · down · revive · core) · `PlayerId` · `Nickname` · `Message` |

### UDP (문자열, 30fps)

| 방향 | 형식 |
|---|---|
| C→S | `MOVE\|id\|seq\|dx\|dy` · `FIRE\|id\|seq\|dx\|dy` (dx, dy ∈ -1 · 0 · 1) · `USE\|id\|seq\|mode\|0` (mode 0 SELF · 1 TEAM) |
| S→C | `STATE\|ack\|id,닉,x,y,hp,쓰러짐,부활%,점수,보유파워업,보호막,멀티샷초\|...` (보유 -1 없음 · 0 멀티샷 · 1 보호막 · 2 회복) |
| S→C | `GAME\|단계\|웨이브\|총웨이브\|코어HP\|코어최대\|남은적\|남은초` (단계 0 대기 · 1 준비 · 2 전투 · 3 결과) |
| S→C | `ENEMIES\|id,x,y,종류,hp\|...` · `BULLETS\|id,x,y,쏜사람\|...` · `ITEMS\|id,x,y,종류\|...` |

---

## 7. 확인한 것

이 컨테이너(Linux · MySQL 8.0 · Redis · MongoDB 8.0 · .NET 8)에서 봇 클라이언트로 확인했습니다.

- 봇 2명 · 웨이브 5개 : 처치 · 코어 피격 · 웨이브 클리어 · 승리/패배 → MySQL 트랜잭션 저장 · Redis 순위 · MongoDB 사건 로그
- `--kamikaze` (봇 하나가 일부러 부딪힘) : 쓰러짐 → 다른 봇이 옆에서 부활 → `match_results.revives` · `downs` 저장
- 혼자 쓰러짐 → "모두 쓰러졌습니다" 패배 · 중간 참가 · 중간 퇴장
- 봇 3명 · 웨이브 3개 : 협동 콤보 19번 · 파워업 획득 18번 · SELF 10번 · TEAM 8번 → MongoDB `replay` 에 콤보 · 떨어짐 · 획득 · 사용 기록
- 봇 2명 · 웨이브 5개 (파워업 포함) : 승리 · 코어 HP 7/30 남음 (너무 쉽지 않은지 확인)
- 치트 점검 7가지 : 방어 켬 7/7 차단 · `--nodefense` 에서 속도핵 · 연사핵 뚫림
- Unity 클라이언트 스크립트 : Unity 참조 DLL 로 컴파일 확인 + Unity 없이 스크립트를 그대로 돌리는 시험 실행기로 실제 서버에 붙여 봇 2명과 플레이 (예외 0개 · 서버 미연결 → R 재접속 · Q/E 파워업 · 결과 화면 · 다음 게임). Unity 6000.0.23f1 에디터에서 보이는 실제 글꼴 · 색은 Unity 에서 확인

제출 전 점검(12/15)에서 고친 뒤 다시 확인한 것

- 쓰러진 채로 접속을 끊고 곧바로(0초 · 0.3초 뒤) 다시 접속 → **쓰러진 채 · 같은 점수** 로 돌아옴 (전에는 HP 3 · 무적으로 살아났음)
- 같은 이름이 살아 있는데 또 로그인 → 1초 기다린 뒤 "이미 접속 중" 으로 거부 (첫 사람은 그대로)
- 그 사람이 아주 나간 뒤 봇이 승리 → `match_results` 에 나간 사람 줄도 저장 · 그 사람 `wins` 0 · Redis 랭킹 반영 · `replay` 에 나감 · 다시 들어옴 · `(나감)`
- 혼자 하다 나감 → "모두 나갔습니다" 패배로 `matches` · `match_results` 저장
- 8명 접속 뒤 9번째 → "자리가 다 찼습니다" 로 거부 (다른 사람에게 "나갔습니다" 알림 없음)
- 로그인 안 한 접속의 채팅 → 아무에게도 안 감 · `<color=red>안녕</color>` → `안녕` · 0.3초 안에 두 번 → 두 번째 버림
- 봇 3명 · 웨이브 3개 : 승리 · 협동 콤보 17번 · 획득 17번 · SELF 11번 · TEAM 6번 · 치트 점검 7/7 차단
- 시험 실행기 + 봇 2명 : 예외 0개 · 이름표가 몸과 어긋난 프레임 0 / 7176 · 결과 화면에 버틴 시간 표시
