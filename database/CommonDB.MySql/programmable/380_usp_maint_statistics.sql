-- [Maintenance] 통계 갱신 (ANALYZE TABLE)   (SQL Server: dbo.uspMaintStatistics)
--   변경량이 임계치를 넘은 테이블만 고른다 (변경량 = 마지막 통계 계산 뒤 바뀐 행 수. 서버를 다시 켜면 0 부터).
--     p_modification_pct NULL : 변경 행 > SQRT(1000 * 행 수),   n : 변경 행 >= 행 수 * n / 100
--     p_stale_days = n        : 위와 별개로, 변경이 있고 n 일 넘게 갱신되지 않은 테이블도 포함
--   이름에 영문 · 숫자 · _ 밖의 글자가 있거나 파티션된 테이블은 변경량을 알 수 없어 p_stale_days 로만 고른다.
--   인자: NULL = 기본값 (현재 DB, p_min_rows 0)   오류: CF002 잘못된 인자
DROP PROCEDURE IF EXISTS usp_maint_statistics;

DELIMITER //
CREATE PROCEDURE usp_maint_statistics(
  IN p_databases           VARCHAR(2000),  -- 이름 · LIKE 패턴 · USER_DATABASES · -제외, 쉼표로 나열 (NULL = 현재 DB)
  IN p_modification_pct    DECIMAL(5,2),  -- 바뀐 행이 이 비율(%) 이상 (NULL = SQRT(1000 * 행 수) 초과)
  IN p_stale_days          INT,  -- 이 일수 넘게 갱신되지 않은 테이블도 (NULL = 안 봄)
  IN p_min_rows            BIGINT,  -- 이보다 작은 테이블은 제외 (NULL = 0)
  IN p_table_filter        VARCHAR(200),  -- 'db.table' LIKE 패턴 (NULL = 전부)
  IN p_execute             BOOLEAN,
  IN p_time_limit_minutes  INT
)
BEGIN
  DECLARE v_start  DATETIME(3) DEFAULT UTC_TIMESTAMP(3);

  IF p_modification_pct NOT BETWEEN 0 AND 100 OR p_stale_days < 0 THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = 'p_modification_pct 0~100, p_stale_days >= 0 이어야 합니다.', MYSQL_ERRNO = 50002;
  END IF;

  CALL usp_maint_database_list(p_databases, FALSE);
  CALL usp_maint_queue_create();

  INSERT INTO tmp_maint_queue (database_name, object_name, `action`, detail, command)
  SELECT x.db, x.tbl, 'ANALYZE', CONCAT(x.reason, ' / rows ', x.n_rows, ' / modified ', COALESCE(x.mods, '?'), ' / last ', COALESCE(x.last_update, 'never')),
         CONCAT('ANALYZE TABLE `', REPLACE(x.db, '`', '``'), '`.`', REPLACE(x.tbl, '`', '``'), '`')
  FROM  (SELECT y.*, CASE WHEN y.last_update IS NULL AND y.n_rows > 0 THEN 'never updated'
                          WHEN y.mods > 0 AND IF(p_modification_pct IS NULL, y.mods > SQRT(1000.0 * y.n_rows), y.mods >= y.n_rows * p_modification_pct / 100.0) THEN 'modified'
                          WHEN COALESCE(y.mods, 1) > 0 AND y.last_update < NOW() - INTERVAL p_stale_days DAY THEN 'stale' END AS reason
         FROM  (SELECT t.TABLE_SCHEMA AS db, t.TABLE_NAME AS tbl, COALESCE(m.NUM_ROWS, t.TABLE_ROWS, 0) AS n_rows, m.MODIFIED_COUNTER AS mods,
                       (SELECT MAX(s.last_update) FROM mysql.innodb_table_stats AS s
                        WHERE s.database_name = CONVERT(t.TABLE_SCHEMA USING utf8mb3) COLLATE utf8mb3_bin
                        AND  (s.table_name = CONVERT(t.TABLE_NAME USING utf8mb3) COLLATE utf8mb3_bin OR s.table_name LIKE CONCAT(REPLACE(CONVERT(t.TABLE_NAME USING utf8mb3) COLLATE utf8mb3_bin, '_', '\\_'), '#p#%'))) AS last_update
                FROM   information_schema.TABLES AS t
                JOIN   tmp_maint_database AS d ON d.database_name = t.TABLE_SCHEMA AND NOT d.is_system
                LEFT   JOIN information_schema.INNODB_TABLESTATS AS m ON m.NAME = CONCAT(t.TABLE_SCHEMA, '/', t.TABLE_NAME)
                WHERE  t.TABLE_TYPE = 'BASE TABLE' AND t.ENGINE = 'InnoDB' AND (p_table_filter IS NULL OR CONCAT(t.TABLE_SCHEMA, '.', t.TABLE_NAME) LIKE p_table_filter)) AS y) AS x
  WHERE  x.reason IS NOT NULL AND x.n_rows >= COALESCE(p_min_rows, 0)
  ORDER  BY x.n_rows DESC, x.db, x.tbl;

  CALL usp_maint_run_queue('usp_maint_statistics', p_execute, p_time_limit_minutes, v_start);
END//

DELIMITER ;
