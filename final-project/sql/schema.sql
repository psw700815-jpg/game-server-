-- ════════════════════════════════════════════════════════════
--  배틀아레나 — 코어 디펜스 (협동)  ·  기말 프로젝트 DB
--
--  MySQL Workbench 에서 root 로 접속한 뒤 이 파일을 처음부터 끝까지 실행합니다.
--  다시 실행하면 처음 상태(샘플 데이터만 있는 상태)로 돌아갑니다.
--
--  실행 순서
--    1) sql/schema.sql    ← 이 파일 (DB · 테이블 · 샘플 데이터)
--    2) sql/account.sql   ← 게임 서버 전용 계정 (비밀번호가 들어 있어 압축 파일에만 있음)
--                          GitHub 에는 account.sample.sql (비밀번호 자리만 비워 둔 것) 만 올립니다.
--
--  만드는 것
--    데이터베이스  battlearena_final
--    테이블 3개    players · matches · match_results   (7주차 ERD 그대로 · 협동 게임에 맞게 컬럼 추가)
--
--  저장 흐름 (8주차 트랜잭션 · 저장 큐)
--    게임 1판이 끝나면  matches 1줄  +  match_results 참가자 수만큼  +  players 통계 UPDATE
--    세 가지를 트랜잭션 하나로 묶어서 저장합니다 (MatchRepository.SaveAsync).
-- ════════════════════════════════════════════════════════════

-- 한글 닉네임이 깨지지 않게 (명령줄 mysql 로 실행할 때도 UTF-8 로 보냄)
SET NAMES utf8mb4;

DROP DATABASE IF EXISTS battlearena_final;
CREATE DATABASE battlearena_final CHARACTER SET utf8mb4 COLLATE utf8mb4_0900_ai_ci;
USE battlearena_final;


-- ── 1. 플레이어 ─────────────────────────────────────────────
--   닉네임으로 로그인합니다. 처음 보는 닉네임이면 INSERT (1062 중복이면 다시 SELECT).
--   best_score · best_wave · total_* · wins 는 랭킹 · 접속 인사말용으로 일부러 저장합니다.
--   게임 결과를 저장하는 같은 트랜잭션 안에서 함께 고칩니다.
CREATE TABLE players (
    id             INT          AUTO_INCREMENT PRIMARY KEY,
    nickname       VARCHAR(20)  NOT NULL UNIQUE,
    best_score     INT          NOT NULL DEFAULT 0,     -- 한 판 최고 점수
    best_wave      INT          NOT NULL DEFAULT 0,     -- 가장 멀리 간 웨이브
    total_score    BIGINT       NOT NULL DEFAULT 0,
    total_kills    INT          NOT NULL DEFAULT 0,     -- 누적 처치 (Redis ba:final:kills 원본)
    games_played   INT          NOT NULL DEFAULT 0,
    wins           INT          NOT NULL DEFAULT 0,     -- 코어를 지켜 낸 판 수
    created_at     DATETIME     NOT NULL DEFAULT CURRENT_TIMESTAMP,
    last_login_at  DATETIME     NULL,
    -- 9주차 : 랭킹 쿼리 ORDER BY best_score DESC, id 전용 인덱스 (Using filesort 없애기)
    INDEX idx_rank (best_score DESC, id)
);


-- ── 2. 게임(판) ─────────────────────────────────────────────
--   협동 게임이라 "판 전체의 결과" 가 따로 있습니다 : 이겼나 졌나 · 몇 웨이브까지 · 코어 HP
CREATE TABLE matches (
    id            BIGINT       AUTO_INCREMENT PRIMARY KEY,
    started_at    DATETIME     NOT NULL,
    ended_at      DATETIME     NULL,
    result        VARCHAR(10)  NOT NULL DEFAULT 'LOSE',   -- 'WIN' / 'LOSE'
    wave_reached  INT          NOT NULL DEFAULT 0,
    core_hp       INT          NOT NULL DEFAULT 0,        -- 끝났을 때 남은 코어 HP
    player_count  INT          NOT NULL DEFAULT 0
);


-- ── 3. 게임 결과 (players ↔ matches 의 N:M 연결) ────────────
--   한 판에 여러 명 · 한 명이 여러 판  →  (match_id, player_id) 복합 기본키
--   kills · revives · downs : 협동 기여도 (처치 · 동료 부활 · 쓰러짐)
CREATE TABLE match_results (
    match_id   BIGINT  NOT NULL,
    player_id  INT     NOT NULL,
    score      INT     NOT NULL,
    ranking    INT     NOT NULL,      -- 판 안에서 점수 순위 (기여도 순위)
    kills      INT     NOT NULL DEFAULT 0,
    revives    INT     NOT NULL DEFAULT 0,
    downs      INT     NOT NULL DEFAULT 0,
    PRIMARY KEY (match_id, player_id),
    FOREIGN KEY (match_id)  REFERENCES matches(id),
    FOREIGN KEY (player_id) REFERENCES players(id)
);


-- ── 4. 샘플 데이터 (랭킹이 비어 보이지 않게) ────────────────
--   박민수는 가입만 하고 한 판도 안 한 사람입니다 (랭킹에 안 나옴 : games_played = 0).
INSERT INTO players (nickname, best_score, best_wave, total_score, total_kills, games_played, wins, created_at, last_login_at) VALUES
    ('홍길동', 245, 5, 410, 21, 2, 1, '2026-12-01 19:00:00', '2026-12-08 20:00:00'),
    ('김철수', 180, 5, 260, 14, 2, 1, '2026-12-01 19:05:00', '2026-12-08 20:01:00'),
    ('이영희', 150, 3, 150,  9, 1, 0, '2026-12-02 10:00:00', '2026-12-08 20:02:00'),
    ('박민수',   0, 0,   0,  0, 0, 0, '2026-12-04 22:00:00', NULL),
    ('최강자', 320, 5, 320, 25, 1, 1, '2026-12-05 21:00:00', '2026-12-08 21:00:00');

INSERT INTO matches (started_at, ended_at, result, wave_reached, core_hp, player_count) VALUES
    ('2026-12-08 20:05:00', '2026-12-08 20:09:10', 'LOSE', 3,  0, 3),
    ('2026-12-08 20:12:00', '2026-12-08 20:18:40', 'WIN',  5,  7, 2),
    ('2026-12-08 21:05:00', '2026-12-08 21:11:30', 'WIN',  5, 12, 1);

INSERT INTO match_results (match_id, player_id, score, ranking, kills, revives, downs) VALUES
    (1, 1, 165, 1,  8, 1, 1),
    (1, 3, 150, 2,  9, 0, 1),
    (1, 2,  80, 3,  4, 1, 2),
    (2, 1, 245, 1, 13, 0, 0),
    (2, 2, 180, 2, 10, 2, 1),
    (3, 5, 320, 1, 25, 0, 0);


-- 확인
SELECT nickname, best_score, best_wave, games_played, wins
FROM players WHERE games_played > 0
ORDER BY best_score DESC, id;
