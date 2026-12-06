CREATE TYPE [dbo].[UT_CATALOG] AS TABLE
(
	[IDX]				INT IDENTITY(1, 1),
	[catalog_name]		SYSNAME		NOT NULL,
	[collation_name]	SYSNAME		NULL,
	[create_date]		DATETIME	NULL
)
GO

CREATE TYPE [dbo].[UT_SCHEMA_TABLE] AS TABLE
(
	[object_id]		INT			NOT NULL,
	[schema_name]	SYSNAME		NOT NULL,
	[table_name]	SYSNAME		NOT NULL,
	[pk_name]		SYSNAME		NOT NULL
)
GO

CREATE TYPE [dbo].[UT_SCHEMA_TABLE_COMPARISON] AS TABLE
(
	[schema_name]		SYSNAME		NOT NULL,
	[table_name]		SYSNAME		NOT NULL,

	[source_object_id]	INT			NULL,
	[source_table_name]	SYSNAME		NULL,
	[target_object_id]	INT			NULL,
	[target_table_name]	SYSNAME		NULL
)
GO


CREATE TYPE [dbo].[UT_SCHEMA_TABLE_COLUMN] AS TABLE
(
	[object_id]		INT			NOT NULL,
	[schema_name]	SYSNAME		NOT NULL,
	[table_name]	SYSNAME		NOT NULL,
	[column_id]		INT			NOT NULL,
	[col_name]		SYSNAME		NOT NULL,
	[col_type]		SYSNAME		NOT NULL,
	[max_length]	SMALLINT	NOT NULL,
	[is_nullable]	BIT			NOT NULL,
	[is_identity]	BIT			NOT NULL,
	[dft_name]		SYSNAME		NULL
)
GO

CREATE TYPE [dbo].[UT_SCHEMA_TABLE_COLUMN_COMPARISON] AS TABLE
(
	[schema_name]			SYSNAME		NOT NULL,
	[table_name]			SYSNAME		NOT NULL,
	[col_name]				SYSNAME		NOT NULL,
	
	[source_column_id]		INT			NULL,
	[source_col_name]		SYSNAME		NULL,
	[source_col_type]		SYSNAME		NULL,
	[source_max_length]		SMALLINT	NULL,
	[source_is_nullable]	BIT			NULL,
	[source_is_identity]	BIT			NULL,
	[source_dft_name]		SYSNAME		NULL,

	[target_column_id]		INT			NULL,
	[target_col_name]		SYSNAME		NULL,
	[target_col_type]		SYSNAME		NULL,
	[target_max_length]		SMALLINT	NULL,
	[target_is_nullable]	BIT			NULL,
	[target_is_identity]	BIT			NULL,
	[target_dft_name]		SYSNAME		NULL
)
GO


CREATE TYPE [dbo].[UT_SCHEMA_INDEX] AS TABLE
(
	[object_id]			INT				NOT NULL,
	[schema_name]		SYSNAME			NOT NULL,
	[table_name]		SYSNAME			NOT NULL,
	[index_id]			INT				NOT NULL,
	[index_name]		SYSNAME			NOT NULL,
	[type]				SYSNAME			NOT NULL,
	[type_desc]			NVARCHAR(MAX)	NOT NULL,
	[is_unique]			BIT				NOT NULL,
	[is_primary_key]	BIT				NOT NULL,
	[has_filter]		BIT				NOT NULL,
	[filter_definition]	NVARCHAR(MAX)	NULL
)
GO

CREATE TYPE [dbo].[UT_SCHEMA_INDEX_COMPARISON] AS TABLE
(
	[schema_name]		SYSNAME			NOT NULL,
	[table_name]		SYSNAME			NOT NULL,
	[index_name]		SYSNAME			NOT NULL,
	
	[source_object_id]			INT				NULL,
	[source_index_id]			INT				NULL,
	[source_type]				SYSNAME			NULL,
	[source_type_desc]			NVARCHAR(MAX)	NULL,
	[source_is_unique]			BIT				NULL,
	[source_is_primary_key]		BIT				NULL,
	[source_has_filter]			BIT				NULL,
	[source_filter_definition]	NVARCHAR(MAX)	NULL,

	[target_object_id]			INT				NULL,
	[target_index_id]			INT				NULL,
	[target_type]				SYSNAME			NULL,
	[target_type_desc]			NVARCHAR(MAX)	NULL,
	[target_is_unique]			BIT				NULL,
	[target_is_primary_key]		BIT				NULL,
	[target_has_filter]			BIT				NULL,
	[target_filter_definition]	NVARCHAR(MAX)	NULL
)
GO


