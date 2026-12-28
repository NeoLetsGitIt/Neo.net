-- [Monitor] 구간별 성능 지표 (이전 수집부터 이번 수집까지의 증가분)
--   dbo.uspMonCollectPerf 가 기록하고 dbo.uspMonComparePerf 가 평소 값과 비교한다.
--     SNAPSHOT : 수집 1회당 1행 (구간 길이 합계를 구할 때 쓴다)
--     WAIT     : MetricCount = 대기 횟수,  TimeMs = 대기 시간,    Amount = signal 대기(ms)
--     IO       : MetricCount = I/O 횟수,   TimeMs = 지연 합계,    Amount = 바이트
--     QUERY    : MetricCount = 실행 횟수,  TimeMs = 경과 시간,    Amount = CPU(ms)      MetricName = query_hash
--     COUNTER  : MetricCount = 증가분 (초당 값 = MetricCount / ElapsedSec)
--     GAUGE    : Amount = 수집 시점의 값
--   보존 기간 정리는 dbo.uspMaintCleanupHistory @PerfMetricDays.
CREATE TABLE [dbo].[LogPerfMetric](
	[PerfMetricID]		BIGINT				IDENTITY(1,1)	NOT NULL,
	[CollectTime]		DATETIME2(3)		NOT NULL,
	[ElapsedSec]		DECIMAL(18,3)		NOT NULL,
	[Category]			VARCHAR(10)			NOT NULL,
	[MetricName]		NVARCHAR(300)		NOT NULL,
	[MetricCount]		BIGINT				NOT NULL,
	[TimeMs]			BIGINT				NOT NULL,
	[Amount]			BIGINT				NOT NULL,
	[Detail]			NVARCHAR(1000)		NULL,
 CONSTRAINT [PK_LogPerfMetric_PerfMetricID] PRIMARY KEY CLUSTERED
(
	[PerfMetricID] ASC
)
) ON [PRIMARY]
GO

CREATE NONCLUSTERED INDEX [IX_LogPerfMetric_CollectTime] ON [dbo].[LogPerfMetric] ([CollectTime] ASC) INCLUDE ([Category], [MetricName], [ElapsedSec], [MetricCount], [TimeMs], [Amount])
GO

EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'구간별 성능 지표. dbo.uspMonCollectPerf 가 이전 수집과의 차이를 기록.' , @level0type=N'SCHEMA',@level0name=N'dbo', @level1type=N'TABLE',@level1name=N'LogPerfMetric'
GO
