-- [Maintenance] 공통 실행 큐   (SQL Server: dbo.uspMaintRunQueue)
--   usp_maint_* 가 임시 테이블 tmp_maint_queue 에 채운 명령을 처리하고 결과를 마지막 결과셋으로 돌려준다.
--     p_execute = FALSE : 실행하지 않는다. status = PLANNED / MANUAL / SKIPPED(사유는 detail)
--     p_execute = TRUE  : seq 순서로 실행하고 log_maintenance 에 1건씩 남긴다. 한 건이 실패해도 다음 건을 계속한다(FAILED).
--                         depends_on 의 선행 작업이 SUCCESS 가 아니면 SKIPPED, 시간 제한을 넘기면 남은 작업은 TIMEOUT.
--   MANUAL : 프로시저 안에서 실행할 수 없는 명령 (셸 명령, 준비된 문장으로 쓸 수 없는 SQL). 실행하지 않고 명령만 보여준다.
--   ANALYZE / CHECK TABLE 은 자기 결과셋을 돌려주고 손상이 있어도 오류를 내지 않는다 → CHECK 는 SUCCESS 대신 CHECKED 로 남긴다 (Msg_text 를 확인).
--   DDL 은 자동 커밋된다. 트랜잭션 안에서 부르지 않는다.
DROP PROCEDURE IF EXISTS usp_maint_queue_create;
DROP PROCEDURE IF EXISTS usp_maint_run_queue;

DELIMITER //
CREATE PROCEDURE usp_maint_queue_create()
BEGIN
  DROP TEMPORARY TABLE IF EXISTS tmp_maint_queue;
  CREATE TEMPORARY TABLE tmp_maint_queue (
    seq            INT NOT NULL AUTO_INCREMENT PRIMARY KEY,
    database_name  VARCHAR(64) NOT NULL,
    object_name    VARCHAR(300) NULL,
    `action`       VARCHAR(40) NOT NULL,
    detail         TEXT NULL,
    command        TEXT NULL,                       -- NULL = 할 일 없음 (SKIPPED)
    is_manual      BOOLEAN NOT NULL DEFAULT FALSE,  -- TRUE = 프로시저 안에서 실행할 수 없음
    depends_on     INT NULL,
    `status`       VARCHAR(20) NULL,
    start_time     DATETIME(3) NULL,
    end_time       DATETIME(3) NULL,
    error_message  TEXT NULL
  ) ENGINE = InnoDB DEFAULT CHARSET = utf8mb4 COLLATE = utf8mb4_0900_ai_ci;
END//

CREATE PROCEDURE usp_maint_run_queue(
  IN p_procedure_name      VARCHAR(128),
  IN p_execute             BOOLEAN,
  IN p_time_limit_minutes  INT,
  IN p_start_time          DATETIME(3)      -- UTC. NULL = 지금
)
BEGIN
  DECLARE v_run_id   CHAR(36) DEFAULT UUID();
  DECLARE v_start    DATETIME(3) DEFAULT COALESCE(p_start_time, UTC_TIMESTAMP(3));
  DECLARE v_seq      INT DEFAULT 0;
  DECLARE v_depends  INT;
  DECLARE v_action   VARCHAR(40);
  DECLARE v_status   VARCHAR(20);
  DECLARE v_dep_ok   VARCHAR(20);
  DECLARE v_state    VARCHAR(5);
  DECLARE v_error    TEXT;
  DECLARE v_log_id   BIGINT;
  DECLARE v_started  DATETIME(3);

  UPDATE tmp_maint_queue SET `status` = IF(command IS NULL, 'SKIPPED', 'MANUAL') WHERE `status` IS NULL AND (command IS NULL OR is_manual);

  IF NOT COALESCE(p_execute, FALSE) THEN
    UPDATE tmp_maint_queue SET `status` = 'PLANNED' WHERE `status` IS NULL;
  ELSE
    queue_loop: LOOP
      SET v_seq = NULL;
      SELECT MIN(q.seq) INTO v_seq FROM tmp_maint_queue AS q WHERE q.`status` IS NULL;
      IF v_seq IS NULL THEN
        LEAVE queue_loop;
      END IF;
      IF p_time_limit_minutes IS NOT NULL AND UTC_TIMESTAMP(3) >= v_start + INTERVAL p_time_limit_minutes MINUTE THEN
        UPDATE tmp_maint_queue SET `status` = 'TIMEOUT', error_message = CONCAT('시간 제한(', p_time_limit_minutes, '분) 초과로 시작하지 않음') WHERE `status` IS NULL;
        LEAVE queue_loop;
      END IF;

      SELECT q.depends_on, q.`action`, q.command INTO v_depends, v_action, @neo_maint_sql FROM tmp_maint_queue AS q WHERE q.seq = v_seq;
      IF v_depends IS NOT NULL THEN
        SET v_dep_ok = NULL;
        SELECT q.`status` INTO v_dep_ok FROM tmp_maint_queue AS q WHERE q.seq = v_depends;
        IF NOT (v_dep_ok <=> 'SUCCESS') THEN
          UPDATE tmp_maint_queue SET `status` = 'SKIPPED', error_message = CONCAT('선행 작업(seq ', v_depends, ')이 성공하지 않아 건너뜀') WHERE seq = v_seq;
          ITERATE queue_loop;
        END IF;
      END IF;

      SET v_started = UTC_TIMESTAMP(3), v_status = IF(v_action = 'CHECK', 'CHECKED', 'SUCCESS'), v_state = NULL, v_error = NULL;
      INSERT INTO log_maintenance (run_id, procedure_name, database_name, object_name, `action`, detail, command, start_time, `status`, login_name)
      SELECT v_run_id, p_procedure_name, q.database_name, q.object_name, q.`action`, q.detail, q.command, v_started, 'RUNNING', SESSION_USER() FROM tmp_maint_queue AS q WHERE q.seq = v_seq;
      SET v_log_id = LAST_INSERT_ID();

      BEGIN
        DECLARE EXIT HANDLER FOR SQLEXCEPTION
        BEGIN
          GET DIAGNOSTICS CONDITION 1 v_state = RETURNED_SQLSTATE, v_error = MESSAGE_TEXT;
          SET v_status = 'FAILED';
        END;
        PREPARE neo_maint_stmt FROM @neo_maint_sql;
        EXECUTE neo_maint_stmt;
        DEALLOCATE PREPARE neo_maint_stmt;
      END;

      UPDATE log_maintenance SET end_time = UTC_TIMESTAMP(3), `status` = v_status, sql_state = v_state, error_message = v_error WHERE maintenance_log_id = v_log_id;
      UPDATE tmp_maint_queue SET `status` = v_status, start_time = v_started, end_time = UTC_TIMESTAMP(3), error_message = v_error WHERE seq = v_seq;
    END LOOP;
    SET @neo_maint_sql = NULL;
  END IF;

  SELECT q.seq, q.database_name, q.object_name, q.`action`, q.`status`, TIMESTAMPDIFF(MICROSECOND, q.start_time, q.end_time) DIV 1000 AS duration_ms, q.detail, q.command, q.error_message
  FROM   tmp_maint_queue AS q
  ORDER  BY q.seq;
END//

DELIMITER ;