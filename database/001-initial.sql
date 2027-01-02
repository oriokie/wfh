SET QUOTED_IDENTIFIER ON;
SET ANSI_NULLS ON;
SET ANSI_PADDING ON;
SET ANSI_WARNINGS ON;
SET CONCAT_NULL_YIELDS_NULL ON;
SET ARITHABORT ON;
SET NUMERIC_ROUNDABORT OFF;
GO
CREATE TABLE [Commands] (
    [Number] bigint NOT NULL IDENTITY,
    [Key] nvarchar(90) NOT NULL,
    [Actor] nvarchar(100) NOT NULL,
    [Result] nvarchar(16) NOT NULL,
    [Expires] datetime2 NOT NULL,
    CONSTRAINT [PK_Commands] PRIMARY KEY ([Number])
);
GO


CREATE TABLE [ExportJobs] (
    [Id] nvarchar(450) NOT NULL,
    [Owner] nvarchar(max) NOT NULL,
    [Status] nvarchar(max) NOT NULL,
    [Expires] datetime2 NOT NULL,
    [LeaseUntil] datetime2 NOT NULL,
    [Payload] varbinary(max) NOT NULL,
    [Artifact] varbinary(max) NULL,
    [Version] bigint NOT NULL,
    CONSTRAINT [PK_ExportJobs] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [History] (
    [Id] nvarchar(64) NOT NULL,
    [Actor] nvarchar(max) NOT NULL,
    [At] datetime2 NOT NULL,
    [Action] nvarchar(max) NOT NULL,
    [Detail] nvarchar(max) NOT NULL,
    [Version] int NOT NULL,
    CONSTRAINT [PK_History] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [Notices] (
    [Id] nvarchar(64) NOT NULL,
    [PersonId] nvarchar(max) NOT NULL,
    [Text] nvarchar(max) NOT NULL,
    [At] datetime2 NOT NULL,
    [Read] bit NOT NULL,
    CONSTRAINT [PK_Notices] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [Policies] (
    [Id] nvarchar(64) NOT NULL,
    [IsDemo] bit NOT NULL,
    [Revision] bigint NOT NULL,
    [Version] int NOT NULL,
    [NextSequence] bigint NOT NULL,
    [Zone] nvarchar(max) NOT NULL,
    [DailyCap] int NOT NULL,
    [WindowDays] int NOT NULL,
    [HistoryWeeks] int NOT NULL,
    [ReleaseDays] int NOT NULL,
    [LeaveReview] bit NOT NULL,
    [ManagerExceptions] bit NOT NULL,
    [PublicationReview] bit NOT NULL,
    [ReviewHours] int NOT NULL,
    [LeaveUrl] nvarchar(max) NOT NULL,
    [PreferRotation] bit NOT NULL,
    [RotationWeeks] int NOT NULL,
    CONSTRAINT [PK_Policies] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [Rules] (
    [Id] nvarchar(64) NOT NULL,
    [Date] date NOT NULL,
    [UnitId] nvarchar(64) NOT NULL,
    [Name] nvarchar(max) NOT NULL,
    [Closed] bit NOT NULL,
    [Open] bit NOT NULL,
    [MinOffice] int NULL,
    [MinStaff] int NULL,
    [MaxAway] int NULL,
    [WfhCap] int NULL,
    CONSTRAINT [PK_Rules] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [Units] (
    [Id] nvarchar(64) NOT NULL,
    [Name] nvarchar(120) NOT NULL,
    [WfhCap] int NOT NULL,
    [MinOffice] int NOT NULL,
    [MinStaff] int NOT NULL,
    [MaxAway] int NOT NULL,
    [Active] bit NOT NULL,
    CONSTRAINT [PK_Units] PRIMARY KEY ([Id])
);
GO


CREATE TABLE [Changes] (
    [Id] nvarchar(64) NOT NULL,
    [UnitId] nvarchar(64) NOT NULL,
    [Date] date NOT NULL,
    [Cap] int NOT NULL,
    [Proposer] nvarchar(max) NOT NULL,
    [Reason] nvarchar(max) NOT NULL,
    [PolicyVersion] int NOT NULL,
    [Status] nvarchar(max) NOT NULL,
    [Reviewer] nvarchar(max) NOT NULL,
    [Decision] nvarchar(max) NOT NULL,
    [Submitted] datetime2 NOT NULL,
    [Decided] datetime2 NULL,
    CONSTRAINT [PK_Changes] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Changes_Units_UnitId] FOREIGN KEY ([UnitId]) REFERENCES [Units] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [People] (
    [Id] nvarchar(64) NOT NULL,
    [Name] nvarchar(max) NOT NULL,
    [Subject] nvarchar(100) NOT NULL,
    [Email] nvarchar(254) NULL,
    [UnitId] nvarchar(64) NOT NULL,
    [Access] nvarchar(max) NOT NULL,
    [Active] bit NOT NULL,
    [WfhEligible] bit NOT NULL,
    [Skills] nvarchar(max) NOT NULL,
    [WorkDays] nvarchar(max) NOT NULL,
    [Start] int NOT NULL,
    [End] int NOT NULL,
    [MaxMinutes] int NOT NULL,
    [QualifiedUntil] date NULL,
    [Birthday] date NULL,
    [HiredOn] date NULL,
    CONSTRAINT [PK_People] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_People_Units_UnitId] FOREIGN KEY ([UnitId]) REFERENCES [Units] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [Roles] (
    [Id] nvarchar(64) NOT NULL,
    [UnitId] nvarchar(64) NOT NULL,
    [Name] nvarchar(max) NOT NULL,
    [Skill] nvarchar(max) NOT NULL,
    [Count] int NOT NULL,
    [OnSite] bit NOT NULL,
    [Start] int NOT NULL,
    [End] int NOT NULL,
    [Incompatible] nvarchar(max) NOT NULL,
    [Days] nvarchar(max) NOT NULL,
    [Date] date NULL,
    CONSTRAINT [PK_Roles] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Roles_Units_UnitId] FOREIGN KEY ([UnitId]) REFERENCES [Units] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [Tasks] (
    [Id] nvarchar(64) NOT NULL,
    [Date] date NOT NULL,
    [UnitId] nvarchar(64) NOT NULL,
    [Name] nvarchar(max) NOT NULL,
    [Skill] nvarchar(max) NOT NULL,
    [Count] int NOT NULL,
    [Start] int NOT NULL,
    [End] int NOT NULL,
    [Deadline] int NOT NULL,
    [Priority] int NOT NULL,
    [OnSite] bit NOT NULL,
    [Status] nvarchar(max) NOT NULL,
    [People] nvarchar(max) NOT NULL,
    [DependencyId] nvarchar(max) NOT NULL,
    [CompletedAt] datetime2 NULL,
    [ActualMinutes] int NOT NULL,
    CONSTRAINT [PK_Tasks] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Tasks_Units_UnitId] FOREIGN KEY ([UnitId]) REFERENCES [Units] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [Accounts] (
    [Id] nvarchar(64) NOT NULL,
    [PersonId] nvarchar(64) NOT NULL,
    [LeaveType] nvarchar(80) NOT NULL,
    [Year] int NOT NULL,
    [Days] decimal(10,2) NOT NULL,
    [Allowance] decimal(10,2) NOT NULL,
    [CarriedForward] decimal(10,2) NOT NULL,
    [Uncapped] bit NOT NULL,
    [AsOf] date NOT NULL,
    CONSTRAINT [PK_Accounts] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Accounts_People_PersonId] FOREIGN KEY ([PersonId]) REFERENCES [People] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [Logins] (
    [PersonId] nvarchar(64) NOT NULL,
    [Email] nvarchar(254) NOT NULL,
    [PasswordHash] nvarchar(256) NULL,
    [Stamp] nvarchar(32) NOT NULL,
    [LinkHash] nvarchar(64) NULL,
    [LinkExpires] datetime2 NULL,
    [Failures] int NOT NULL,
    [LockedUntil] datetime2 NULL,
    CONSTRAINT [PK_Logins] PRIMARY KEY ([PersonId]),
    CONSTRAINT [FK_Logins_People_PersonId] FOREIGN KEY ([PersonId]) REFERENCES [People] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [Requests] (
    [Id] nvarchar(64) NOT NULL,
    [PersonId] nvarchar(64) NOT NULL,
    [Kind] nvarchar(max) NOT NULL,
    [LeaveType] nvarchar(max) NOT NULL,
    [Portion] nvarchar(16) NOT NULL,
    [Start] date NOT NULL,
    [End] date NOT NULL,
    [Dates] nvarchar(max) NOT NULL,
    [Status] nvarchar(max) NOT NULL,
    [Reason] nvarchar(max) NOT NULL,
    [DecisionBy] nvarchar(max) NOT NULL,
    [ReplacesId] nvarchar(max) NOT NULL,
    [Sequence] bigint NOT NULL,
    [SubmittedAt] datetime2 NOT NULL,
    [ReleaseAt] datetime2 NULL,
    [ReviewDue] datetime2 NULL,
    [PriorityScore] int NOT NULL,
    [FrozenScore] int NULL,
    [HistoryWeeks] int NOT NULL,
    [AllocatedAt] datetime2 NULL,
    [ClosedAt] datetime2 NULL,
    [Escalated] bit NOT NULL,
    [QueueConsent] bit NOT NULL,
    [ReviewRequired] bit NOT NULL,
    [Resolution] nvarchar(max) NOT NULL,
    [ReviewReason] nvarchar(max) NOT NULL,
    [ReceiptId] nvarchar(max) NOT NULL,
    [PolicyVersion] int NOT NULL,
    [Emergency] bit NOT NULL,
    [Exception] bit NOT NULL,
    CONSTRAINT [PK_Requests] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Requests_People_PersonId] FOREIGN KEY ([PersonId]) REFERENCES [People] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [Duties] (
    [Id] nvarchar(64) NOT NULL,
    [Date] date NOT NULL,
    [UnitId] nvarchar(450) NOT NULL,
    [PersonId] nvarchar(64) NOT NULL,
    [RoleId] nvarchar(64) NOT NULL,
    [Seat] int NOT NULL,
    [Version] int NOT NULL,
    [Status] nvarchar(max) NOT NULL,
    [Pinned] bit NOT NULL,
    [ReviewedBy] nvarchar(max) NOT NULL,
    [CreatedBy] nvarchar(max) NOT NULL,
    CONSTRAINT [PK_Duties] PRIMARY KEY ([Id]),
    CONSTRAINT [FK_Duties_People_PersonId] FOREIGN KEY ([PersonId]) REFERENCES [People] ([Id]) ON DELETE NO ACTION,
    CONSTRAINT [FK_Duties_Roles_RoleId] FOREIGN KEY ([RoleId]) REFERENCES [Roles] ([Id]) ON DELETE NO ACTION
);
GO


CREATE TABLE [Claims] (
    [PersonId] nvarchar(64) NOT NULL,
    [Day] date NOT NULL,
    [RequestId] nvarchar(64) NOT NULL,
    [RemoteWeek] date NULL,
    CONSTRAINT [PK_Claims] PRIMARY KEY ([PersonId], [Day]),
    CONSTRAINT [FK_Claims_People_PersonId] FOREIGN KEY ([PersonId]) REFERENCES [People] ([Id]) ON DELETE NO ACTION,
    CONSTRAINT [FK_Claims_Requests_RequestId] FOREIGN KEY ([RequestId]) REFERENCES [Requests] ([Id]) ON DELETE NO ACTION
);
GO


CREATE UNIQUE INDEX [IX_Accounts_PersonId_Year_LeaveType] ON [Accounts] ([PersonId], [Year], [LeaveType]);
GO


CREATE INDEX [IX_Changes_UnitId] ON [Changes] ([UnitId]);
GO


CREATE UNIQUE INDEX [IX_Claims_PersonId_RemoteWeek] ON [Claims] ([PersonId], [RemoteWeek]) WHERE [RemoteWeek] IS NOT NULL;
GO


CREATE INDEX [IX_Claims_RequestId] ON [Claims] ([RequestId]);
GO


CREATE UNIQUE INDEX [IX_Commands_Actor_Key] ON [Commands] ([Actor], [Key]);
GO


CREATE INDEX [IX_Commands_Result_Expires] ON [Commands] ([Result], [Expires]);
GO


CREATE INDEX [IX_Duties_Date_UnitId] ON [Duties] ([Date], [UnitId]);
GO


CREATE INDEX [IX_Duties_PersonId] ON [Duties] ([PersonId]);
GO


CREATE INDEX [IX_Duties_RoleId] ON [Duties] ([RoleId]);
GO


CREATE INDEX [IX_History_At] ON [History] ([At]);
GO


CREATE INDEX [IX_Notices_At] ON [Notices] ([At]);
GO


CREATE UNIQUE INDEX [IX_People_Email] ON [People] ([Email]) WHERE [Email] IS NOT NULL;
GO


CREATE UNIQUE INDEX [IX_People_Subject] ON [People] ([Subject]);
GO


CREATE INDEX [IX_People_UnitId] ON [People] ([UnitId]);
GO


CREATE INDEX [IX_Requests_PersonId] ON [Requests] ([PersonId]);
GO


CREATE UNIQUE INDEX [IX_Requests_Sequence] ON [Requests] ([Sequence]);
GO


CREATE INDEX [IX_Requests_Start_End] ON [Requests] ([Start], [End]);
GO


CREATE INDEX [IX_Roles_UnitId] ON [Roles] ([UnitId]);
GO


CREATE UNIQUE INDEX [IX_Rules_UnitId_Date] ON [Rules] ([UnitId], [Date]);
GO


CREATE INDEX [IX_Tasks_UnitId] ON [Tasks] ([UnitId]);
GO


CREATE UNIQUE INDEX [IX_Units_Name] ON [Units] ([Name]);
GO


