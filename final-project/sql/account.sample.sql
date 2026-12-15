-- ════════════════════════════════════════════════════════════
--  게임 서버 전용 계정 — 견본 (GitHub 용)
--
--  진짜 비밀번호가 든 sql/account.sql 은 GitHub 에 올리지 않고 제출 압축 파일에만 넣습니다.
--  이 견본으로 직접 만들 때는
--    1) 이 파일을 account.sql 로 복사
--    2) '여기에_비밀번호' 를 원하는 비밀번호로 바꾸기
--    3) BattleArenaServer/dbsettings.json 의 Password= 도 같은 값으로 맞추기
--
--  root 를 쓰지 않고 필요한 권한만 줍니다 (8주차 최소 권한)
--    SELECT · INSERT · UPDATE  만.  DELETE · DROP 은 없음
--    → 서버 코드가 뚫려도 테이블을 지우거나 기록을 삭제할 수 없습니다.
-- ════════════════════════════════════════════════════════════

SET NAMES utf8mb4;

DROP USER IF EXISTS 'ba_final'@'localhost';
CREATE USER 'ba_final'@'localhost' IDENTIFIED BY '여기에_비밀번호';
GRANT SELECT, INSERT, UPDATE ON battlearena_final.* TO 'ba_final'@'localhost';

SHOW GRANTS FOR 'ba_final'@'localhost';
