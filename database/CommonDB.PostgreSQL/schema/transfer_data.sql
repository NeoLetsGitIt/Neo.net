-- [Transfer] 내보낸 이전 데이터 (transfer_no 하나 = 이전 작업 하나, 테이블(data_key)마다 1행)   (SQL Server: dbo.TransferData)
CREATE TABLE transfer_data (
  transfer_no    bigint         NOT NULL,
  seq_no         integer        NOT NULL,
  rule_set       varchar(100)   NULL,
  data_key       varchar(300)   NOT NULL,
  row_count      integer        NOT NULL,
  json_data      text           NOT NULL,
  registered     timestamptz(3) NOT NULL DEFAULT now(),
  registered_by  varchar(128)   NOT NULL DEFAULT session_user,
  CONSTRAINT pk_transfer_data PRIMARY KEY (transfer_no, seq_no)
);

CREATE INDEX ix_transfer_data_registered ON transfer_data (registered);

COMMENT ON TABLE transfer_data IS '내보낸 이전 데이터 (보존 기간 정리는 usp_maint_cleanup_history)';
COMMENT ON COLUMN transfer_data.json_data IS '행 배열 [ {...}, ... ]';
