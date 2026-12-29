-- [Maintenance] 테이블 · 인덱스 다시 만들기 (빈 공간 정리)   (SQL Server: dbo.uspMaintIndex)
--   InnoDB 는 테이블이 곧 클러스터드 인덱스라 인덱스별 조각화율이 없다. 빈 공간 비율 = DATA_FREE / (데이터 + 인덱스 + DATA_FREE) 로 고르고 테이블째 다시 만든다.
--     p_online = TRUE  : ALTER TABLE ... ENGINE = InnoDB, ALGORITHM = INPLACE, LOCK = NONE  (전문 · 공간 인덱스가 있으면 할 수 없어 FORCE 로 — detail 에 표시)
--     p_online = FALSE : ALTER TABLE ... FORCE
--   테이블 크기만큼 여유 디스크가 필요하다. InnoDB 는 빈 익스텐트를 몇 MB 남겨 두므로 p_min_free_mb 보다 작으면 뺀다.
--   인자: NULL = 기본값 (현재 DB, 30%, 1000 페이지(16KB 기준), 10MB, 온라인)   오류: CF002 잘못된 인자
DROP PROCEDURE IF EXISTS usp_maint_index;

DELIMITER //
CREATE PROCEDURE usp_maint_index(
  IN p_databases           VARCHAR(2000),  -- 이름 · LIKE 패턴 · USER_DATABASES · -제외, 쉼표로 나열 (NULL = 현재 DB)
  IN p_fragmentation_high  DECIMAL(5,2),  -- 빈 공간이 이 비율(%) 이상 (NULL = 30)
  IN p_min_page_count      BIGINT,  -- 이보다 작은 테이블은 제외, 16KB 페이지 수 (NULL = 1000)
  IN p_min_free_mb         INT,  -- 빈 공간이 이보다 작으면 제외 (NULL = 10)
  IN p_table_filter        VARCHAR(200),     -- 'db.table' LIKE 패턴
  IN p_online              BOOLEAN,  -- 쓰기를 막지 않고 다시 만든다 (NULL = TRUE)
  IN p_execute             BOOLEAN,
  IN p_time_limit_minutes  INT
)
BEGIN
  DECLARE v_start   DATETIME(3) DEFAULT UTC_TIMESTAMP(3);
  DECLARE v_high    DECIMAL(5,2) DEFAULT COALESCE(p_fragmentation_high, 30);
  DECLARE v_expiry  BIGINT DEFAULT @@information_schema_stats_expiry;   -- 테이블 크기가 하루까지 캐시된다 → 지금 값으로 읽는다

  IF v_high NOT BETWEEN 0 AND 100 OR p_min_page_count < 0 OR p_min_free_mb < 0 THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '0 <= p_fragmentation_high <= 100, p_min_page_count >= 0, p_min_free_mb >= 0 이어야 합니다.', MYSQL_ERRNO = 50002;
  END IF;

  CALL usp_maint_database_list(p_databases, FALSE);
  CALL usp_maint_queue_create();

  SET SESSION information_schema_stats_expiry = 0;
  INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command)
  SELECT x.db, x.tbl, 'REBUILD', CONCAT('free ', x.pct, '% / ', ROUND(x.bytes / 1048576, 1), ' MB', IF(COALESCE(p_online, TRUE) AND x.no_online, ' / 전문 · 공간 인덱스가 있어 온라인으로 할 수 없음', '')),
         CONCAT('ALTER TABLE `', REPLACE(x.db, '`', '``'), '`.`', REPLACE(x.tbl, '`', '``'), '` ', IF(COALESCE(p_online, TRUE) AND NOT x.no_online, 'ENGINE = InnoDB, ALGORITHM = INPLACE, LOCK = NONE', 'FORCE'))
  FROM  (SELECT t.TABLE_SCHEMA AS db, t.TABLE_NAME AS tbl, t.DATA_LENGTH + t.INDEX_LENGTH AS bytes, t.DATA_FREE AS free_bytes,
                ROUND(100.0 * t.DATA_FREE / NULLIF(t.DATA_LENGTH + t.INDEX_LENGTH + t.DATA_FREE, 0), 1) AS pct,
                EXISTS (SELECT 1 FROM information_schema.STATISTICS AS s WHERE s.TABLE_SCHEMA = t.TABLE_SCHEMA AND s.TABLE_NAME = t.TABLE_NAME AND s.INDEX_TYPE IN ('FULLTEXT', 'SPATIAL')) AS no_online
         FROM   information_schema.TABLES AS t
         JOIN   tmp_maint_database AS d ON d.database_name = t.TABLE_SCHEMA AND NOT d.is_system
         WHERE  t.TABLE_TYPE = 'BASE TABLE' AND t.ENGINE = 'InnoDB' AND (p_table_filter IS NULL OR CONCAT(t.TABLE_SCHEMA, '.', t.TABLE_NAME) LIKE p_table_filter)) AS x
  WHERE  x.pct >= v_high AND x.bytes >= COALESCE(p_min_page_count, 1000) * 16384 AND x.free_bytes >= COALESCE(p_min_free_mb, 10) * 1048576
  ORDER  BY x.free_bytes DESC;
  SET SESSION information_schema_stats_expiry = v_expiry;

  CALL usp_maint_run_queue('usp_maint_index', p_execute, p_time_limit_minutes, v_start);
END//

DELIMITER ;