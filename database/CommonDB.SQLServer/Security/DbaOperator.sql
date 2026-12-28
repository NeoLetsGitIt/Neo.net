-- [Security] 유지보수 실행 역할 (DbaReader 를 포함)
--   uspMaint* 의 계획(@Execute = 0)을 보고, 점검을 바로 수집할 수 있다.
--   @Execute = 1 은 부른 사람의 권한으로 실행되므로 이 역할만으로는 백업 · 인덱스 작업이 실패한다.
--   실제 실행은 uspMonInstallJobs 가 등록한 Agent 작업을 시작해서 한다 (dbo.uspSecGrantAccess 가 msdb SQLAgentOperatorRole 을 준다).
--   → 정해 둔 명령만 돌릴 수 있고, sysadmin 이나 db_owner 를 줄 필요가 없다.
CREATE ROLE [DbaOperator]
GO

ALTER ROLE [DbaReader] ADD MEMBER [DbaOperator]
GO

GRANT EXECUTE ON [dbo].[uspMaintBackup] TO [DbaOperator]
GO
GRANT EXECUTE ON [dbo].[uspMaintCleanupHistory] TO [DbaOperator]
GO
GRANT EXECUTE ON [dbo].[uspMaintDatabaseOption] TO [DbaOperator]
GO
GRANT EXECUTE ON [dbo].[uspMaintIndex] TO [DbaOperator]
GO
GRANT EXECUTE ON [dbo].[uspMaintIntegrityCheck] TO [DbaOperator]
GO
GRANT EXECUTE ON [dbo].[uspMaintLogFile] TO [DbaOperator]
GO
GRANT EXECUTE ON [dbo].[uspMaintQueryStore] TO [DbaOperator]
GO
GRANT EXECUTE ON [dbo].[uspMaintRestore] TO [DbaOperator]
GO
GRANT EXECUTE ON [dbo].[uspMaintRestoreTest] TO [DbaOperator]
GO
GRANT EXECUTE ON [dbo].[uspMaintStatistics] TO [DbaOperator]
GO
GRANT EXECUTE ON [dbo].[uspMonCollectHealth] TO [DbaOperator]
GO
GRANT EXECUTE ON [dbo].[uspMonCollectPerf] TO [DbaOperator]
GO
