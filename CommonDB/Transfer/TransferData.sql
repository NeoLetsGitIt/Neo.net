-- [Transfer] 내보낸 이전 데이터 (transfer_no 하나 = 이전 작업 하나, 테이블(data_key)마다 1행)
--   uspTransferExport @Save = 1 이 쓰고, uspTransferImport @TransferNo 가 읽는다.
--   다른 서버로 옮길 때: 원본에서 uspTransferGetData 로 문서(JSON)를 받아 대상에서 uspTransferSaveData 로 저장
--   (또는 uspTransferExportFile / uspTransferImportFile 로 파일을 거쳐서).
--   보존 기간 정리는 dbo.uspMaintCleanupHistory @TransferDataDays.
CREATE TABLE [dbo].[TransferData](
	[transfer_no]	BIGINT			NOT NULL,
	[seq_no]		INT				NOT NULL,
	[rule_set]		NVARCHAR(100)	NULL,
	[data_key]		NVARCHAR(300)	NOT NULL,
	[row_count]		INT				NOT NULL,
	[json_data]		NVARCHAR(MAX)	NOT NULL,		-- 행 배열 [ {...}, ... ]
	[registered]	DATETIME2(3)	NOT NULL,
	[registered_by]	SYSNAME			NOT NULL,
 CONSTRAINT [PK_TransferData] PRIMARY KEY CLUSTERED ([transfer_no] ASC, [seq_no] ASC)
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]
GO

ALTER TABLE [dbo].[TransferData] ADD CONSTRAINT [DF_TransferData_registered] DEFAULT (SYSDATETIME()) FOR [registered]
GO

ALTER TABLE [dbo].[TransferData] ADD CONSTRAINT [DF_TransferData_registered_by] DEFAULT (SUSER_SNAME()) FOR [registered_by]
GO

CREATE NONCLUSTERED INDEX [IX_TransferData_registered] ON [dbo].[TransferData] ([registered] ASC)
GO
