-- 생성 SP(*.g.sql)의 CATCH 블록이 부르는 오류 기록 프로시저 — 서비스 DB 단독용 최소판.
-- CommonDB 와 같은 DB 에 배포해 이미 dbo.uspLogErrorHandle 이 있으면 아무것도 바꾸지 않는다 (그쪽이 우선).
-- 생성기는 *.g.sql 만 관리하므로 이 파일은 그대로 남는다 (docs/ENTITY_CODEGEN.md §11.4).
IF OBJECT_ID(N'dbo.StarterErrorLog', N'U') IS NULL
    CREATE TABLE dbo.StarterErrorLog
    (
        ErrorLogID      INT IDENTITY(1, 1)  NOT NULL CONSTRAINT PK_StarterErrorLog PRIMARY KEY,
        ErrorTime       DATETIME2(3)        NOT NULL CONSTRAINT DF_StarterErrorLog_ErrorTime DEFAULT SYSUTCDATETIME(),
        ErrorNumber     INT                 NOT NULL,
        ErrorSeverity   INT                 NULL,
        ErrorState      INT                 NULL,
        ErrorProcedure  NVARCHAR(128)       NULL,
        ErrorLine       INT                 NULL,
        ErrorMessage    NVARCHAR(2048)      NOT NULL
    );
GO

IF OBJECT_ID(N'dbo.uspLogErrorHandle', N'P') IS NULL
    EXEC (N'
CREATE PROCEDURE dbo.uspLogErrorHandle
    @ERROR_NUMBER       INT,
    @ERROR_SEVERITY     INT,
    @ERROR_STATE        INT,
    @ERROR_PROCEDURE    NVARCHAR(128),
    @ERROR_LINE         INT,
    @ERROR_MESSAGE      NVARCHAR(2048),
    @CALLER             NVARCHAR(MAX),
    @ErrorLogID         INT = 0 OUTPUT
AS
BEGIN
    SET NOCOUNT ON;
    SET @ErrorLogID = 0;

    -- 되돌릴 수 없는 트랜잭션 안에서는 기록할 수 없다 (호출 SP 가 이미 ROLLBACK 한 뒤에 부른다)
    IF XACT_STATE() <> 0
        RETURN;

    INSERT dbo.StarterErrorLog (ErrorNumber, ErrorSeverity, ErrorState, ErrorProcedure, ErrorLine, ErrorMessage)
    VALUES (@ERROR_NUMBER, @ERROR_SEVERITY, @ERROR_STATE, ISNULL(@ERROR_PROCEDURE, LEFT(@CALLER, 128)), @ERROR_LINE, @ERROR_MESSAGE);

    SET @ErrorLogID = CAST(SCOPE_IDENTITY() AS INT);
END');
GO
