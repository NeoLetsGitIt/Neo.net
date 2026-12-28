-- [Transfer] 내보낸 이전 데이터 (transfer_no 하나 = 이전 작업 하나, 테이블(data_key)마다 1행)   (SQL Server: dbo.TransferData)
CREATE TABLE transfer_data (
  transfer_no    BIGINT        NOT NULL,
  seq_no         INT           NOT NULL,
  rule_set       VARCHAR(100)  NULL,
  data_key       VARCHAR(300)  NOT NULL,
  row_count      INT           NOT NULL,
  json_data      LONGTEXT      NOT NULL COMMENT '행 배열 [ {...}, ... ]',
  registered     DATETIME(3)   NOT NULL DEFAULT (UTC_TIMESTAMP(3)),
  registered_by  VARCHAR(288)  NOT NULL,
  CONSTRAINT pk_transfer_data PRIMARY KEY (transfer_no, seq_no),
  INDEX ix_transfer_data_registered (registered)
) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_uca1400_ai_ci
  COMMENT = '내보낸 이전 데이터 (보존 기간 정리는 usp_maint_cleanup_history)';