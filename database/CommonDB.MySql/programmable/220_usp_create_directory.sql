-- [Utility] 디렉터리를 만드는 명령   (SQL Server: dbo.uspCreateDirectory)
--   SQL 로는 폴더를 만들 수 없다. DB 서버 컴퓨터의 셸에서 실행할 명령만 돌려준다 (status = 'MANUAL').   오류: CF002 잘못된 경로
DROP PROCEDURE IF EXISTS usp_create_directory;

DELIMITER //
CREATE PROCEDURE usp_create_directory(IN p_file_path VARCHAR(1000))
BEGIN
  IF TRIM(COALESCE(p_file_path, '')) = '' OR p_file_path REGEXP '["`$%*?<>|\r\n]' THEN
    SIGNAL SQLSTATE 'CF002' SET MESSAGE_TEXT = '경로가 비어 있거나 쓸 수 없는 글자가 있습니다.', MYSQL_ERRNO = 50002;
  END IF;
  SELECT 'MANUAL' AS `status`, IF(@@version_compile_os LIKE 'Win%', CONCAT('mkdir "', REPLACE(TRIM(p_file_path), '/', '\\'), '"'), CONCAT('mkdir -p "', TRIM(p_file_path), '"')) AS command;
END//

DELIMITER ;