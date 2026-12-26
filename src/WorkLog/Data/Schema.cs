namespace WorkLog.Data;

/// <summary>Tables are created if missing; safe to run on every start.</summary>
public static class Schema
{
    public static readonly string[] Batches =
    [
        """
        IF OBJECT_ID('dbo.Setting') IS NULL
        CREATE TABLE dbo.Setting (
            Name  nvarchar(50)  NOT NULL CONSTRAINT PK_Setting PRIMARY KEY,
            Value nvarchar(max) NULL
        );
        """,
        """
        IF OBJECT_ID('dbo.Category') IS NULL
        BEGIN
            CREATE TABLE dbo.Category (
                Id        int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Category PRIMARY KEY,
                Name      nvarchar(50) NOT NULL CONSTRAINT UQ_Category_Name UNIQUE,
                SortOrder int NOT NULL CONSTRAINT DF_Category_SortOrder DEFAULT 0
            );
            INSERT dbo.Category (Name, SortOrder) VALUES
                (N'Bug', 1), (N'Feature', 2), (N'Research', 3), (N'Meeting', 4), (N'Support', 5), (N'Admin', 6);
        END
        """,
        """
        IF OBJECT_ID('dbo.QueueItem') IS NULL
        CREATE TABLE dbo.QueueItem (
            Id        int IDENTITY(1,1) NOT NULL CONSTRAINT PK_QueueItem PRIMARY KEY,
            Title     nvarchar(200) NOT NULL,
            WO        nvarchar(20)  NULL,
            Customer  nvarchar(100) NULL,
            Category  nvarchar(50)  NULL,
            Status    nvarchar(10)  NOT NULL CONSTRAINT DF_QueueItem_Status DEFAULT N'Next'
                      CONSTRAINT CK_QueueItem_Status CHECK (Status IN (N'Now', N'Next', N'Waiting', N'Done')),
            SortOrder int NOT NULL CONSTRAINT DF_QueueItem_SortOrder DEFAULT 0,
            Notes     nvarchar(max) NULL,
            CreatedAt datetime2(0) NOT NULL CONSTRAINT DF_QueueItem_CreatedAt DEFAULT SYSDATETIME(),
            UpdatedAt datetime2(0) NOT NULL CONSTRAINT DF_QueueItem_UpdatedAt DEFAULT SYSDATETIME(),
            DoneAt    datetime2(0) NULL
        );
        """,
        """
        IF OBJECT_ID('dbo.TimeEntry') IS NULL
        BEGIN
            CREATE TABLE dbo.TimeEntry (
                Id          int IDENTITY(1,1) NOT NULL CONSTRAINT PK_TimeEntry PRIMARY KEY,
                StartTime   datetime2(0)  NOT NULL,   -- local time
                EndTime     datetime2(0)  NULL,       -- NULL = timer running
                WO          nvarchar(20)  NULL,
                Customer    nvarchar(100) NULL,
                Category    nvarchar(50)  NULL,
                Task        nvarchar(200) NOT NULL,
                Note        nvarchar(max) NULL,
                QueueItemId int NULL,
                CreatedAt   datetime2(0)  NOT NULL CONSTRAINT DF_TimeEntry_CreatedAt DEFAULT SYSDATETIME(),
                Minutes AS (DATEDIFF(MINUTE, StartTime, EndTime))  -- handy in SSMS
            );
            CREATE INDEX IX_TimeEntry_StartTime ON dbo.TimeEntry (StartTime);
        END
        """,
        """
        IF OBJECT_ID('dbo.Note') IS NULL
        CREATE TABLE dbo.Note (
            Id        int IDENTITY(1,1) NOT NULL CONSTRAINT PK_Note PRIMARY KEY,
            CreatedAt datetime2(0)  NOT NULL CONSTRAINT DF_Note_CreatedAt DEFAULT SYSDATETIME(),
            WO        nvarchar(20)  NULL,
            Customer  nvarchar(100) NULL,
            Title     nvarchar(200) NULL,
            Body      nvarchar(max) NOT NULL,
            Source    nvarchar(20)  NOT NULL CONSTRAINT DF_Note_Source DEFAULT N'Me'   -- Me / Claude
        );
        """,
        """
        IF NOT EXISTS (SELECT 1 FROM dbo.Setting WHERE Name = N'SchemaVersion')
            INSERT dbo.Setting (Name, Value) VALUES (N'SchemaVersion', N'1');
        """,
        // v2: a note can belong to a queue item
        """
        IF COL_LENGTH('dbo.Note', 'QueueItemId') IS NULL
            ALTER TABLE dbo.Note ADD QueueItemId int NULL;
        """,
        """
        UPDATE dbo.Setting SET Value = N'2' WHERE Name = N'SchemaVersion' AND Value = N'1';
        """,
        // v3: every time session belongs to a task (queue item).
        // Old sessions without a task become one task per task text (Done, or Now if still running).
        """
        IF EXISTS (SELECT 1 FROM dbo.TimeEntry WHERE QueueItemId IS NULL)
        BEGIN
            DECLARE @map TABLE (Task nvarchar(200), Id int);
            MERGE dbo.QueueItem AS t
            USING (
                SELECT Task, MAX(WO) AS WO, MAX(Customer) AS Customer, MAX(Category) AS Category,
                       MIN(StartTime) AS FirstAt, MAX(ISNULL(EndTime, StartTime)) AS LastAt,
                       MAX(CASE WHEN EndTime IS NULL THEN 1 ELSE 0 END) AS Running
                FROM dbo.TimeEntry WHERE QueueItemId IS NULL GROUP BY Task
            ) AS s ON 1 = 0
            WHEN NOT MATCHED THEN
                INSERT (Title, WO, Customer, Category, Status, DoneAt, CreatedAt, SortOrder)
                VALUES (s.Task, s.WO, s.Customer, s.Category,
                        CASE WHEN s.Running = 1 THEN N'Now' ELSE N'Done' END,
                        CASE WHEN s.Running = 1 THEN NULL ELSE s.LastAt END, s.FirstAt, 0)
            OUTPUT s.Task, inserted.Id INTO @map;
            UPDATE e SET QueueItemId = m.Id FROM dbo.TimeEntry e JOIN @map m ON m.Task = e.Task WHERE e.QueueItemId IS NULL;
        END
        """,
        // notes without a task: attach by WO# (open task first, then newest)
        """
        UPDATE n SET QueueItemId = (
            SELECT TOP 1 q.Id FROM dbo.QueueItem q WHERE q.WO = n.WO
            ORDER BY CASE WHEN q.Status <> N'Done' THEN 0 ELSE 1 END, q.Id DESC)
        FROM dbo.Note n
        WHERE n.QueueItemId IS NULL AND n.WO IS NOT NULL
          AND EXISTS (SELECT 1 FROM dbo.QueueItem q WHERE q.WO = n.WO);
        """,
        """
        IF OBJECT_ID('dbo.TimeEntry') IS NOT NULL
           AND NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_TimeEntry_QueueItemId')
            CREATE INDEX IX_TimeEntry_QueueItemId ON dbo.TimeEntry (QueueItemId, StartTime);
        """,
        """
        UPDATE dbo.Setting SET Value = N'3' WHERE Name = N'SchemaVersion' AND Value IN (N'1', N'2');
        """,
        // v4: when the status last changed (red "waiting for N days" warning).
        // Existing tasks don't know it: they count from when they were created.
        """
        IF COL_LENGTH('dbo.QueueItem', 'StatusSince') IS NULL
            ALTER TABLE dbo.QueueItem ADD StatusSince datetime2(0) NULL;
        """,
        """
        UPDATE dbo.QueueItem SET StatusSince = CreatedAt WHERE StatusSince IS NULL;
        """,
        """
        UPDATE dbo.Setting SET Value = N'4' WHERE Name = N'SchemaVersion' AND Value IN (N'1', N'2', N'3');
        """,
        // v5: recurring tasks (stand-ups, weekly meetings). Each day WorkLog makes a separate task from them.
        """
        IF OBJECT_ID('dbo.RecurringTask') IS NULL
        CREATE TABLE dbo.RecurringTask (
            Id          int IDENTITY(1,1) NOT NULL CONSTRAINT PK_RecurringTask PRIMARY KEY,
            Title       nvarchar(200) NOT NULL,
            WO          nvarchar(20)  NULL,
            Customer    nvarchar(100) NULL,
            Category    nvarchar(50)  NULL,
            Notes       nvarchar(max) NULL,
            StartTime   time(0)       NOT NULL,
            EndTime     time(0)       NOT NULL,
            Days        varchar(7)    NOT NULL CONSTRAINT DF_RecurringTask_Days DEFAULT '12345',  -- 1 = Monday … 7 = Sunday
            Paused      bit           NOT NULL CONSTRAINT DF_RecurringTask_Paused DEFAULT 0,
            LastCreated date          NULL,      -- last day handled (made, or skipped while paused)
            CreatedAt   datetime2(0)  NOT NULL CONSTRAINT DF_RecurringTask_CreatedAt DEFAULT SYSDATETIME()
        );
        """,
        """
        UPDATE dbo.Setting SET Value = N'5' WHERE Name = N'SchemaVersion' AND Value IN (N'1', N'2', N'3', N'4');
        """,
        // 'Custom Code - MY - 2026-12-19 - WO-none
        // v6: next step on a task, type and screenshots on a note
        """
        IF COL_LENGTH('dbo.QueueItem', 'NextStep') IS NULL
            ALTER TABLE dbo.QueueItem ADD NextStep nvarchar(200) NULL;
        IF COL_LENGTH('dbo.Note', 'Type') IS NULL
            ALTER TABLE dbo.Note ADD Type nvarchar(30) NULL;
        IF COL_LENGTH('dbo.NoteImage', 'Data') IS NOT NULL
            EXEC(N'IF NOT EXISTS (SELECT 1 FROM dbo.NoteImage) DROP TABLE dbo.NoteImage');
        IF OBJECT_ID('dbo.NoteImage') IS NULL
        CREATE TABLE dbo.NoteImage (
            Id       int IDENTITY(1,1) NOT NULL CONSTRAINT PK_NoteImage PRIMARY KEY,
            NoteId   int NOT NULL,
            FileName nvarchar(60) NOT NULL
        );
        """,
        """
        UPDATE dbo.Setting SET Value = N'6' WHERE Name = N'SchemaVersion' AND Value IN (N'1', N'2', N'3', N'4', N'5');
        """,
        // '-- End Custom Code
    ];
}
