-- uspLogErrorHandle logs error information in the ErrorLog table about the 
-- error that caused execution to jump to the CATCH block of a 
-- TRY...CATCH construct. This should be executed from within the scope 
-- of a CATCH block otherwise it will return without inserting error 
-- information. 
CREATE PROCEDURE [dbo].[uspLogErrorHandle]
    @ERROR_NUMBER       INT,
    @ERROR_SEVERITY     INT,
    @ERROR_STATE        INT,
    @ERROR_PROCEDURE    NVARCHAR(128),
    @ERROR_LINE         INT,
    @ERROR_MESSAGE      NVARCHAR(2048),
    @CALLER             NVARCHAR(MAX),
    @ErrorLogID         INT = 0 OUTPUT -- contains the ErrorLogID of the row inserted
AS                               -- by uspLogError in the ErrorLog table
BEGIN
    SET NOCOUNT ON;

    -- Output parameter value of 0 indicates that error 
    -- information was not logged
    SET @ErrorLogID = 0;

    BEGIN TRY
        -- Return if there is no error information to log
        IF ERROR_NUMBER() IS NULL
            RETURN;

        -- 트랜잭션이 열려 있으면(호출자가 연 것 포함) 먼저 롤백한다. 커밋할 수 없는 상태에서는 기록할 수 없고,
        -- 커밋할 수 있어도 나중에 롤백되면 기록이 함께 사라지기 때문이다. 롤백한 뒤 기록하고 아래에서 오류를 다시 낸다.
        IF XACT_STATE() <> 0
            ROLLBACK;

        -- PROCEDURE NAME
        SET @ERROR_PROCEDURE = IIF(
                @ERROR_PROCEDURE IS NULL OR @ERROR_PROCEDURE LIKE '%uspLogErrorHandle',
                @CALLER, @ERROR_PROCEDURE)

        -- Root Log ID
        DECLARE @ROOT_LOG_ID_NAME   NVARCHAR(MAX)   = 'RootLogID'
        DECLARE @RootLogID          BIGINT          = NULL
        DECLARE @ERROR_FORMAT       NVARCHAR(MAX)   = NULL

        DECLARE @HasRootLogId       BIT             = IIF(CHARINDEX('@' + @ROOT_LOG_ID_NAME, @ERROR_MESSAGE) > 0, 1, 0)


        -- Leaf Log
        IF @HasRootLogId = 1
        BEGIN
            SET @RootLogID = 
                    CAST(
                        SUBSTRING(
                            @ERROR_MESSAGE,
                            CHARINDEX(
                                '@' + @ROOT_LOG_ID_NAME + ':',
                                @ERROR_MESSAGE
                            ) + LEN('(' + @ROOT_LOG_ID_NAME + ':'),
                            9999
                        )
                        AS BIGINT)
        END


        -- INSERT
        INSERT [dbo].[LogError] 
            (
                [UserName], 
                [ErrorNumber], 
                [ErrorSeverity], 
                [ErrorState], 
                [ErrorProcedure], 
                [ErrorLine], 
                [ErrorMessage],
                [NestLevel],
                [RootErrorLogID]
            ) 
        VALUES 
            (
                CONVERT(sysname, CURRENT_USER), 
                @ERROR_NUMBER,
                @ERROR_SEVERITY,
                @ERROR_STATE,
                @ERROR_PROCEDURE,
                @ERROR_LINE,
                @ERROR_MESSAGE,
                @@NESTLEVEL,
                @RootLogId
            );
        -- Pass back the ErrorLogID of the row inserted
        SET @ErrorLogID = @@IDENTITY;

        IF @HasRootLogId = 0
        BEGIN
            SET @RootLogID = @ErrorLogID

            UPDATE  dbo.LogError
            SET     RootErrorLogID = @RootLogID
            WHERE   ErrorLogID = @RootLogID
        END

        SET @ERROR_FORMAT = 
                SPACE(@@NESTLEVEL - 1) +
                CASE WHEN @@NESTLEVEL = 1 THEN '' ELSE 'L' END +
                N'[%s(line:%d)], %s' +
                IIF(@HasRootLogId = 1, '', ' @' + @ROOT_LOG_ID_NAME + ':%I64d')
        
        -- RAISE ERROR!!
        RAISERROR(
            @ERROR_FORMAT,
            @ERROR_SEVERITY,
            @ERROR_NUMBER,
            @ERROR_PROCEDURE,
            @ERROR_LINE,
            @ERROR_MESSAGE,
            @RootLogID);
        
    END TRY
    BEGIN CATCH
        THROW;
        /*
        PRINT 'An error occurred in stored procedure uspLogError: ';
        EXECUTE [dbo].[uspLogErrorPrint];
        RETURN -1;
        */
    END CATCH
END