-- [Model] 명세를 <폴더>/<DB 이름>.json 으로 저장   (SQL Server: dbo.uspExtractSchemaIntoXMLFile)
--   p_execute = FALSE(기본) 면 실행할 명령만 돌려준다 (파일이 명령을 실행한 PC 에 생긴다).
--   p_execute = TRUE 면 서버 폴더에 쓴다: FILE 권한과 secure_file_priv 안의 경로가 필요하고, 이미 있는 파일은 덮어쓰지 못한다.
--   오류: CF002 잘못된 인자, CF003 없는 DB
DROP PROCEDURE IF EXISTS usp_extract_schema_into_json_file;

DELIMITER //
CREATE PROCEDURE usp_extract_schema_into_json_file(
  IN p_file_path     VARCHAR(1000),
  IN p_catalog_name  VARCHAR(64),      -- NULL = 이 DB
  IN p_execute       BOOLEAN
)
BEGIN
  CALL usp_extract_schema_all_into_directory(p_file_path, COALESCE(p_catalog_name, DATABASE()), p_execute);
END//

DELIMITER ;