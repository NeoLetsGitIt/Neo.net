-- [Config] 서버에 실제로 적용되는 설정 노드 (전역 + 지역, 같은 경로는 지역 우선)
--   @ConfigServerId 0 이면 전역만. @Channel NULL 이면 모든 채널.
--   source : 'global' / 'local'
CREATE FUNCTION [dbo].[ufnConfigEffective]
(
	@ConfigServerId	INT,
	@ServerType		TINYINT,
	@Channel		NVARCHAR(100)
)
RETURNS TABLE
AS
RETURN
(
	SELECT	e.node_id, e.config_server_id, e.server_type, e.channel, e.full_key, e.parent_key, e.depth,
			e.[key], e.[type], e.type_desc, e.[value], e.ordinal, e.updated, e.updated_by,
			source = CAST(IIF(e.config_server_id = 0, 'global', 'local') AS VARCHAR(6))
	FROM
	(
		SELECT	k.node_id, k.config_server_id, k.server_type, k.channel, k.full_key, k.parent_key, k.depth,
				k.[key], k.[type], k.type_desc, k.[value], k.ordinal, k.updated, k.updated_by,
				rn = ROW_NUMBER() OVER (PARTITION BY k.channel, k.full_key ORDER BY k.config_server_id DESC)
		FROM	dbo.ConfigKeyValue AS k
		WHERE	k.config_server_id IN (0, @ConfigServerId)
		AND		k.server_type = @ServerType
		AND		(@Channel IS NULL OR k.channel = @Channel)
	) AS e
	WHERE	e.rn = 1
)
GO

/* TEST CODE
SELECT * FROM dbo.ufnConfigEffective(0, 1, NULL) ORDER BY channel, full_key
*/
