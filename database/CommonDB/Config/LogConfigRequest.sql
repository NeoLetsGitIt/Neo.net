-- [Config] 설정 조회/변경 요청 로그
--   uspConfig* 가 호출될 때마다 1행. 어느 서버가 언제 설정을 받아 갔는지, 누가 무엇을 바꿨는지 추적한다.
--   value 는 변경 계열(ImportJson / SetValue / DeleteLocal)에서만 남긴다. 조회 결과는 남기지 않는다.
--   보존 기간 정리는 dbo.uspMaintCleanupHistory @ConfigRequestLogDays.
CREATE TABLE [dbo].[LogConfigRequest](
	[log_id]			BIGINT			IDENTITY(1,1)	NOT NULL,
	[config_server_id]	INT				NULL,
	[server_type]		TINYINT			NULL,
	[channel]			NVARCHAR(100)	NULL,
	[config_path]		NVARCHAR(700)	NULL,
	[procedure_name]	SYSNAME			NOT NULL,
	[login_name]		SYSNAME			NOT NULL,
	[client_host]		NVARCHAR(128)	NULL,
	[value]				NVARCHAR(MAX)	NULL,
	[requested_at]		DATETIME2(3)	NOT NULL,
 CONSTRAINT [PK_LogConfigRequest] PRIMARY KEY CLUSTERED ([log_id] ASC)
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]
GO

ALTER TABLE [dbo].[LogConfigRequest] ADD CONSTRAINT [DF_LogConfigRequest_login_name] DEFAULT (SUSER_SNAME()) FOR [login_name]
GO

ALTER TABLE [dbo].[LogConfigRequest] ADD CONSTRAINT [DF_LogConfigRequest_client_host] DEFAULT (HOST_NAME()) FOR [client_host]
GO

ALTER TABLE [dbo].[LogConfigRequest] ADD CONSTRAINT [DF_LogConfigRequest_requested_at] DEFAULT (SYSDATETIME()) FOR [requested_at]
GO

CREATE NONCLUSTERED INDEX [IX_LogConfigRequest_requested_at] ON [dbo].[LogConfigRequest] ([requested_at] ASC)
GO
