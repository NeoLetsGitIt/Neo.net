-- [Config] 호스트 이름 → 설정용 서버 ID
--   @HostName 이 NULL / '' / '*' 이면 전역(0)을 돌려준다 (server_type 은 인자 그대로).
--   그 외에는 ConfigServer 에서 찾는다. @ServerType 이 NULL 이면 그 호스트의 모든 종류가 나오므로
--   호출하는 쪽에서 행 수(0 = 미등록, 2 이상 = server_type 을 지정해야 함)를 확인한다.
CREATE FUNCTION [dbo].[ufnConfigServer]
(
	@HostName	NVARCHAR(100),
	@ServerType	TINYINT
)
RETURNS TABLE
AS
RETURN
(
	SELECT	config_server_id = 0, server_type = @ServerType
	WHERE	ISNULL(LTRIM(RTRIM(@HostName)), N'') IN (N'', N'*')
	UNION ALL
	SELECT	s.config_server_id, s.server_type
	FROM	dbo.ConfigServer AS s
	WHERE	ISNULL(LTRIM(RTRIM(@HostName)), N'') NOT IN (N'', N'*')
	AND		s.host_name = @HostName
	AND		(@ServerType IS NULL OR s.server_type = @ServerType)
)
GO
