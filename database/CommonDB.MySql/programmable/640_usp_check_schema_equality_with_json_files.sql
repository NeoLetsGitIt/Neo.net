-- [Model] 서버의 명세 파일 두 개 비교   (SQL Server: dbo.uspCheckSchemaEqualityWithXMLFiles)
--   mismatch_count = NULL 이면 파일을 읽지 못한 것이다 (usp_get_json_from_file 의 권한 참고).
--   예: CALL usp_check_schema_equality_with_json_files('source/game.json', 'target/game.json', '/data/schema')
DROP PROCEDURE IF EXISTS usp_check_schema_equality_with_json_files;

DELIMITER //
CREATE PROCEDURE usp_check_schema_equality_with_json_files(IN p_json_file1 VARCHAR(500), IN p_json_file2 VARCHAR(500), IN p_file_path_root VARCHAR(1000))
BEGIN
  DECLARE v_source, v_target  LONGTEXT;
  DECLARE v_count  BIGINT;

  CALL usp_get_json_from_file(p_json_file1, p_file_path_root, v_source);
  CALL usp_get_json_from_file(p_json_file2, p_file_path_root, v_target);
  IF v_source IS NOT NULL AND v_target IS NOT NULL THEN
    CALL usp_schema_diff(v_source, v_target, NULL);
    SELECT COUNT(DISTINCT d.object_type, d.object_name) INTO v_count FROM tmp_model_difference AS d;
  END IF;
  SELECT v_count AS mismatch_count, v_source AS schema_source, v_target AS schema_target;
END//

DELIMITER ;