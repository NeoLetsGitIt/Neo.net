-- [Model] 모델 폴더와 비교   (SQL Server: dbo.uspCheckSchemaWithModelFolder — usp_check_schema_equality_between_two_directories 와 같다)
DROP PROCEDURE IF EXISTS usp_check_schema_with_model_folder;

DELIMITER //
CREATE PROCEDURE usp_check_schema_with_model_folder(
  IN p_source_directory_name    VARCHAR(300),
  IN p_target_directory_name    VARCHAR(300),
  IN p_path_of_two_directories  VARCHAR(1000),
  IN p_catalogs                 TEXT
)
BEGIN
  CALL usp_check_schema_equality_between_two_directories(p_source_directory_name, p_target_directory_name, p_path_of_two_directories, p_catalogs);
END//

DELIMITER ;