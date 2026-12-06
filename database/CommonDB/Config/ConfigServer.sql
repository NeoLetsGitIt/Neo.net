-- [Config] 설정을 받는 서버 등록 정보
--   config_server_id 0 은 "전역 설정" 을 뜻하는 예약 값이라 이 테이블에는 없다 (IDENTITY 는 1 부터).
--   server_type 은 응용 프로그램이 정하는 서버 종류 번호 (예: 1 World, 2 Arena, 4 Login ...).
--   같은 호스트가 여러 서버 종류를 띄울 수 있어 (host_name, server_type) 이 유일하다.
CREATE TABLE [dbo].[ConfigServer](
	[config_server_id]	INT				IDENTITY(1,1)	NOT NULL,
	[server_type]		TINYINT			NOT NULL,
	[host_name]			NVARCHAR(100)	NOT NULL,
	[server_no]			INT				NULL,
	[registered_time]	DATETIME2(0)	NOT NULL,
 CONSTRAINT [PK_ConfigServer] PRIMARY KEY CLUSTERED ([config_server_id] ASC),
 CONSTRAINT [UX_ConfigServer_host_name_server_type] UNIQUE NONCLUSTERED ([host_name] ASC, [server_type] ASC)
) ON [PRIMARY]
GO

ALTER TABLE [dbo].[ConfigServer] ADD CONSTRAINT [DF_ConfigServer_registered_time] DEFAULT (SYSDATETIME()) FOR [registered_time]
GO

EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'설정을 받는 서버. config_server_id 0(전역)은 예약 값이라 행이 없다.' , @level0type=N'SCHEMA',@level0name=N'dbo', @level1type=N'TABLE',@level1name=N'ConfigServer'
GO
