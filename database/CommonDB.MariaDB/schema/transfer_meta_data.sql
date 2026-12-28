-- [Transfer] 규칙으로 생성한 쿼리 (usp_transfer_build_meta_data 가 rule_set 단위로 다시 만든다)   (SQL Server: dbo.TransferMetaData)
--   쿼리 인자는 사용자 변수: @OwnerKey, @NewOwnerKey, @Options(JSON), @JsonData(행 배열).  query_import 가 두 문장이면 ';;' 줄로 나눈다.
CREATE TABLE transfer_meta_data (
  rule_set            VARCHAR(100)  NOT NULL,
  process_idx         INT           NOT NULL,
  data_key            VARCHAR(64)   NOT NULL COMMENT '테이블 이름',
  execute_type        VARCHAR(30)   NOT NULL,
  key_column          VARCHAR(64)   NULL,
  reffer_table        VARCHAR(64)   NULL,
  process_level       INT           NOT NULL,
  query_export        LONGTEXT      NULL,
  query_reffer        LONGTEXT      NULL,
  query_import        LONGTEXT      NULL,
  query_import_check  LONGTEXT      NULL,
  query_clean         LONGTEXT      NULL,
  query_clean_check   LONGTEXT      NULL,
  built_time          DATETIME(3)   NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  built_by            VARCHAR(288)  NOT NULL,
  CONSTRAINT pk_transfer_meta_data PRIMARY KEY (rule_set, process_idx)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci
  COMMENT = '이전 규칙으로 생성한 쿼리 (process_idx 순서로 실행)';