ALTER DATABASE CHARACTER SET utf8mb4;


CREATE TABLE `Commands` (
    `Number` bigint NOT NULL AUTO_INCREMENT,
    `Key` varchar(90) CHARACTER SET utf8mb4 NOT NULL,
    `Actor` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `Result` varchar(16) CHARACTER SET utf8mb4 NOT NULL,
    `Expires` datetime(6) NOT NULL,
    CONSTRAINT `PK_Commands` PRIMARY KEY (`Number`)
) CHARACTER SET=utf8mb4;


CREATE TABLE `ExportJobs` (
    `Id` varchar(255) CHARACTER SET utf8mb4 NOT NULL,
    `Owner` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Status` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Expires` datetime(6) NOT NULL,
    `LeaseUntil` datetime(6) NOT NULL,
    `Payload` longblob NOT NULL,
    `Artifact` longblob NULL,
    `Version` bigint NOT NULL,
    CONSTRAINT `PK_ExportJobs` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;


CREATE TABLE `History` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Actor` longtext CHARACTER SET utf8mb4 NOT NULL,
    `At` datetime(6) NOT NULL,
    `Action` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Detail` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Version` int NOT NULL,
    CONSTRAINT `PK_History` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;


CREATE TABLE `Notices` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `PersonId` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Text` longtext CHARACTER SET utf8mb4 NOT NULL,
    `At` datetime(6) NOT NULL,
    `Read` tinyint(1) NOT NULL,
    CONSTRAINT `PK_Notices` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;


CREATE TABLE `Policies` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `IsDemo` tinyint(1) NOT NULL,
    `Revision` bigint NOT NULL,
    `Version` int NOT NULL,
    `NextSequence` bigint NOT NULL,
    `Zone` longtext CHARACTER SET utf8mb4 NOT NULL,
    `DailyCap` int NOT NULL,
    `WindowDays` int NOT NULL,
    `HistoryWeeks` int NOT NULL,
    `ReleaseDays` int NOT NULL,
    `LeaveReview` tinyint(1) NOT NULL,
    `ManagerExceptions` tinyint(1) NOT NULL,
    `PublicationReview` tinyint(1) NOT NULL,
    `ReviewHours` int NOT NULL,
    `LeaveUrl` longtext CHARACTER SET utf8mb4 NOT NULL,
    `PreferRotation` tinyint(1) NOT NULL,
    `RotationWeeks` int NOT NULL,
    CONSTRAINT `PK_Policies` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;


CREATE TABLE `Rules` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Date` date NOT NULL,
    `UnitId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Name` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Closed` tinyint(1) NOT NULL,
    `Open` tinyint(1) NOT NULL,
    `MinOffice` int NULL,
    `MinStaff` int NULL,
    `MaxAway` int NULL,
    `WfhCap` int NULL,
    CONSTRAINT `PK_Rules` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;


CREATE TABLE `Units` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Name` varchar(120) CHARACTER SET utf8mb4 NOT NULL,
    `WfhCap` int NOT NULL,
    `MinOffice` int NOT NULL,
    `MinStaff` int NOT NULL,
    `MaxAway` int NOT NULL,
    `Active` tinyint(1) NOT NULL,
    CONSTRAINT `PK_Units` PRIMARY KEY (`Id`)
) CHARACTER SET=utf8mb4;


CREATE TABLE `Changes` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `UnitId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Date` date NOT NULL,
    `Cap` int NOT NULL,
    `Proposer` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Reason` longtext CHARACTER SET utf8mb4 NOT NULL,
    `PolicyVersion` int NOT NULL,
    `Status` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Reviewer` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Decision` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Submitted` datetime(6) NOT NULL,
    `Decided` datetime(6) NULL,
    CONSTRAINT `PK_Changes` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_Changes_Units_UnitId` FOREIGN KEY (`UnitId`) REFERENCES `Units` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;


CREATE TABLE `People` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Name` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Subject` varchar(100) CHARACTER SET utf8mb4 NOT NULL,
    `Email` varchar(254) CHARACTER SET utf8mb4 NULL,
    `UnitId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Access` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Active` tinyint(1) NOT NULL,
    `WfhEligible` tinyint(1) NOT NULL,
    `Skills` longtext CHARACTER SET utf8mb4 NOT NULL,
    `WorkDays` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Start` int NOT NULL,
    `End` int NOT NULL,
    `MaxMinutes` int NOT NULL,
    `QualifiedUntil` date NULL,
    `Birthday` date NULL,
    `HiredOn` date NULL,
    CONSTRAINT `PK_People` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_People_Units_UnitId` FOREIGN KEY (`UnitId`) REFERENCES `Units` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;


CREATE TABLE `Roles` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `UnitId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Name` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Skill` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Count` int NOT NULL,
    `OnSite` tinyint(1) NOT NULL,
    `Start` int NOT NULL,
    `End` int NOT NULL,
    `Incompatible` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Days` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Date` date NULL,
    CONSTRAINT `PK_Roles` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_Roles_Units_UnitId` FOREIGN KEY (`UnitId`) REFERENCES `Units` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;


CREATE TABLE `Tasks` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Date` date NOT NULL,
    `UnitId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Name` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Skill` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Count` int NOT NULL,
    `Start` int NOT NULL,
    `End` int NOT NULL,
    `Deadline` int NOT NULL,
    `Priority` int NOT NULL,
    `OnSite` tinyint(1) NOT NULL,
    `Status` longtext CHARACTER SET utf8mb4 NOT NULL,
    `People` longtext CHARACTER SET utf8mb4 NOT NULL,
    `DependencyId` longtext CHARACTER SET utf8mb4 NOT NULL,
    `CompletedAt` datetime(6) NULL,
    `ActualMinutes` int NOT NULL,
    CONSTRAINT `PK_Tasks` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_Tasks_Units_UnitId` FOREIGN KEY (`UnitId`) REFERENCES `Units` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;


CREATE TABLE `Accounts` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `PersonId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `LeaveType` varchar(80) CHARACTER SET utf8mb4 NOT NULL,
    `Year` int NOT NULL,
    `Days` decimal(10,2) NOT NULL,
    `Allowance` decimal(10,2) NOT NULL,
    `CarriedForward` decimal(10,2) NOT NULL,
    `Uncapped` tinyint(1) NOT NULL,
    `AsOf` date NOT NULL,
    CONSTRAINT `PK_Accounts` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_Accounts_People_PersonId` FOREIGN KEY (`PersonId`) REFERENCES `People` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;


CREATE TABLE `Logins` (
    `PersonId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Email` varchar(254) CHARACTER SET utf8mb4 NOT NULL,
    `PasswordHash` varchar(256) CHARACTER SET utf8mb4 NULL,
    `Stamp` varchar(32) CHARACTER SET utf8mb4 NOT NULL,
    `LinkHash` varchar(64) CHARACTER SET utf8mb4 NULL,
    `LinkExpires` datetime(6) NULL,
    `Failures` int NOT NULL,
    `LockedUntil` datetime(6) NULL,
    CONSTRAINT `PK_Logins` PRIMARY KEY (`PersonId`),
    CONSTRAINT `FK_Logins_People_PersonId` FOREIGN KEY (`PersonId`) REFERENCES `People` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;


CREATE TABLE `Requests` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `PersonId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Kind` longtext CHARACTER SET utf8mb4 NOT NULL,
    `LeaveType` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Portion` varchar(16) CHARACTER SET utf8mb4 NOT NULL,
    `Start` date NOT NULL,
    `End` date NOT NULL,
    `Dates` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Status` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Reason` longtext CHARACTER SET utf8mb4 NOT NULL,
    `DecisionBy` longtext CHARACTER SET utf8mb4 NOT NULL,
    `ReplacesId` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Sequence` bigint NOT NULL,
    `SubmittedAt` datetime(6) NOT NULL,
    `ReleaseAt` datetime(6) NULL,
    `ReviewDue` datetime(6) NULL,
    `PriorityScore` int NOT NULL,
    `FrozenScore` int NULL,
    `HistoryWeeks` int NOT NULL,
    `AllocatedAt` datetime(6) NULL,
    `ClosedAt` datetime(6) NULL,
    `Escalated` tinyint(1) NOT NULL,
    `QueueConsent` tinyint(1) NOT NULL,
    `ReviewRequired` tinyint(1) NOT NULL,
    `Resolution` longtext CHARACTER SET utf8mb4 NOT NULL,
    `ReviewReason` longtext CHARACTER SET utf8mb4 NOT NULL,
    `ReceiptId` longtext CHARACTER SET utf8mb4 NOT NULL,
    `PolicyVersion` int NOT NULL,
    `Emergency` tinyint(1) NOT NULL,
    `Exception` tinyint(1) NOT NULL,
    CONSTRAINT `PK_Requests` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_Requests_People_PersonId` FOREIGN KEY (`PersonId`) REFERENCES `People` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;


CREATE TABLE `Duties` (
    `Id` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Date` date NOT NULL,
    `UnitId` varchar(255) CHARACTER SET utf8mb4 NOT NULL,
    `PersonId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `RoleId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Seat` int NOT NULL,
    `Version` int NOT NULL,
    `Status` longtext CHARACTER SET utf8mb4 NOT NULL,
    `Pinned` tinyint(1) NOT NULL,
    `ReviewedBy` longtext CHARACTER SET utf8mb4 NOT NULL,
    `CreatedBy` longtext CHARACTER SET utf8mb4 NOT NULL,
    CONSTRAINT `PK_Duties` PRIMARY KEY (`Id`),
    CONSTRAINT `FK_Duties_People_PersonId` FOREIGN KEY (`PersonId`) REFERENCES `People` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_Duties_Roles_RoleId` FOREIGN KEY (`RoleId`) REFERENCES `Roles` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;


CREATE TABLE `Claims` (
    `PersonId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `Day` date NOT NULL,
    `RequestId` varchar(64) CHARACTER SET utf8mb4 NOT NULL,
    `RemoteWeek` date NULL,
    CONSTRAINT `PK_Claims` PRIMARY KEY (`PersonId`, `Day`),
    CONSTRAINT `FK_Claims_People_PersonId` FOREIGN KEY (`PersonId`) REFERENCES `People` (`Id`) ON DELETE RESTRICT,
    CONSTRAINT `FK_Claims_Requests_RequestId` FOREIGN KEY (`RequestId`) REFERENCES `Requests` (`Id`) ON DELETE RESTRICT
) CHARACTER SET=utf8mb4;


CREATE UNIQUE INDEX `IX_Accounts_PersonId_Year_LeaveType` ON `Accounts` (`PersonId`, `Year`, `LeaveType`);


CREATE INDEX `IX_Changes_UnitId` ON `Changes` (`UnitId`);


CREATE UNIQUE INDEX `IX_Claims_PersonId_RemoteWeek` ON `Claims` (`PersonId`, `RemoteWeek`);


CREATE INDEX `IX_Claims_RequestId` ON `Claims` (`RequestId`);


CREATE UNIQUE INDEX `IX_Commands_Actor_Key` ON `Commands` (`Actor`, `Key`);


CREATE INDEX `IX_Commands_Result_Expires` ON `Commands` (`Result`, `Expires`);


CREATE INDEX `IX_Duties_Date_UnitId` ON `Duties` (`Date`, `UnitId`);


CREATE INDEX `IX_Duties_PersonId` ON `Duties` (`PersonId`);


CREATE INDEX `IX_Duties_RoleId` ON `Duties` (`RoleId`);


CREATE INDEX `IX_History_At` ON `History` (`At`);


CREATE INDEX `IX_Notices_At` ON `Notices` (`At`);


CREATE UNIQUE INDEX `IX_People_Email` ON `People` (`Email`);


CREATE UNIQUE INDEX `IX_People_Subject` ON `People` (`Subject`);


CREATE INDEX `IX_People_UnitId` ON `People` (`UnitId`);


CREATE INDEX `IX_Requests_PersonId` ON `Requests` (`PersonId`);


CREATE UNIQUE INDEX `IX_Requests_Sequence` ON `Requests` (`Sequence`);


CREATE INDEX `IX_Requests_Start_End` ON `Requests` (`Start`, `End`);


CREATE INDEX `IX_Roles_UnitId` ON `Roles` (`UnitId`);


CREATE UNIQUE INDEX `IX_Rules_UnitId_Date` ON `Rules` (`UnitId`, `Date`);


CREATE INDEX `IX_Tasks_UnitId` ON `Tasks` (`UnitId`);


CREATE UNIQUE INDEX `IX_Units_Name` ON `Units` (`Name`);


