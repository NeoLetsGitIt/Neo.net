-- [Monitor] 마지막 수집 시점의 누적값 (다음 수집에서 증가분을 구하기 위한 것)
--   dbo.uspMonCollectPerf 가 수집할 때마다 통째로 바꾼다. 직접 고치지 않는다.
CREATE TABLE [dbo].[PerfMetricState](
	[Category]			VARCHAR(10)			NOT NULL,
	[MetricName]		NVARCHAR(300)		NOT NULL,
	[CollectTime]		DATETIME2(3)		NOT NULL,
	[MetricCount]		BIGINT				NOT NULL,
	[TimeMs]			BIGINT				NOT NULL,
	[Amount]			BIGINT				NOT NULL,
 CONSTRAINT [PK_PerfMetricState_Category_MetricName] PRIMARY KEY CLUSTERED
(
	[Category] ASC,
	[MetricName] ASC
)
) ON [PRIMARY]
GO

EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'마지막 수집 시점의 누적값. dbo.uspMonCollectPerf 전용.' , @level0type=N'SCHEMA',@level0name=N'dbo', @level1type=N'TABLE',@level1name=N'PerfMetricState'
GO
