-- [Security] 진단 조회 역할
--   uspPerf* 진단과 점검 · 성능 · 유지보수 기록 조회만 할 수 있다. 바꾸는 작업은 없다.
--   이 역할은 이 DB 안의 권한이다. DMV 와 msdb 를 읽는 서버 권한까지 한 번에 주려면 dbo.uspSecGrantAccess 를 쓴다.
CREATE ROLE [DbaReader]
GO

GRANT EXECUTE ON [dbo].[uspPerfCpu] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfHealth] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfIndex] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfInstanceConfig] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfIo] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfLocking] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfMemory] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfQueryPlan] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfQueryStore] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfSession] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfSnapshotDelta] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfStatistics] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfTempDb] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfTransactionLog] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspPerfWaits] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspMonComparePerf] TO [DbaReader]
GO
GRANT EXECUTE ON [dbo].[uspMaintDatabaseList] TO [DbaReader]
GO
GRANT SELECT ON [dbo].[LogHealthCheck] TO [DbaReader]
GO
GRANT SELECT ON [dbo].[LogPerfMetric] TO [DbaReader]
GO
GRANT SELECT ON [dbo].[LogMaintenance] TO [DbaReader]
GO
GRANT SELECT ON [dbo].[LogError] TO [DbaReader]
GO
