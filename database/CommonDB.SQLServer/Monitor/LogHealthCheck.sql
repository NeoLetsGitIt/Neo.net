-- [Monitor] 서버 상태 점검 결과
--   dbo.uspMonCollectHealth 가 점검 항목 · 대상마다 1행을 남긴다. 한 번에 점검한 행은 RunID 가 같다.
--   dbo.uspMonNotify 가 메일로 알린 행에 NotifiedTime 을 적는다. 보존 기간 정리는 dbo.uspMaintCleanupHistory @HealthLogDays.
CREATE TABLE [dbo].[LogHealthCheck](
	[HealthCheckID]		BIGINT				IDENTITY(1,1)	NOT NULL,
	[RunID]				UNIQUEIDENTIFIER	NOT NULL,
	[CheckTime]			DATETIME2(3)		NOT NULL,
	[ServerName]		SYSNAME				NOT NULL,
	[CheckCode]			VARCHAR(20)			NOT NULL,
	[TargetName]		NVARCHAR(400)		NOT NULL,
	[Severity]			TINYINT				NOT NULL,
	[Verdict]			NVARCHAR(400)		NOT NULL,
	[Value]				DECIMAL(18,2)		NULL,
	[NotifiedTime]		DATETIME2(3)		NULL,
 CONSTRAINT [PK_LogHealthCheck_HealthCheckID] PRIMARY KEY CLUSTERED
(
	[HealthCheckID] ASC
)
) ON [PRIMARY]
GO

CREATE NONCLUSTERED INDEX [IX_LogHealthCheck_CheckTime] ON [dbo].[LogHealthCheck] ([CheckTime] ASC) INCLUDE ([RunID], [Severity])
GO

EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'서버 상태 점검 결과. dbo.uspMonCollectHealth 가 항목 · 대상마다 1행 기록.' , @level0type=N'SCHEMA',@level0name=N'dbo', @level1type=N'TABLE',@level1name=N'LogHealthCheck'
GO

EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'0 = 정상, 1 = 주의, 2 = 위험' , @level0type=N'SCHEMA',@level0name=N'dbo', @level1type=N'TABLE',@level1name=N'LogHealthCheck', @level2type=N'COLUMN',@level2name=N'Severity'
GO

EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'판정 근거 값 (DISK · FILE_LIMIT = %, BACKUP_FULL = 시간, BACKUP_LOG = 분, CHECKDB = 일, MAINT · SUSPECT_PAGE = 건수)' , @level0type=N'SCHEMA',@level0name=N'dbo', @level1type=N'TABLE',@level1name=N'LogHealthCheck', @level2type=N'COLUMN',@level2name=N'Value'
GO
