-- SharePoint 管理者 機能カタログ のテーブル定義 (何度流しても同じ結果になる)
-- 「GO」だけの行で区切って 1 塊ずつ実行する。

IF OBJECT_ID(N'dbo.SchemaInfo', N'U') IS NULL
CREATE TABLE dbo.SchemaInfo (
    SchemaVersion INT       NOT NULL,
    AppliedAt     DATETIME2 NOT NULL CONSTRAINT DF_SchemaInfo_AppliedAt DEFAULT SYSDATETIME()
);
GO

-- 取得元 (MS Learn の目次 toc.json と、コマンドレットのモジュール一覧ページ)
IF OBJECT_ID(N'dbo.Source', N'U') IS NULL
CREATE TABLE dbo.Source (
    SourceId  INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_Source PRIMARY KEY,
    Name      NVARCHAR(200)  NOT NULL CONSTRAINT UQ_Source_Name UNIQUE,
    Kind      NVARCHAR(20)   NOT NULL,          -- Toc / Module
    Url       NVARCHAR(1000) NOT NULL,
    Enabled   BIT            NOT NULL CONSTRAINT DF_Source_Enabled DEFAULT 1,
    SortOrder INT            NOT NULL CONSTRAINT DF_Source_SortOrder DEFAULT 0,
    Note      NVARCHAR(1000) NOT NULL CONSTRAINT DF_Source_Note DEFAULT N''
);
GO

-- 定義の版。Learn からの反映・手動の編集・巻き戻し・初期取込のたびに 1 つ増える
IF OBJECT_ID(N'dbo.DefinitionVersion', N'U') IS NULL
CREATE TABLE dbo.DefinitionVersion (
    VersionId    INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_DefinitionVersion PRIMARY KEY,
    VersionNo    INT            NOT NULL CONSTRAINT UQ_DefinitionVersion_No UNIQUE,
    CreatedAt    DATETIME2      NOT NULL,
    CreatedBy    NVARCHAR(200)  NOT NULL,
    VersionKind  NVARCHAR(20)   NOT NULL,       -- LearnSync / Seed / Import / ManualEdit / Revert
    RunId        INT            NULL,
    Comment      NVARCHAR(2000) NOT NULL CONSTRAINT DF_DefinitionVersion_Comment DEFAULT N'',
    AddedCount   INT            NOT NULL CONSTRAINT DF_DefinitionVersion_Added DEFAULT 0,
    ChangedCount INT            NOT NULL CONSTRAINT DF_DefinitionVersion_Changed DEFAULT 0,
    RemovedCount INT            NOT NULL CONSTRAINT DF_DefinitionVersion_Removed DEFAULT 0
);
GO

-- MS Learn からの取得 1 回分 (取得 → 差分の確認 → 反映 / 破棄)
IF OBJECT_ID(N'dbo.UpdateRun', N'U') IS NULL
CREATE TABLE dbo.UpdateRun (
    RunId       INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_UpdateRun PRIMARY KEY,
    StartedAt   DATETIME2      NOT NULL,
    FinishedAt  DATETIME2      NULL,
    RunStatus   NVARCHAR(20)   NOT NULL,        -- Fetching / Review / NoChange / Applied / Discarded / Superseded / Failed / Cancelled
    CreatedBy   NVARCHAR(200)  NOT NULL,
    Options     NVARCHAR(400)  NOT NULL CONSTRAINT DF_UpdateRun_Options DEFAULT N'',
    Tried       INT            NOT NULL CONSTRAINT DF_UpdateRun_Tried DEFAULT 0,
    Succeeded   INT            NOT NULL CONSTRAINT DF_UpdateRun_Succeeded DEFAULT 0,
    FailedCount INT            NOT NULL CONSTRAINT DF_UpdateRun_Failed DEFAULT 0,
    Message     NVARCHAR(MAX)  NOT NULL CONSTRAINT DF_UpdateRun_Message DEFAULT N'',
    VersionId   INT            NULL,
    AppliedBy   NVARCHAR(200)  NULL,
    AppliedAt   DATETIME2      NULL
);
GO

