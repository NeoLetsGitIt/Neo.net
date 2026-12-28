-- [Maintenance] 공통 실행 큐   (SQL Server: dbo.uspMaintRunQueue)
--   usp_maint_* 함수가 임시 테이블 tmp_maint_queue 에 채운 명령을 처리하고 결과를 돌려준다.
--     p_execute = false : 실행하지 않는다. status = PLANNED / MANUAL / SKIPPED(사유는 detail)
--     p_execute = true  : seq 순서로 실행하고 log_maintenance 에 1건씩 남긴다. 한 건이 실패해도 다음 건을 계속한다(FAILED).
--                         depends_on 의 선행 작업이 SUCCESS 가 아니면 SKIPPED, 시간 제한을 넘기면 남은 작업은 TIMEOUT.
--   MANUAL : 함수(트랜잭션) 안에서 실행할 수 없는 명령 (VACUUM, REINDEX CONCURRENTLY, ALTER SYSTEM, pg_dump 등). 실행하지 않고 명령만 보여준다.
--   ※ 함수 하나는 트랜잭션 하나다 → 실행한 명령의 잠금이 함수가 끝날 때까지 유지된다. 실패가 있어도 예외 대신 WARNING 을 낸다
--     (예외를 던지면 성공한 작업과 로그까지 되돌려진다).
--   ※ 큰 DB 에서는 계획을 받아 psql 의 \gexec 로 한 건씩(각자 트랜잭션으로) 실행하는 편이 낫다. SQL 인 MANUAL 도 이렇게 실행할 수 있다:
--        SELECT command FROM usp_maint_index() WHERE command IS NOT NULL \gexec
CREATE OR REPLACE FUNCTION usp_maint_queue_create()
RETURNS void
LANGUAGE plpgsql
AS $$
BEGIN
  IF to_regclass('pg_temp.tmp_maint_queue') IS NULL THEN
    CREATE TEMP TABLE tmp_maint_queue (
      seq            integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY,
      database_name  text NOT NULL DEFAULT current_database(),
      object_name    text,
      action         text NOT NULL,
      detail         text,
      command        text,                          -- NULL = 할 일 없음 (SKIPPED)
      manual         boolean NOT NULL DEFAULT false, -- true = 함수 안에서 실행할 수 없음
      depends_on     integer,
      status         text,
      start_time     timestamptz,
      end_time       timestamptz,
      sql_state      text,
      error_message  text
    ) ON COMMIT DELETE ROWS;
  END IF;
  TRUNCATE pg_temp.tmp_maint_queue RESTART IDENTITY;
END;
$$;

CREATE OR REPLACE FUNCTION usp_maint_run_queue(
  p_procedure_name      text,
  p_execute             boolean     DEFAULT false,
  p_time_limit_minutes  integer     DEFAULT NULL,
  p_start_time          timestamptz DEFAULT NULL
)
RETURNS TABLE (
  seq integer, database_name text, object_name text, action text, status text,
  duration_ms bigint, detail text, command text, error_message text
)
LANGUAGE plpgsql
AS $$
#variable_conflict use_column
DECLARE
  v_run_id   uuid := gen_random_uuid();
  v_start    timestamptz := coalesce(p_start_time, clock_timestamp());
  v_started  timestamptz;
  v_log_id   bigint;
  v_status   text;
  v_state    text;
  v_error    text;
  v_failed   integer := 0;
  r          record;
BEGIN
  IF to_regclass('pg_temp.tmp_maint_queue') IS NULL THEN
    RAISE EXCEPTION 'tmp_maint_queue 가 없습니다. usp_maint_queue_create() 를 먼저 부르세요.' USING ERRCODE = 'CF002';
  END IF;

  UPDATE tmp_maint_queue SET status = CASE WHEN command IS NULL THEN 'SKIPPED' ELSE 'MANUAL' END
  WHERE  status IS NULL AND (command IS NULL OR manual);

  IF NOT coalesce(p_execute, false) THEN
    UPDATE tmp_maint_queue SET status = 'PLANNED' WHERE status IS NULL;
  ELSE
    FOR r IN SELECT q.* FROM tmp_maint_queue AS q WHERE q.status IS NULL ORDER BY q.seq LOOP
      IF p_time_limit_minutes IS NOT NULL AND clock_timestamp() >= v_start + make_interval(mins => p_time_limit_minutes) THEN
        UPDATE tmp_maint_queue SET status = 'TIMEOUT', error_message = format('시간 제한(%s분) 초과로 시작하지 않음', p_time_limit_minutes)
        WHERE  status IS NULL;
        EXIT;
      END IF;

      IF r.depends_on IS NOT NULL
         AND EXISTS (SELECT 1 FROM tmp_maint_queue AS d WHERE d.seq = r.depends_on AND d.status IS DISTINCT FROM 'SUCCESS') THEN
        UPDATE tmp_maint_queue SET status = 'SKIPPED', error_message = format('선행 작업(seq %s)이 성공하지 않아 건너뜀', r.depends_on)
        WHERE  seq = r.seq;
        CONTINUE;
      END IF;

      RAISE NOTICE '[%] % %', r.seq, r.action, coalesce(r.object_name, '');
      v_started := clock_timestamp();
      SELECT 'SUCCESS', NULL, NULL INTO v_status, v_state, v_error;

      INSERT INTO log_maintenance (run_id, procedure_name, database_name, object_name, action, detail, command, start_time, status)
      VALUES (v_run_id, p_procedure_name, r.database_name, r.object_name, r.action, r.detail, r.command, v_started, 'RUNNING')
      RETURNING maintenance_log_id INTO v_log_id;

      BEGIN
        EXECUTE r.command;
      EXCEPTION WHEN OTHERS THEN
        v_status := 'FAILED';
        v_state  := SQLSTATE;
        v_error  := SQLERRM;
        v_failed := v_failed + 1;
      END;

      UPDATE log_maintenance SET end_time = clock_timestamp(), status = v_status, sql_state = v_state, error_message = v_error
      WHERE  maintenance_log_id = v_log_id;
      UPDATE tmp_maint_queue
      SET    status = v_status, start_time = v_started, end_time = clock_timestamp(), sql_state = v_state, error_message = v_error
      WHERE  seq = r.seq;
    END LOOP;

    IF v_failed > 0 THEN
      RAISE WARNING '% 건이 실패했습니다. 결과 또는 log_maintenance 를 확인하세요.', v_failed;
    END IF;
  END IF;

  RETURN QUERY
  SELECT q.seq, q.database_name, q.object_name, q.action, q.status,
         (extract(epoch FROM q.end_time - q.start_time) * 1000)::bigint, q.detail, q.command, q.error_message
  FROM   tmp_maint_queue AS q
  ORDER  BY q.seq;
END;
$$;