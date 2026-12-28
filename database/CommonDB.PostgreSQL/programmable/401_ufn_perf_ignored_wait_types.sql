-- [Performance] 무해한(idle / background) 대기 목록   (SQL Server: dbo.ufnPerfIgnoredWaitTypes)
--   wait_event 가 '*' 이면 그 종류 전부. Activity = 할 일을 기다리는 배경 프로세스, ClientRead = 다음 명령을 기다리는 세션.
CREATE OR REPLACE FUNCTION ufn_perf_ignored_wait_types()
RETURNS TABLE (wait_event_type text, wait_event text)
LANGUAGE sql
IMMUTABLE
AS $$
  VALUES ('Activity', '*'), ('Client', 'ClientRead'), ('Client', 'WalSenderWaitForWAL'), ('Timeout', 'PgSleep'),
         ('Timeout', 'VacuumDelay'), ('Timeout', 'CheckpointWriteDelay'), ('Extension', 'Extension');
$$;