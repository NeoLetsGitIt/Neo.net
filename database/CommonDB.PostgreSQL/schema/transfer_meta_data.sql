-- [Transfer] 규칙으로 생성한 쿼리 (usp_transfer_build_meta_data 가 rule_set 단위로 다시 만든다)   (SQL Server: dbo.TransferMetaData)
--   쿼리 인자: $1 owner_key bigint, $2 new_owner_key bigint, $3 options json, $4 json_data json
CREATE TABLE transfer_meta_data (
  rule_set            varchar(100)   NOT NULL,
  process_idx         integer        NOT NULL,
  schema_name         varchar(128)   NOT NULL,
  table_name          varchar(128)   NOT NULL,
  data_key            varchar(300)   NOT NULL,
  execute_type        varchar(30)    NOT NULL,
  key_column          varchar(128)   NULL,
  reffer_table        varchar(300)   NULL,
  process_level       integer        NOT NULL,
  query_export        text           NULL,
  query_reffer        text           NULL,
  query_import        text           NULL,
  query_import_check  text           NULL,
  query_clean         text           NULL,
  query_clean_check   text           NULL,
  built_time          timestamptz(3) NOT NULL DEFAULT now(),
  built_by            varchar(128)   NOT NULL DEFAULT session_user,
  CONSTRAINT pk_transfer_meta_data PRIMARY KEY (rule_set, process_idx)
);

COMMENT ON TABLE transfer_meta_data IS '이전 규칙으로 생성한 쿼리 (process_idx 순서로 실행)';