-- [Transfer] 이전 규칙 (테이블별로 어떻게 옮기고 원본을 어떻게 정리할지)   (SQL Server: dbo.TransferRule — 분류 설명은 그쪽 머리말)
CREATE TABLE transfer_rule (
  rule_id       INT            NOT NULL AUTO_INCREMENT,
  rule_set      VARCHAR(100)   NOT NULL,
  table_name    VARCHAR(64)    NOT NULL,
  execute_type  VARCHAR(30)    NOT NULL,
  key_column    VARCHAR(64)    NULL,
  where_and     VARCHAR(2000)  NULL,
  replace_list  VARCHAR(2000)  NULL,
  merge_list    VARCHAR(2000)  NULL,
  merge_on      VARCHAR(2000)  NULL,
  init_list     VARCHAR(2000)  NULL,
  reffer_to     VARCHAR(64)    NULL,
  owner_column  VARCHAR(64)    NULL,
  description   VARCHAR(500)   NULL,
  updated       DATETIME(3)    NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  updated_by    VARCHAR(288)   NOT NULL,
  CONSTRAINT pk_transfer_rule PRIMARY KEY (rule_id),
  CONSTRAINT ck_transfer_rule_execute_type CHECK (execute_type IN ('INSERT-BY-KEY', 'INSERT-BY-OWNER', 'INSERT-BY-REFERRING', 'MERGE', 'DELETE', 'EXCLUDE')),
  INDEX ix_transfer_rule_rule_set (rule_set)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci
  COMMENT = '데이터 이전 규칙 (usp_transfer_import_rule 로 등록)';