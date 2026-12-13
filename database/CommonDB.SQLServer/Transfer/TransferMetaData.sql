-- [Transfer] 규칙으로 생성한 쿼리 (dbo.uspTransferBuildMetaData 가 rule_set 단위로 통째로 다시 만든다)
--   process_idx 순서로 실행한다 (참조되는 테이블이 먼저).
--   쿼리는 database_name DB 에서 실행되며 호출 프로시저가 만든 임시 테이블을 쓴다.
--     #TransferKey (key_value)                 : @Keys
--     #TransferRefKey (table_name, key_value)  : query_reffer 가 모은 참조 키
--   파라미터
--     query_export / query_reffer / query_clean / query_clean_check : @OwnerKey BIGINT, @Options NVARCHAR(4000), @JsonOut / @RowCount OUTPUT
--     query_import / query_import_check                               : @JsonData NVARCHAR(MAX), @NewOwnerKey BIGINT, @Options, @RowCount OUTPUT
CREATE TABLE [dbo].[TransferMetaData](
	[rule_set]				NVARCHAR(100)	NOT NULL,
	[process_idx]			INT				NOT NULL,
	[database_name]			SYSNAME			NOT NULL,
	[schema_name]			SYSNAME			NOT NULL,
	[table_name]			SYSNAME			NOT NULL,
	[data_key]				NVARCHAR(300)	NOT NULL,		-- 이전 데이터(JSON) 의 키: dbo 면 테이블명, 아니면 schema.table
	[execute_type]			VARCHAR(30)		NOT NULL,
	[key_column]			SYSNAME			NULL,
	[reffer_table]			SYSNAME			NULL,
	[process_level]			INT				NOT NULL,		-- 0 = 참조 없음, n = n 단계 참조
	[query_export]			NVARCHAR(MAX)	NULL,
	[query_reffer]			NVARCHAR(MAX)	NULL,
	[query_import]			NVARCHAR(MAX)	NULL,
	[query_import_check]	NVARCHAR(MAX)	NULL,
	[query_clean]			NVARCHAR(MAX)	NULL,
	[query_clean_check]		NVARCHAR(MAX)	NULL,
	[built_time]			DATETIME2(3)	NOT NULL,
	[built_by]				SYSNAME			NOT NULL,
 CONSTRAINT [PK_TransferMetaData] PRIMARY KEY CLUSTERED ([rule_set] ASC, [process_idx] ASC)
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]
GO

ALTER TABLE [dbo].[TransferMetaData] ADD CONSTRAINT [DF_TransferMetaData_built_time] DEFAULT (SYSDATETIME()) FOR [built_time]
GO

ALTER TABLE [dbo].[TransferMetaData] ADD CONSTRAINT [DF_TransferMetaData_built_by] DEFAULT (SUSER_SNAME()) FOR [built_by]
GO
