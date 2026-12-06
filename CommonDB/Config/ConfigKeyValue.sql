-- [Config] 설정 노드 (JSON 을 경로 단위로 펼쳐 저장)
--   한 JSON 문서 = (config_server_id, server_type, channel) 하나. channel 은 설정 파일 구분 (예: 'config', 'config_system').
--   노드는 경로(full_key)로 식별한다:  {"db":{"port":1433}}  →  '/', '/db'(json), '/db/port'(number)
--   config_server_id = 0 은 전역, 그 외는 해당 서버의 지역 값. 같은 경로에 지역 행이 있으면 전역 값을 덮는다 (dbo.ufnConfigEffective).
--   type : 0 null, 1 string, 2 number, 3 bool, 4 list(JSON 배열 원문 그대로), 5 json(객체 - value 는 NULL, 자식 노드로 구성)
--   키는 JSON 처럼 대소문자를 구분한다 (BIN2).
CREATE TABLE [dbo].[ConfigKeyValue](
	[node_id]			INT				IDENTITY(1,1)	NOT NULL,
	[config_server_id]	INT				NOT NULL,
	[server_type]		TINYINT			NOT NULL,
	[channel]			NVARCHAR(100)	NOT NULL,
	[full_key]			NVARCHAR(700)	COLLATE Latin1_General_100_BIN2 NOT NULL,
	[parent_key]		NVARCHAR(700)	COLLATE Latin1_General_100_BIN2 NULL,
	[depth]				TINYINT			NOT NULL,
	[key]				NVARCHAR(200)	COLLATE Latin1_General_100_BIN2 NOT NULL,
	[type]				TINYINT			NOT NULL,
	[type_desc]			AS (CASE [type] WHEN 0 THEN 'null' WHEN 1 THEN 'string' WHEN 2 THEN 'number'
										WHEN 3 THEN 'bool' WHEN 4 THEN 'list' WHEN 5 THEN 'json' END),
	[value]				NVARCHAR(MAX)	NULL,
	[ordinal]			INT				NOT NULL,
	[updated]			DATETIME2(3)	NOT NULL,
	[updated_by]		SYSNAME			NOT NULL,
 CONSTRAINT [PK_ConfigKeyValue] PRIMARY KEY CLUSTERED ([node_id] ASC),
 CONSTRAINT [UX_ConfigKeyValue_full_key] UNIQUE NONCLUSTERED ([config_server_id] ASC, [server_type] ASC, [channel] ASC, [full_key] ASC),
 CONSTRAINT [CK_ConfigKeyValue_type] CHECK ([type] BETWEEN 0 AND 5)
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]
GO

ALTER TABLE [dbo].[ConfigKeyValue] ADD CONSTRAINT [DF_ConfigKeyValue_channel] DEFAULT (N'') FOR [channel]
GO

ALTER TABLE [dbo].[ConfigKeyValue] ADD CONSTRAINT [DF_ConfigKeyValue_updated] DEFAULT (SYSDATETIME()) FOR [updated]
GO

ALTER TABLE [dbo].[ConfigKeyValue] ADD CONSTRAINT [DF_ConfigKeyValue_updated_by] DEFAULT (SUSER_SNAME()) FOR [updated_by]
GO

CREATE NONCLUSTERED INDEX [IX_ConfigKeyValue_parent_key]
	ON [dbo].[ConfigKeyValue] ([server_type] ASC, [channel] ASC, [parent_key] ASC, [config_server_id] ASC)
GO

EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'설정 노드. JSON 을 경로(full_key) 단위로 펼쳐 저장. config_server_id 0 = 전역, 그 외 = 서버별 지역 값(전역을 덮음).' , @level0type=N'SCHEMA',@level0name=N'dbo', @level1type=N'TABLE',@level1name=N'ConfigKeyValue'
GO
