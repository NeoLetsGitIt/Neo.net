-- [Maintenance] 유지보수 작업 실행 로그
--   uspMaint* 프로시저가 @Execute = 1 로 실행한 명령 1건당 1행을 남긴다 (dbo.uspMaintRunQueue 가 기록).
--   같은 호출에서 실행된 명령은 RunID 가 같다. 보존 기간 정리는 dbo.uspMaintCleanupHistory @MaintenanceLogDays.
CREATE TABLE [dbo].[LogMaintenance](
	[MaintenanceLogID]	BIGINT				IDENTITY(1,1)	NOT NULL,
	[RunID]				UNIQUEIDENTIFIER	NOT NULL,
	[ProcedureName]		SYSNAME				NOT NULL,
	[DatabaseName]		SYSNAME				NOT NULL,
	[ObjectName]		NVARCHAR(512)		NULL,
	[Action]			VARCHAR(40)			NOT NULL,
	[Detail]			NVARCHAR(4000)		NULL,
	[Command]			NVARCHAR(MAX)		NOT NULL,
	[StartTime]			DATETIME2(3)		NOT NULL,
	[EndTime]			DATETIME2(3)		NULL,
	[DurationMs]		AS (DATEDIFF(MILLISECOND, [StartTime], [EndTime])),
	[Status]			VARCHAR(20)			NOT NULL,
	[ErrorNumber]		INT					NULL,
	[ErrorMessage]		NVARCHAR(4000)		NULL,
	[LoginName]			SYSNAME				NOT NULL,
 CONSTRAINT [PK_LogMaintenance_MaintenanceLogID] PRIMARY KEY CLUSTERED
(
	[MaintenanceLogID] ASC
)
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]
GO

ALTER TABLE [dbo].[LogMaintenance] ADD CONSTRAINT [DF_LogMaintenance_StartTime] DEFAULT (SYSDATETIME()) FOR [StartTime]
GO

ALTER TABLE [dbo].[LogMaintenance] ADD CONSTRAINT [DF_LogMaintenance_LoginName] DEFAULT (SUSER_SNAME()) FOR [LoginName]
GO

CREATE NONCLUSTERED INDEX [IX_LogMaintenance_StartTime] ON [dbo].[LogMaintenance] ([StartTime] ASC)
GO

CREATE NONCLUSTERED INDEX [IX_LogMaintenance_RunID] ON [dbo].[LogMaintenance] ([RunID] ASC)
GO

EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'유지보수 명령 실행 로그. dbo.uspMaintRunQueue 가 명령 1건당 1행 기록.' , @level0type=N'SCHEMA',@level0name=N'dbo', @level1type=N'TABLE',@level1name=N'LogMaintenance'
GO

EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'한 번의 uspMaint* 호출을 묶는 ID' , @level0type=N'SCHEMA',@level0name=N'dbo', @level1type=N'TABLE',@level1name=N'LogMaintenance', @level2type=N'COLUMN',@level2name=N'RunID'
GO

EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'RUNNING / SUCCESS / FAILED' , @level0type=N'SCHEMA',@level0name=N'dbo', @level1type=N'TABLE',@level1name=N'LogMaintenance', @level2type=N'COLUMN',@level2name=N'Status'
GO
