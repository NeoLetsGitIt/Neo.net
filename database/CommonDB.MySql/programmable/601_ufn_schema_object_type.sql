-- [Model] 명세 문서의 개체 종류 이름 (번호는 SQL Server 판 uspGetSchemaObjectByType 과 같다). 없는 번호면 NULL
--   이 엔진에 없는 종류(TYPE, SCHEMA, ALIAS_TYPE, XML_SCHEMA_COLLECTION, DATABASE_TRIGGER)는 번호만 있고 늘 빈 목록이다.
--   SEQUENCE 도 MySQL 에는 없다.
--   18 EVENT 는 SQL Server 에 없는 종류다.
DROP FUNCTION IF EXISTS ufn_schema_object_type;

DELIMITER //
CREATE FUNCTION ufn_schema_object_type(p_object_type INT)
RETURNS VARCHAR(30)
DETERMINISTIC
NO SQL
BEGIN
  RETURN ELT(p_object_type, 'TABLE', 'TABLE_COLUMN', 'INDEX', 'INDEX_COLUMN', 'TYPE', 'TYPE_COLUMN', 'PROCEDURE', 'FUNCTION', 'SEQUENCE', 'TRIGGER', 'SCHEMA', 'ALIAS_TYPE',
             'VIEW', 'FOREIGN_KEY', 'CHECK_CONSTRAINT', 'XML_SCHEMA_COLLECTION', 'DATABASE_TRIGGER', 'EVENT');
END//

DELIMITER ;