CREATE TYPE [dbo].[UT_SCHEMA_INDEX_COLUMN] AS TABLE
(
	[object_id]				INT			NOT NULL,
	[schema_name]			SYSNAME		NOT NULL,
	[table_name]			SYSNAME		NOT NULL,
	[index_id]				INT			NOT NULL,
	[index_name]			SYSNAME		NOT NULL,
	[column_name]			SYSNAME		NOT NULL,
	[index_column_id]		INT			NOT NULL,
	[column_id]				INT			NOT NULL,
	[key_ordinal]			TINYINT		NOT NULL,
	[is_descending_key]		BIT			NOT NULL,
	[is_included_column]	BIT			NULL
)
GO

CREATE TYPE [dbo].[UT_SCHEMA_INDEX_COLUMN_COMPARISON] AS TABLE
(
	[schema_name]				SYSNAME		NOT NULL,
	[table_name]				SYSNAME		NOT NULL,
	[index_name]				SYSNAME		NOT NULL,
	[index_column_id]			INT			NOT NULL,
	
	[source_object_id]			INT			NULL,
	[source_index_id]			INT			NULL,
	[source_column_name]		SYSNAME		NULL,
	[source_column_id]			INT			NULL,
	[source_key_ordinal]		TINYINT		NULL,
	[source_is_descending_key]	BIT			NULL,
	[source_is_included_column]	BIT			NULL,
	
	[target_object_id]			INT			NULL,
	[target_index_id]			INT			NULL,
	[target_column_name]		SYSNAME		NULL,
	[target_column_id]			INT			NULL,
	[target_key_ordinal]		TINYINT		NULL,
	[target_is_descending_key]	BIT			NULL,
	[target_is_included_column]	BIT			NULL
)
GO


CREATE TYPE [dbo].[UT_SCHEMA_USER_TYPE] AS TABLE
(
	[schema_name]		SYSNAME			NOT NULL,
	[type_name]			SYSNAME			NOT NULL
)
GO

CREATE TYPE [dbo].[UT_SCHEMA_USER_TYPE_COMPARISON] AS TABLE
(
	[schema_name]		SYSNAME			NOT NULL,
	[type_name]			SYSNAME			NOT NULL,

	[source_type_name]	SYSNAME			NULL,

	[target_type_name]	SYSNAME			NULL
)
GO


CREATE TYPE [dbo].[UT_SCHEMA_USER_TYPE_COLUMN] AS TABLE
(
	[schema_name]	SYSNAME		NOT NULL,
	[type_name]		SYSNAME		NOT NULL,
	[column_id]		INT			NOT NULL,
	[column_name]	SYSNAME		NOT NULL,
	[data_type]		SYSNAME		NOT NULL,
	[data_length]	SMALLINT	NOT NULL,
	[is_nullable]	BIT			NOT NULL
)
GO

CREATE TYPE [dbo].[UT_SCHEMA_USER_TYPE_COLUMN_COMPARISON] AS TABLE
(
	[schema_name]			SYSNAME		NOT NULL,
	[type_name]				SYSNAME		NOT NULL,
	[column_id]				INT			NOT NULL,
	
	[source_column_name]	SYSNAME		NULL,
	[source_data_type]		SYSNAME		NULL,
	[source_data_length]	SMALLINT	NULL,
	[source_is_nullable]	BIT			NULL,

	[target_column_name]	SYSNAME		NULL,
	[target_data_type]		SYSNAME		NULL,
	[target_data_length]	SMALLINT	NULL,
	[target_is_nullable]	BIT			NULL
)
GO