IF OBJECT_ID(N'dbo.FetchLog', N'U') IS NULL
CREATE TABLE dbo.FetchLog (
    RunId      INT            NOT NULL,
    Seq        INT            NOT NULL,
    Url        NVARCHAR(1000) NOT NULL,
    HttpStatus INT            NOT NULL,
    Error      NVARCHAR(1000) NULL,
    ElapsedMs  INT            NOT NULL,
    CONSTRAINT PK_FetchLog PRIMARY KEY (RunId, Seq)
);
GO

-- 確認待ちの差分。反映するまで現在値は変わらない
IF OBJECT_ID(N'dbo.StagedChange', N'U') IS NULL
CREATE TABLE dbo.StagedChange (
    StagedId   INT IDENTITY(1,1) NOT NULL CONSTRAINT PK_StagedChange PRIMARY KEY,
    RunId      INT            NOT NULL,
    ItemKind   NVARCHAR(10)   NOT NULL,         -- Feature / Cmdlet
    ItemKey    NVARCHAR(450)  NOT NULL,
    ItemName   NVARCHAR(500)  NOT NULL,
    ChangeType NVARCHAR(20)   NOT NULL,
    IsMinor    BIT            NOT NULL,
    FieldsJson NVARCHAR(MAX)  NOT NULL,
    BeforeJson NVARCHAR(MAX)  NULL,
    AfterJson  NVARCHAR(MAX)  NULL,
    Selected   BIT            NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_StagedChange_Run')
CREATE INDEX IX_StagedChange_Run ON dbo.StagedChange (RunId);
GO

-- 機能の定義 (現在値)。Learn の記事 1 本 = 1 行
IF OBJECT_ID(N'dbo.Feature', N'U') IS NULL
CREATE TABLE dbo.Feature (
    FeatureKey           NVARCHAR(450)  NOT NULL CONSTRAINT PK_Feature PRIMARY KEY,
    SourceName           NVARCHAR(200)  NOT NULL,
    SortOrder            INT            NOT NULL,
    CategoryEn           NVARCHAR(1000) NOT NULL,
    CategoryJa           NVARCHAR(1000) NOT NULL,
    TitleEn              NVARCHAR(500)  NOT NULL,
    TitleJa              NVARCHAR(500)  NOT NULL,
    DescriptionEn        NVARCHAR(4000) NOT NULL,
    DescriptionJa        NVARCHAR(4000) NOT NULL,
    MsDate               NVARCHAR(10)   NULL,
    UpdatedAt            NVARCHAR(10)   NULL,
    GitCommit            NVARCHAR(64)   NULL,
    Topic                NVARCHAR(100)  NULL,
    Service              NVARCHAR(100)  NULL,
    Subservice           NVARCHAR(100)  NULL,
    SectionsEnJson       NVARCHAR(MAX)  NOT NULL,
    SectionsJaJson       NVARCHAR(MAX)  NOT NULL,
    CmdletsJson          NVARCHAR(MAX)  NOT NULL,
    TagsJson             NVARCHAR(MAX)  NOT NULL,
    BodyEn               NVARCHAR(MAX)  NOT NULL,
    BodyJa               NVARCHAR(MAX)  NOT NULL,
    BodyHash             NVARCHAR(64)   NOT NULL,
    FinalUrl             NVARCHAR(1000) NULL,
    TocOnly              BIT            NOT NULL,
    ManualFieldsJson     NVARCHAR(1000) NOT NULL,
    AdminSummary         NVARCHAR(MAX)  NOT NULL,
    IsRemoved            BIT            NOT NULL,
    FirstVersionId       INT            NOT NULL,
    LastChangedVersionId INT            NOT NULL,
    RemovedVersionId     INT            NULL
);
GO

-- コマンドレットの定義 (現在値)
IF OBJECT_ID(N'dbo.Cmdlet', N'U') IS NULL
CREATE TABLE dbo.Cmdlet (
    CmdletName           NVARCHAR(200)  NOT NULL CONSTRAINT PK_Cmdlet PRIMARY KEY,
    Url                  NVARCHAR(1000) NOT NULL,
    Synopsis             NVARCHAR(4000) NOT NULL,
    Description          NVARCHAR(MAX)  NOT NULL,
    UpdatedAt            NVARCHAR(10)   NULL,
    GitCommit            NVARCHAR(64)   NULL,
    Syntax               NVARCHAR(MAX)  NOT NULL,
    ParameterCount       INT            NOT NULL,
    TocOnly              BIT            NOT NULL,
    AdminSummary         NVARCHAR(MAX)  NOT NULL,
    IsRemoved            BIT            NOT NULL,
    FirstVersionId       INT            NOT NULL,
    LastChangedVersionId INT            NOT NULL,
    RemovedVersionId     INT            NULL
);
GO

IF OBJECT_ID(N'dbo.CmdletParameter', N'U') IS NULL
CREATE TABLE dbo.CmdletParameter (
    CmdletName  NVARCHAR(200) NOT NULL,
    ParamName   NVARCHAR(200) NOT NULL,
    Seq         INT           NOT NULL,
    ParamType   NVARCHAR(400) NOT NULL,
    IsRequired  BIT           NOT NULL,
    Description NVARCHAR(MAX) NOT NULL,
    CONSTRAINT PK_CmdletParameter PRIMARY KEY (CmdletName, ParamName)
);
GO

-- 定義の変更履歴。版ごと・項目ごとに、変わる前と後の全体を JSON で残す
IF OBJECT_ID(N'dbo.ItemHistory', N'U') IS NULL
CREATE TABLE dbo.ItemHistory (
    HistoryId  BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_ItemHistory PRIMARY KEY,
    VersionId  INT            NOT NULL,
    ItemKind   NVARCHAR(10)   NOT NULL,
    ItemKey    NVARCHAR(450)  NOT NULL,
    ItemName   NVARCHAR(500)  NOT NULL,
    ChangeType NVARCHAR(20)   NOT NULL,         -- Added / Changed / Removed / Restored / ManualEdit / Revert
    IsMinor    BIT            NOT NULL,
    FieldsJson NVARCHAR(MAX)  NOT NULL,
    BeforeJson NVARCHAR(MAX)  NULL,
    AfterJson  NVARCHAR(MAX)  NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ItemHistory_Item')
CREATE INDEX IX_ItemHistory_Item ON dbo.ItemHistory (ItemKind, ItemKey);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_ItemHistory_Version')
CREATE INDEX IX_ItemHistory_Version ON dbo.ItemHistory (VersionId);
GO

-- 管理者の把握状況 (確認済み・自社で利用中・対象外など) と自社の設定メモ
IF OBJECT_ID(N'dbo.AdminNote', N'U') IS NULL
CREATE TABLE dbo.AdminNote (
    ItemKind      NVARCHAR(10)   NOT NULL,
    ItemKey       NVARCHAR(450)  NOT NULL,
    NoteStatus    NVARCHAR(20)   NOT NULL,      -- Unreviewed / Reviewed / InUse / NotApplicable
    Importance    NVARCHAR(10)   NOT NULL,      -- High / Normal / Low
    Memo          NVARCHAR(MAX)  NOT NULL,
    OwnSetting    NVARCHAR(MAX)  NOT NULL,
    NeedsRecheck  BIT            NOT NULL,
    RecheckReason NVARCHAR(1000) NOT NULL,
    ConfirmedAt   DATETIME2      NULL,
    UpdatedAt     DATETIME2      NOT NULL,
    UpdatedBy     NVARCHAR(200)  NOT NULL,
    CONSTRAINT PK_AdminNote PRIMARY KEY (ItemKind, ItemKey)
);
GO

IF OBJECT_ID(N'dbo.AdminNoteHistory', N'U') IS NULL
CREATE TABLE dbo.AdminNoteHistory (
    NoteHistoryId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AdminNoteHistory PRIMARY KEY,
    ItemKind      NVARCHAR(10)  NOT NULL,
    ItemKey       NVARCHAR(450) NOT NULL,
    ChangedAt     DATETIME2     NOT NULL,
    ChangedBy     NVARCHAR(200) NOT NULL,
    BeforeJson    NVARCHAR(MAX) NULL,
    AfterJson     NVARCHAR(MAX) NOT NULL
);
GO
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AdminNoteHistory_Item')
CREATE INDEX IX_AdminNoteHistory_Item ON dbo.AdminNoteHistory (ItemKind, ItemKey);
GO

IF NOT EXISTS (SELECT 1 FROM dbo.SchemaInfo)
INSERT INTO dbo.SchemaInfo (SchemaVersion) VALUES (1);
GO
