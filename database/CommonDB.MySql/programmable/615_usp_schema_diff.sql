-- [Model] 두 명세 문서의 차이를 임시 테이블 tmp_model_difference 에 채운다 (비교 프로시저 공통)
--   p_object_type NULL = 전부.   오류: CF002 문서가 없음 / JSON 이 아님, CF005 없는 종류 번호
DROP PROCEDURE IF EXISTS usp_schema_diff;

DELIMITER //
CREATE PROCEDURE usp_schema_diff(IN p_source LONGTEXT, IN p_target LONGTEXT, IN p_object_type INT)
BEGIN
  DECLARE v_type       INT DEFAULT COALESCE(p_object_type, 1);
  DECLARE v_last       INT DEFAULT COALESCE(p_object_type, 18);
  DECLARE v_name       VARCHAR(30);
  DECLARE v_side       INT;
  DECLARE v_list       LONGTEXT;
  DECLARE v_key        VARCHAR(100);
  DECLARE v_k1, v_k2, v_k3  VARCHAR(100);

  IF COALESCE(JSON_VALID(p_source) AND JSON_VALID(p_target), FALSE) = FALSE THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '비교할 명세 문서가 없거나 JSON 이 아닙니다.', MYSQL_ERRNO = 50002;
  ELSEIF p_object_type IS NOT NULL AND ufn_schema_object_type(p_object_type) IS NULL THEN
    SIGNAL SQLSTATE 'CF005' SET MESSAGE_TEXT = '없는 개체 종류 번호입니다 (1~18).', MYSQL_ERRNO = 50005;
  END IF;

  DROP TEMPORARY TABLE IF EXISTS tmp_model_difference, tmp_model_source, tmp_model_target;
  CREATE TEMPORARY TABLE tmp_model_difference (object_type INT NOT NULL, object_name VARCHAR(400) NOT NULL, difference VARCHAR(20) NOT NULL, field VARCHAR(64), source_value LONGTEXT, target_value LONGTEXT) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_bin;
  CREATE TEMPORARY TABLE tmp_model_source (object_name VARCHAR(400) NOT NULL, field VARCHAR(64) NOT NULL, value LONGTEXT, cmp LONGTEXT, PRIMARY KEY (object_name, field)) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_bin;
  CREATE TEMPORARY TABLE tmp_model_target LIKE tmp_model_source;

  WHILE v_type <= v_last DO
    SET v_name = ufn_schema_object_type(v_type), v_side = 0;
    SET v_key = CASE v_type WHEN 1 THEN 'table_name' WHEN 2 THEN 'table_name,col_name' WHEN 3 THEN 'table_name,index_name' WHEN 4 THEN 'table_name,index_name,index_column_id' WHEN 7 THEN 'procedure_name' WHEN 8 THEN 'function_name'
                            WHEN 9 THEN 'sequence_name' WHEN 10 THEN 'parent_name,trigger_name' WHEN 13 THEN 'view_name' WHEN 14 THEN 'table_name,fk_name' WHEN 15 THEN 'table_name,constraint_name,level' WHEN 18 THEN 'event_name' END;
    SET v_k1 = CONCAT('$.', SUBSTRING_INDEX(v_key, ',', 1)), v_k2 = CONCAT('$.', SUBSTRING_INDEX(SUBSTRING_INDEX(v_key, ',', 2), ',', -1)), v_k3 = CONCAT('$.', SUBSTRING_INDEX(v_key, ',', -1));
    IF v_key NOT LIKE '%,%' THEN SET v_k2 = '$.__none'; END IF;
    IF v_key NOT LIKE '%,%,%' THEN SET v_k3 = '$.__none'; END IF;
    DELETE FROM tmp_model_source;
    DELETE FROM tmp_model_target;

    WHILE v_side < 2 AND v_key IS NOT NULL DO
      SET v_side = v_side + 1, v_list = JSON_EXTRACT(IF(v_side = 1, p_source, p_target), CONCAT('$.', v_name, '_LIST'));
      IF v_list IS NOT NULL THEN
        INSERT INTO tmp_model_source (object_name, field, value)
        SELECT CONCAT_WS('.', JSON_UNQUOTE(JSON_EXTRACT(o.obj, v_k1)), JSON_UNQUOTE(JSON_EXTRACT(o.obj, v_k2)), JSON_UNQUOTE(JSON_EXTRACT(o.obj, v_k3))), f.name,
               IF(JSON_TYPE(JSON_EXTRACT(o.obj, CONCAT('$.', f.name))) = 'NULL', NULL, JSON_UNQUOTE(JSON_EXTRACT(o.obj, CONCAT('$.', f.name))))
        FROM   JSON_TABLE(v_list, '$[*]' COLUMNS (obj JSON PATH '$')) AS o
        JOIN   JSON_TABLE(JSON_KEYS(o.obj), '$[*]' COLUMNS (name VARCHAR(64) PATH '$')) AS f;
        UPDATE tmp_model_source SET cmp = ufn_modify_source_string(value);
        IF v_side = 1 THEN     -- 먼저 읽은 원본을 옮겨 두고 같은 표에 대상을 읽는다
          INSERT INTO tmp_model_target SELECT * FROM tmp_model_source;
          DELETE FROM tmp_model_source;
        END IF;
      END IF;
    END WHILE;

    -- 여기서 tmp_model_target = 원본 문서, tmp_model_source = 대상 문서
    INSERT INTO tmp_model_difference
    SELECT v_type, a.object_name, 'DIFFERENT', a.field, a.value, b.value FROM tmp_model_target AS a JOIN tmp_model_source AS b ON b.object_name = a.object_name AND b.field = a.field
    WHERE  a.field <> 'column_id' AND a.cmp <> b.cmp;
    INSERT INTO tmp_model_difference
    SELECT v_type, a.object_name, 'SOURCE_ONLY', NULL, NULL, NULL FROM (SELECT DISTINCT s.object_name FROM tmp_model_target AS s) AS a WHERE NOT EXISTS (SELECT 1 FROM tmp_model_source AS t WHERE t.object_name = a.object_name);
    INSERT INTO tmp_model_difference
    SELECT v_type, a.object_name, 'TARGET_ONLY', NULL, NULL, NULL FROM (SELECT DISTINCT s.object_name FROM tmp_model_source AS s) AS a WHERE NOT EXISTS (SELECT 1 FROM tmp_model_target AS t WHERE t.object_name = a.object_name);
    SET v_type = v_type + 1;
  END WHILE;
  DROP TEMPORARY TABLE tmp_model_source, tmp_model_target;
END//

DELIMITER ;