CREATE TYPE [dbo].[UT_SCHEMA_PROCEDURE] AS TABLE
(
	[object_id]				INT				NOT NULL,
	[schema_name]			SYSNAME			NOT NULL,
	[procedure_name]		SYSNAME			NOT NULL,
	[procedure_definition]	NVARCHAR(MAX)	NOT NULL
)
GO

CREATE TYPE [dbo].[UT_SCHEMA_PROCEDURE_COMPARISON] AS TABLE
(
	[schema_name]					SYSNAME			NOT NULL,
	[procedure_name]				SYSNAME			NOT NULL,
	
	[source_procedure_definition]	NVARCHAR(MAX)	NULL,
	[target_procedure_definition]	NVARCHAR(MAX)	NULL
)
GO


CREATE TYPE [dbo].[UT_SCHEMA_FUNCTION] AS TABLE
(
	[object_id]				INT				NOT NULL,
	[schema_name]			SYSNAME			NOT NULL,
	[function_name]			SYSNAME			NOT NULL,
	[function_definition]	NVARCHAR(MAX)	NOT NULL
)
GO

CREATE TYPE [dbo].[UT_SCHEMA_FUNCTION_COMPARISON] AS TABLE
(
	[schema_name]					SYSNAME			NOT NULL,
	[function_name]					SYSNAME			NOT NULL,
	
	[source_function_definition]	NVARCHAR(MAX)	NULL,
	[target_function_definition]	NVARCHAR(MAX)	NULL
)
GO


CREATE TYPE [dbo].[UT_SCHEMA_SEQUENCE] AS TABLE
(
	[object_id]				INT				NOT NULL,
	[schema_name]			SYSNAME			NOT NULL,
	[sequence_name]			SYSNAME			NOT NULL,
	[data_type]				SYSNAME			NOT NULL,
	[start_value]			SQL_VARIANT		NOT NULL,
	[increment]				SQL_VARIANT		NOT NULL,
	[minimum_value]			SQL_VARIANT		NOT NULL,
	[maximum_value]			SQL_VARIANT		NOT NULL,
	[cache_size]			INT				NULL
)
GO

CREATE TYPE [dbo].[UT_SCHEMA_SEQUENCE_COMPARISON] AS TABLE
(
	[schema_name]					SYSNAME			NOT NULL,
	[sequence_name]					SYSNAME			NOT NULL,
	
	[source_data_type]				SYSNAME			NULL,
	[source_start_value]			SQL_VARIANT		NULL,
	[source_increment]				SQL_VARIANT		NULL,
	[source_minimum_value]			SQL_VARIANT		NULL,
	[source_maximum_value]			SQL_VARIANT		NULL,
	[source_cache_size]				INT				NULL,

	[target_data_type]				SYSNAME			NULL,
	[target_start_value]			SQL_VARIANT		NULL,
	[target_increment]				SQL_VARIANT		NULL,
	[target_minimum_value]			SQL_VARIANT		NULL,
	[target_maximum_value]			SQL_VARIANT		NULL,
	[target_cache_size]				INT				NULL
)
GO


CREATE TYPE [dbo].[UT_SCHEMA_TRIGGER] AS TABLE
(
	[object_id]				INT				NOT NULL,
	[schema_name]			SYSNAME			NOT NULL,
	[trigger_name]			SYSNAME			NOT NULL,
	[trigger_definition]	NVARCHAR(MAX)	NOT NULL
)
GO

CREATE TYPE [dbo].[UT_SCHEMA_TRIGGER_COMPARISON] AS TABLE
(
	[schema_name]					SYSNAME		NOT NULL,
	[trigger_name]					SYSNAME		NOT NULL,
	
	[source_trigger_definition]	NVARCHAR(MAX)	NULL,
	[target_trigger_definition]	NVARCHAR(MAX)	NULL
)
GO

CREATE TYPE [dbo].[UT_OBJECT_TYPE_COUNT] AS TABLE
(
		IDX			INT IDENTITY(1, 1),
		TYPE		NVARCHAR(MAX),
		ROWS		INT
)
GO

CREATE TYPE [dbo].[UT_OBJECT_TYPE_COUNT2] AS TABLE
(
		IDX			INT IDENTITY(1, 1),
		TYPE		NVARCHAR(MAX),
		ROWS		INT
)
GO