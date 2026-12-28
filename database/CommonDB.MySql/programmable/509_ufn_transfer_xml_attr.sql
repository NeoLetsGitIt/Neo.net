-- [Transfer] XML 여는 태그에서 속성 값 하나를 꺼낸다 (없거나 비었으면 NULL)
--   이 엔진에는 두 제품에서 함께 쓸 수 있는 XML 함수가 없어 직접 읽는다. 문자 참조는 lt gt quot apos amp 와 #9 #10 #13 #34 #39 만 바꾼다.
DROP FUNCTION IF EXISTS ufn_transfer_xml_attr;

DELIMITER //
CREATE FUNCTION ufn_transfer_xml_attr(p_tag TEXT, p_name VARCHAR(50))
RETURNS TEXT
DETERMINISTIC
NO SQL
BEGIN
  DECLARE v_rest   TEXT DEFAULT REGEXP_REPLACE(p_tag, '^<[^[:space:]/>]+', '');
  DECLARE v_attr   TEXT;
  DECLARE v_value  TEXT;

  attr_loop: LOOP
    SET v_attr = REGEXP_SUBSTR(v_rest, '^[[:space:]]*[^[:space:]=/>]+[[:space:]]*=[[:space:]]*("[^"]*"|''[^'']*'')');
    IF COALESCE(v_attr, '') = '' THEN
      RETURN NULL;
    END IF;
    IF TRIM(REGEXP_REPLACE(SUBSTRING_INDEX(v_attr, '=', 1), '[[:space:]]', '')) = p_name THEN
      SET v_value = REGEXP_REPLACE(SUBSTRING(v_attr, LOCATE('=', v_attr) + 1), '^[[:space:]]+', '');
      SET v_value = SUBSTRING(v_value, 2, CHAR_LENGTH(v_value) - 2);
      SET v_value = REPLACE(REPLACE(REPLACE(REPLACE(v_value, '&lt;', '<'), '&gt;', '>'), '&quot;', '"'), '&apos;', '''');
      SET v_value = REPLACE(REPLACE(REPLACE(REPLACE(REPLACE(v_value, '&#9;', '\t'), '&#10;', '\n'), '&#13;', '\r'), '&#34;', '"'), '&#39;', '''');
      RETURN NULLIF(TRIM(REPLACE(v_value, '&amp;', '&')), '');
    END IF;
    SET v_rest = SUBSTRING(v_rest, CHAR_LENGTH(v_attr) + 1);
  END LOOP;
END//

DELIMITER ;