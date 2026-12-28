-- [Performance] 섹션 선택 판정   (SQL Server: dbo.ufnPerfSectionEnabled)
--   NULL = 수집 섹션만 (D1, D2 ... 는 제외), 'ALL' = 전부, 'DRILL' = D1, D2 ... 만, 'A,C,D2' = 나열한 섹션만 (대소문자 · 공백 무시, 구분자 , ;)
DROP FUNCTION IF EXISTS ufn_perf_section_enabled;

DELIMITER //
CREATE FUNCTION ufn_perf_section_enabled(p_section VARCHAR(100), p_code VARCHAR(10))
RETURNS BOOLEAN
DETERMINISTIC
NO SQL
BEGIN
  DECLARE v_drill  BOOLEAN DEFAULT p_code REGEXP '^D[0-9]';
  RETURN CASE WHEN p_section IS NULL THEN NOT v_drill
              WHEN UPPER(TRIM(p_section)) = 'ALL' THEN TRUE
              WHEN UPPER(TRIM(p_section)) = 'DRILL' THEN v_drill
              ELSE FIND_IN_SET(UPPER(p_code), REPLACE(REPLACE(UPPER(p_section), ' ', ''), ';', ',')) > 0 END;
END//

DELIMITER ;