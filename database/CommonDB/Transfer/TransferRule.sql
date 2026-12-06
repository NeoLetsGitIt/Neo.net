-- [Transfer] 이전 규칙 (테이블별로 어떻게 옮기고 원본을 어떻게 정리할지)
--   rule_set 하나가 한 종류의 이전 작업이다 (예: 'CHARACTER' = 캐릭터 서버 이전, 'COPY' = 캐릭터 복사).
--   등록은 dbo.uspTransferImportRule (XML), 검증은 uspTransferCheckRule, 쿼리 생성은 uspTransferBuildMetaData.
--   execute_type
--     INSERT-BY-KEY       : key_column IN (@Keys)            → 대상에 INSERT, 원본 DELETE   (예: 캐릭터 ID 단위)
--     INSERT-BY-OWNER     : key_column = @OwnerKey           → 대상에 INSERT, 원본 DELETE   (예: 계정 ID 단위)
--     INSERT-BY-REFERRING : key_column IN (reffer_to 테이블에서 이번에 옮긴 행의 첫 PK 값) → 대상에 MERGE(PK), 원본 DELETE
--     MERGE               : key_column = @OwnerKey           → 대상에 MERGE (merge_list 로 SUM/LEAST/GREATEST), 원본은 init_list 대로
--     DELETE              : key_column IN (@Keys)            → 옮기지 않고 원본만 DELETE
--     EXCLUDE             : 이전 대상 아님 (검사에서 '목록에 없는 테이블' 로 잡히지 않게 하는 용도)
--   where_and    : 추가 조건 (WHERE ... AND (where_and)). @OwnerKey, @Options(JSON) 사용 가능.
--   replace_list : 'col:식;col:식'  가져올 때 값 대체 (식에서 같은 행의 다른 컬럼 이름 사용 가능)
--   merge_list   : 'col:SUM;col:LEAST;col:GREATEST'  MERGE 시 겹친 행의 값 계산 (그 외 컬럼은 원본 값)
--   merge_on     : MERGE 조인 조건 (TARGET. / SOURCE. 별칭). NULL 이면 PK
--   init_list    : MERGE 원본 정리. NULL = 그대로, 'DELETE' = 삭제, 'col:값;col:값' = UPDATE
--   owner_column : 가져올 때 @NewOwnerKey 로 바꿀 컬럼 (INSERT-BY-OWNER / MERGE 는 지정 안 하면 key_column)
CREATE TABLE [dbo].[TransferRule](
	[rule_id]		INT				IDENTITY(1,1)	NOT NULL,
	[rule_set]		NVARCHAR(100)	NOT NULL,
	[schema_name]	SYSNAME			NOT NULL,
	[table_name]	SYSNAME			NOT NULL,
	[execute_type]	VARCHAR(30)		NOT NULL,
	[key_column]	SYSNAME			NULL,
	[where_and]		NVARCHAR(2000)	NULL,
	[replace_list]	NVARCHAR(2000)	NULL,
	[merge_list]	NVARCHAR(2000)	NULL,
	[merge_on]		NVARCHAR(2000)	NULL,
	[init_list]		NVARCHAR(2000)	NULL,
	[reffer_to]		SYSNAME			NULL,
	[owner_column]	SYSNAME			NULL,
	[description]	NVARCHAR(500)	NULL,
	[updated]		DATETIME2(3)	NOT NULL,
	[updated_by]	SYSNAME			NOT NULL,
 CONSTRAINT [PK_TransferRule] PRIMARY KEY CLUSTERED ([rule_id] ASC),
 CONSTRAINT [CK_TransferRule_execute_type] CHECK ([execute_type] IN ('INSERT-BY-KEY', 'INSERT-BY-OWNER', 'INSERT-BY-REFERRING', 'MERGE', 'DELETE', 'EXCLUDE'))
) ON [PRIMARY]
GO

ALTER TABLE [dbo].[TransferRule] ADD CONSTRAINT [DF_TransferRule_schema_name] DEFAULT (N'dbo') FOR [schema_name]
GO

ALTER TABLE [dbo].[TransferRule] ADD CONSTRAINT [DF_TransferRule_updated] DEFAULT (SYSDATETIME()) FOR [updated]
GO

ALTER TABLE [dbo].[TransferRule] ADD CONSTRAINT [DF_TransferRule_updated_by] DEFAULT (SUSER_SNAME()) FOR [updated_by]
GO

CREATE UNIQUE NONCLUSTERED INDEX [UX_TransferRule] ON [dbo].[TransferRule] ([rule_set] ASC, [schema_name] ASC, [table_name] ASC, [execute_type] ASC, [key_column] ASC)
GO
