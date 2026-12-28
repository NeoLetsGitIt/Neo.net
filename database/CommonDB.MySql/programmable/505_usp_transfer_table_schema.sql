-- [Transfer] 이 DB 의 사용자 테이블 컬럼 정보 → 임시 테이블 tmp_transfer_column   (SQL Server: dbo.uspTransferTableSchema)
--   is_supported = 0 : 공간 타입 - JSON 으로 옮기지 않는다.   '_' 로 시작하는 테이블은 뺀다.   p_show = TRUE 면 결과셋으로도 돌려준다.
DROP PROCEDURE IF EXISTS usp_transfer_table_schema;

DELIMITER //
CREATE PROCEDURE usp_transfer_table_schema(IN p_table_name VARCHAR(64), IN p_show BOOLEAN)
BEGIN
  DECLARE v_db  VARCHAR(64) DEFAULT DATABASE();

  DROP TEMPORARY TABLE IF EXISTS tmp_transfer_column;
  CREATE TEMPORARY TABLE tmp_transfer_column (
    table_name VARCHAR(64) NOT NULL, column_id INT NOT NULL, column_name VARCHAR(64) NOT NULL, data_type VARCHAR(64) NOT NULL, column_type TEXT NOT NULL, num_precision INT NULL, num_scale INT NULL,
    is_nullable BOOLEAN NOT NULL, is_identity BOOLEAN NOT NULL, is_computed BOOLEAN NOT NULL, is_supported BOOLEAN NOT NULL, pk_ordinal INT NULL, PRIMARY KEY (table_name, column_id)
  ) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;

  -- information_schema 끼리 조인하면 MariaDB 에서 몹시 느리다 → 하나씩 읽는다
  DROP TEMPORARY TABLE IF EXISTS tmp_transfer_table, tmp_transfer_pk;
  CREATE TEMPORARY TABLE tmp_transfer_table (table_name VARCHAR(64) NOT NULL PRIMARY KEY) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;
  CREATE TEMPORARY TABLE tmp_transfer_pk (table_name VARCHAR(64) NOT NULL, column_name VARCHAR(64) NOT NULL, pk_ordinal INT NOT NULL, PRIMARY KEY (table_name, column_name)) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;
  INSERT INTO tmp_transfer_table
  SELECT t.TABLE_NAME FROM information_schema.TABLES AS t WHERE t.TABLE_SCHEMA = v_db AND t.TABLE_TYPE = 'BASE TABLE' AND LEFT(t.TABLE_NAME, 1) <> '_' AND (p_table_name IS NULL OR t.TABLE_NAME = p_table_name);
  INSERT INTO tmp_transfer_pk
  SELECT s.TABLE_NAME, s.COLUMN_NAME, s.SEQ_IN_INDEX FROM information_schema.STATISTICS AS s WHERE s.TABLE_SCHEMA = v_db AND s.INDEX_NAME = 'PRIMARY';

  INSERT INTO tmp_transfer_column
  SELECT c.TABLE_NAME, c.ORDINAL_POSITION, c.COLUMN_NAME, LOWER(c.DATA_TYPE), c.COLUMN_TYPE, c.NUMERIC_PRECISION, c.NUMERIC_SCALE,
         c.IS_NULLABLE = 'YES', c.EXTRA LIKE '%auto_increment%', COALESCE(c.GENERATION_EXPRESSION, '') <> '',
         LOWER(c.DATA_TYPE) NOT IN ('geometry', 'point', 'linestring', 'polygon', 'multipoint', 'multilinestring', 'multipolygon', 'geomcollection', 'geometrycollection', 'vector'), NULL
  FROM   information_schema.COLUMNS AS c
  WHERE  c.TABLE_SCHEMA = v_db;
  DELETE c FROM tmp_transfer_column AS c LEFT JOIN tmp_transfer_table AS t ON t.table_name = c.table_name WHERE t.table_name IS NULL;
  UPDATE tmp_transfer_column AS c JOIN tmp_transfer_pk AS k ON k.table_name = c.table_name AND k.column_name = c.column_name SET c.pk_ordinal = k.pk_ordinal;

  IF p_show THEN
    SELECT * FROM tmp_transfer_column AS c ORDER BY c.table_name, c.column_id;
  END IF;
END//

DELIMITER ;