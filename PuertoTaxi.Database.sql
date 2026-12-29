-- Script idempotente de esquema para SQL Server (equivalente a las migraciones EF).
-- Cada bloque corre con XACT_ABORT ON y dentro de TRY/CATCH: si una sentencia
-- falla, se revierte la transacción del bloque y el error se propaga con THROW,
-- de modo que __EFMigrationsHistory no quede marcada como aplicada a medias.
SET XACT_ABORT ON;
GO

BEGIN TRY
    BEGIN TRANSACTION;
    IF OBJECT_ID(N'[__EFMigrationsHistory]') IS NULL
    BEGIN
        CREATE TABLE [__EFMigrationsHistory] (
            [MigrationId] nvarchar(150) NOT NULL,
            [ProductVersion] nvarchar(32) NOT NULL,
            CONSTRAINT [PK___EFMigrationsHistory] PRIMARY KEY ([MigrationId])
        );
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE TABLE [AuditLogs] (
            [Id] bigint NOT NULL IDENTITY,
            [ActorUserId] uniqueidentifier NULL,
            [Action] nvarchar(60) NOT NULL,
            [Entity] nvarchar(40) NOT NULL,
            [EntityId] nvarchar(64) NULL,
            [Ip] nvarchar(64) NULL,
            [Detail] nvarchar(500) NULL,
            [CreatedAtUtc] datetime2 NOT NULL,
            CONSTRAINT [PK_AuditLogs] PRIMARY KEY ([Id])
        );
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE TABLE [OtpCodes] (
            [Id] uniqueidentifier NOT NULL,
            [Phone] nvarchar(20) NOT NULL,
            [CodeHash] nvarchar(64) NOT NULL,
            [Salt] nvarchar(64) NOT NULL,
            [Attempts] int NOT NULL,
            [ExpiresAtUtc] datetime2 NOT NULL,
            [CreatedAtUtc] datetime2 NOT NULL,
            [ConsumedAtUtc] datetime2 NULL,
            CONSTRAINT [PK_OtpCodes] PRIMARY KEY ([Id])
        );
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE TABLE [Users] (
            [Id] uniqueidentifier NOT NULL,
            [Phone] nvarchar(20) NOT NULL,
            [Email] nvarchar(160) NULL,
            [PasswordHash] nvarchar(500) NULL,
            [FullName] nvarchar(120) NULL,
            [Role] nvarchar(20) NOT NULL,
            [IsActive] bit NOT NULL,
            [PhoneVerifiedAtUtc] datetime2 NULL,
            [FailedLoginCount] int NOT NULL,
            [LockoutEndUtc] datetime2 NULL,
            [CreatedAtUtc] datetime2 NOT NULL,
            [UpdatedAtUtc] datetime2 NOT NULL,
            [LastLoginAtUtc] datetime2 NULL,
            CONSTRAINT [PK_Users] PRIMARY KEY ([Id])
        );
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE TABLE [DriverProfiles] (
            [UserId] uniqueidentifier NOT NULL,
            [LicensePlate] nvarchar(12) NOT NULL,
            [UnitType] nvarchar(20) NOT NULL,
            [CurrentZone] nvarchar(60) NOT NULL,
            [Status] nvarchar(20) NOT NULL,
            [LastLat] decimal(9,6) NULL,
            [LastLng] decimal(9,6) NULL,
            [LastSeenUtc] datetime2 NULL,
            [LastLocationUtc] datetime2 NULL,
            [AcceptsSinpe] bit NOT NULL,
            [AcceptsPets] bit NOT NULL,
            [MariaStyle] nvarchar(60) NOT NULL,
            [IsApproved] bit NOT NULL,
            CONSTRAINT [PK_DriverProfiles] PRIMARY KEY ([UserId]),
            CONSTRAINT [FK_DriverProfiles_Users_UserId] FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id]) ON DELETE CASCADE
        );
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE TABLE [RefreshTokens] (
            [Id] uniqueidentifier NOT NULL,
            [UserId] uniqueidentifier NOT NULL,
            [TokenHash] nvarchar(64) NOT NULL,
            [ExpiresAtUtc] datetime2 NOT NULL,
            [CreatedAtUtc] datetime2 NOT NULL,
            [RevokedAtUtc] datetime2 NULL,
            [ReplacedByTokenHash] nvarchar(64) NULL,
            [CreatedByIp] nvarchar(64) NULL,
            CONSTRAINT [PK_RefreshTokens] PRIMARY KEY ([Id]),
            CONSTRAINT [FK_RefreshTokens_Users_UserId] FOREIGN KEY ([UserId]) REFERENCES [Users] ([Id]) ON DELETE CASCADE
        );
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE TABLE [Trips] (
            [Id] uniqueidentifier NOT NULL,
            [PassengerId] uniqueidentifier NOT NULL,
            [DriverId] uniqueidentifier NULL,
            [Zone] nvarchar(60) NOT NULL,
            [ExactAddress] nvarchar(250) NOT NULL,
            [PaymentMethod] nvarchar(20) NOT NULL,
            [HasPet] bit NOT NULL,
            [MariaStyle] nvarchar(60) NOT NULL,
            [UnitType] nvarchar(20) NOT NULL,
            [Status] nvarchar(20) NOT NULL,
            [Price] decimal(10,2) NULL,
            [CreatedAtUtc] datetime2 NOT NULL,
            [ExpiresAtUtc] datetime2 NULL,
            [AcceptedAtUtc] datetime2 NULL,
            [StartedAtUtc] datetime2 NULL,
            [CompletedAtUtc] datetime2 NULL,
            [CancelledAtUtc] datetime2 NULL,
            [CancelReason] nvarchar(200) NULL,
            CONSTRAINT [PK_Trips] PRIMARY KEY ([Id]),
            CONSTRAINT [FK_Trips_Users_DriverId] FOREIGN KEY ([DriverId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION,
            CONSTRAINT [FK_Trips_Users_PassengerId] FOREIGN KEY ([PassengerId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
        );
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE TABLE [EmergencyAlerts] (
            [Id] uniqueidentifier NOT NULL,
            [DriverId] uniqueidentifier NOT NULL,
            [TripId] uniqueidentifier NULL,
            [Latitude] decimal(9,6) NOT NULL,
            [Longitude] decimal(9,6) NOT NULL,
            [IsActive] bit NOT NULL,
            [CreatedAtUtc] datetime2 NOT NULL,
            [ResolvedAtUtc] datetime2 NULL,
            [ResolvedByUserId] uniqueidentifier NULL,
            [Note] nvarchar(300) NULL,
            CONSTRAINT [PK_EmergencyAlerts] PRIMARY KEY ([Id]),
            CONSTRAINT [FK_EmergencyAlerts_Trips_TripId] FOREIGN KEY ([TripId]) REFERENCES [Trips] ([Id]) ON DELETE SET NULL,
            CONSTRAINT [FK_EmergencyAlerts_Users_DriverId] FOREIGN KEY ([DriverId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
        );
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE TABLE [TripMessages] (
            [Id] uniqueidentifier NOT NULL,
            [TripId] uniqueidentifier NOT NULL,
            [SenderId] uniqueidentifier NOT NULL,
            [SenderRole] nvarchar(20) NOT NULL,
            [Text] nvarchar(1000) NULL,
            [AudioData] nvarchar(max) NULL,
            [CreatedAtUtc] datetime2 NOT NULL,
            CONSTRAINT [PK_TripMessages] PRIMARY KEY ([Id]),
            CONSTRAINT [FK_TripMessages_Trips_TripId] FOREIGN KEY ([TripId]) REFERENCES [Trips] ([Id]) ON DELETE CASCADE
        );
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_AuditLogs_CreatedAtUtc] ON [AuditLogs] ([CreatedAtUtc]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE UNIQUE INDEX [IX_DriverProfiles_LicensePlate] ON [DriverProfiles] ([LicensePlate]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_DriverProfiles_Status] ON [DriverProfiles] ([Status]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_EmergencyAlerts_DriverId] ON [EmergencyAlerts] ([DriverId]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_EmergencyAlerts_IsActive_CreatedAtUtc] ON [EmergencyAlerts] ([IsActive], [CreatedAtUtc]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_EmergencyAlerts_TripId] ON [EmergencyAlerts] ([TripId]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_OtpCodes_Phone_CreatedAtUtc] ON [OtpCodes] ([Phone], [CreatedAtUtc]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE UNIQUE INDEX [IX_RefreshTokens_TokenHash] ON [RefreshTokens] ([TokenHash]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_RefreshTokens_UserId_ExpiresAtUtc] ON [RefreshTokens] ([UserId], [ExpiresAtUtc]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_TripMessages_TripId_CreatedAtUtc] ON [TripMessages] ([TripId], [CreatedAtUtc]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_Trips_DriverId] ON [Trips] ([DriverId]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_Trips_PassengerId] ON [Trips] ([PassengerId]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_Trips_Status_CreatedAtUtc] ON [Trips] ([Status], [CreatedAtUtc]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        EXEC(N'CREATE UNIQUE INDEX [IX_Users_Email] ON [Users] ([Email]) WHERE [Email] IS NOT NULL');
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE UNIQUE INDEX [IX_Users_Phone] ON [Users] ([Phone]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        CREATE INDEX [IX_Users_Role] ON [Users] ([Role]);
    END;

    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261103183156_InitialCreate'
    )
    BEGIN
        INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261103183156_InitialCreate', N'10.0.14');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Normaliza teléfonos legados de 8 dígitos a 506XXXXXXXX solo si el canónico
-- no existe. Los casos en colisión se dejan intactos para revisión manual.
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261228120000_NormalizeLegacyPhones'
    )
    BEGIN
        UPDATE u
        SET u.[Phone] = N'506' + u.[Phone]
        FROM [Users] AS u
        WHERE LEN(u.[Phone]) = 8
          AND u.[Phone] NOT LIKE N'%[^0-9]%'
          AND NOT EXISTS (
              SELECT 1
              FROM [Users] AS c
              WHERE c.[Phone] = N'506' + u.[Phone]
          );

        INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261228120000_NormalizeLegacyPhones', N'10.0.14');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Una sola alerta activa por chofer (índice único filtrado) en lugar del
-- índice no único de DriverId. Las alertas resueltas se conservan como historial.
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261228203448_UniqueActiveEmergencyAlert'
    )
    BEGIN
        -- Reconcilia alertas activas duplicadas por chofer antes del índice único:
        -- conserva la más reciente (CreatedAtUtc DESC, Id DESC) y resuelve las anteriores.
        -- En este punto del script aún no existe ResolutionNote; solo se llenan los demás campos.
        ;WITH AlertasActivas AS (
            SELECT [Id],
                   ROW_NUMBER() OVER (
                       PARTITION BY [DriverId]
                       ORDER BY [CreatedAtUtc] DESC, [Id] DESC
                   ) AS rn
            FROM [EmergencyAlerts]
            WHERE [IsActive] = 1
        )
        UPDATE e
        SET e.[IsActive] = 0,
            e.[ResolvedAtUtc] = SYSUTCDATETIME(),
            e.[ResolvedByUserId] = NULL
        FROM [EmergencyAlerts] AS e
        INNER JOIN AlertasActivas AS a ON a.[Id] = e.[Id]
        WHERE a.rn > 1;

        IF EXISTS (
            SELECT * FROM sys.indexes
            WHERE [name] = N'IX_EmergencyAlerts_DriverId'
              AND [object_id] = OBJECT_ID(N'[EmergencyAlerts]')
        )
        BEGIN
            DROP INDEX [IX_EmergencyAlerts_DriverId] ON [EmergencyAlerts];
        END;

        IF NOT EXISTS (
            SELECT * FROM sys.indexes
            WHERE [name] = N'UX_EmergencyAlerts_DriverId_Active'
              AND [object_id] = OBJECT_ID(N'[EmergencyAlerts]')
        )
        BEGIN
            CREATE UNIQUE INDEX [UX_EmergencyAlerts_DriverId_Active]
            ON [EmergencyAlerts] ([DriverId])
            WHERE [IsActive] = 1;
        END;

        INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261228203448_UniqueActiveEmergencyAlert', N'10.0.14');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Nota de resolución de la central separada de la nota original del chofer (10-33).
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261228213000_EmergencyResolutionNote'
    )
    BEGIN
        IF COL_LENGTH(N'EmergencyAlerts', N'ResolutionNote') IS NULL
        BEGIN
            ALTER TABLE [EmergencyAlerts] ADD [ResolutionNote] nvarchar(300) NULL;
        END;

        INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261228213000_EmergencyResolutionNote', N'10.0.14');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Emergencias de pasajeros persistidas antes de avisar por WhatsApp (Lote 4).
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261228220000_PassengerEmergencies'
    )
    BEGIN
        IF OBJECT_ID(N'[PassengerEmergencies]', N'U') IS NULL
        BEGIN
            CREATE TABLE [PassengerEmergencies] (
                [Id] uniqueidentifier NOT NULL,
                [PassengerId] uniqueidentifier NOT NULL,
                [Description] nvarchar(1000) NOT NULL,
                [Latitude] decimal(9,6) NOT NULL,
                [Longitude] decimal(9,6) NOT NULL,
                [CreatedAtUtc] datetime2 NOT NULL,
                [DeliveryStatus] nvarchar(20) NOT NULL,
                [DeliveredAtUtc] datetime2 NULL,
                [DeliveryError] nvarchar(300) NULL,
                CONSTRAINT [PK_PassengerEmergencies] PRIMARY KEY ([Id]),
                CONSTRAINT [FK_PassengerEmergencies_Users_PassengerId] FOREIGN KEY ([PassengerId]) REFERENCES [Users] ([Id]) ON DELETE NO ACTION
            );
        END;

        IF NOT EXISTS (
            SELECT * FROM sys.indexes
            WHERE [name] = N'IX_PassengerEmergencies_CreatedAtUtc'
              AND [object_id] = OBJECT_ID(N'[PassengerEmergencies]')
        )
        BEGIN
            CREATE INDEX [IX_PassengerEmergencies_CreatedAtUtc] ON [PassengerEmergencies] ([CreatedAtUtc]);
        END;

        IF NOT EXISTS (
            SELECT * FROM sys.indexes
            WHERE [name] = N'IX_PassengerEmergencies_PassengerId_CreatedAtUtc'
              AND [object_id] = OBJECT_ID(N'[PassengerEmergencies]')
        )
        BEGIN
            CREATE INDEX [IX_PassengerEmergencies_PassengerId_CreatedAtUtc]
            ON [PassengerEmergencies] ([PassengerId], [CreatedAtUtc]);
        END;

        INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261228220000_PassengerEmergencies', N'10.0.14');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Un solo viaje activo por pasajero (índice único filtrado) sobre Trips.
-- El filtro usa AND de <> porque SQL Server rechaza OR en el predicado de un
-- índice filtrado; activo = no terminal (distinto de Completed y Cancelled).
-- Antes de crear el índice se reconcilian los duplicados de forma determinista:
-- por pasajero se conserva el viaje activo más reciente (CreatedAtUtc DESC, Id DESC)
-- y se cancelan los anteriores; luego se crea el índice único filtrado.
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261228230000_UniqueActiveTripPerPassenger'
    )
    BEGIN
        -- Reconcilia viajes activos duplicados por pasajero antes del índice único:
        -- conserva el más reciente (CreatedAtUtc DESC, Id DESC) y cancela los anteriores.
        ;WITH ViajesActivos AS (
            SELECT [Id],
                   ROW_NUMBER() OVER (
                       PARTITION BY [PassengerId]
                       ORDER BY [CreatedAtUtc] DESC, [Id] DESC
                   ) AS rn
            FROM [Trips]
            WHERE [Status] <> N'Completed' AND [Status] <> N'Cancelled'
        )
        UPDATE t
        SET t.[Status] = N'Cancelled',
            t.[CancelledAtUtc] = SYSUTCDATETIME(),
            t.[CancelReason] = N'Cancelado automáticamente por migración: viaje activo duplicado del pasajero'
        FROM [Trips] AS t
        INNER JOIN ViajesActivos AS v ON v.[Id] = t.[Id]
        WHERE v.rn > 1;

        IF NOT EXISTS (
            SELECT * FROM sys.indexes
            WHERE [name] = N'UX_Trips_PassengerId_Active'
              AND [object_id] = OBJECT_ID(N'[Trips]')
        )
        BEGIN
            CREATE UNIQUE INDEX [UX_Trips_PassengerId_Active]
            ON [Trips] ([PassengerId])
            WHERE [Status] <> 'Completed' AND [Status] <> 'Cancelled';
        END;

        INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261228230000_UniqueActiveTripPerPassenger', N'10.0.14');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Índices para las consultas de MaintenanceService (limpieza de OTP, tokens y
-- mensajes, y expiración de viajes pendientes).
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261228234500_PerformanceIndexes'
    )
    BEGIN
        IF NOT EXISTS (
            SELECT * FROM sys.indexes
            WHERE [name] = N'IX_OtpCodes_CreatedAtUtc'
              AND [object_id] = OBJECT_ID(N'[OtpCodes]')
        )
        BEGIN
            CREATE INDEX [IX_OtpCodes_CreatedAtUtc] ON [OtpCodes] ([CreatedAtUtc]);
        END;

        IF NOT EXISTS (
            SELECT * FROM sys.indexes
            WHERE [name] = N'IX_RefreshTokens_ExpiresAtUtc'
              AND [object_id] = OBJECT_ID(N'[RefreshTokens]')
        )
        BEGIN
            CREATE INDEX [IX_RefreshTokens_ExpiresAtUtc] ON [RefreshTokens] ([ExpiresAtUtc]);
        END;

        IF NOT EXISTS (
            SELECT * FROM sys.indexes
            WHERE [name] = N'IX_RefreshTokens_RevokedAtUtc'
              AND [object_id] = OBJECT_ID(N'[RefreshTokens]')
        )
        BEGIN
            CREATE INDEX [IX_RefreshTokens_RevokedAtUtc] ON [RefreshTokens] ([RevokedAtUtc]);
        END;

        IF NOT EXISTS (
            SELECT * FROM sys.indexes
            WHERE [name] = N'IX_TripMessages_CreatedAtUtc'
              AND [object_id] = OBJECT_ID(N'[TripMessages]')
        )
        BEGIN
            CREATE INDEX [IX_TripMessages_CreatedAtUtc] ON [TripMessages] ([CreatedAtUtc]);
        END;

        IF NOT EXISTS (
            SELECT * FROM sys.indexes
            WHERE [name] = N'IX_Trips_Status_ExpiresAtUtc'
              AND [object_id] = OBJECT_ID(N'[Trips]')
        )
        BEGIN
            CREATE INDEX [IX_Trips_Status_ExpiresAtUtc] ON [Trips] ([Status], [ExpiresAtUtc]);
        END;

        INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261228234500_PerformanceIndexes', N'10.0.14');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Compatibilidad de preferencias de chofer: los perfiles previos nacían sin
-- aceptar SINPE ni mascotas y bloqueaban solicitudes; se activan en los existentes.
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261229000000_DefaultDriverPreferences'
    )
    BEGIN
        UPDATE [DriverProfiles]
        SET [AcceptsSinpe] = 1,
            [AcceptsPets] = 1
        WHERE [AcceptsSinpe] = 0 OR [AcceptsPets] = 0;

        INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261229000000_DefaultDriverPreferences', N'10.0.14');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Coordenadas opcionales de recogida del viaje (nullable para compatibilidad).
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261229010000_TripPickupLocation'
    )
    BEGIN
        IF COL_LENGTH(N'Trips', N'PickupLatitude') IS NULL
        BEGIN
            ALTER TABLE [Trips] ADD [PickupLatitude] decimal(9,6) NULL;
        END;

        IF COL_LENGTH(N'Trips', N'PickupLongitude') IS NULL
        BEGIN
            ALTER TABLE [Trips] ADD [PickupLongitude] decimal(9,6) NULL;
        END;

        INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261229010000_TripPickupLocation', N'10.0.14');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO

-- Marca exclusiva del último GPS (separada de la actividad general del chofer).
BEGIN TRY
    BEGIN TRANSACTION;
    IF NOT EXISTS (
        SELECT * FROM [__EFMigrationsHistory]
        WHERE [MigrationId] = N'20261229030948_DriverLastLocationUtc'
    )
    BEGIN
        IF COL_LENGTH(N'DriverProfiles', N'LastLocationUtc') IS NULL
        BEGIN
            ALTER TABLE [DriverProfiles] ADD [LastLocationUtc] datetime2 NULL;
        END;

        INSERT INTO [__EFMigrationsHistory] ([MigrationId], [ProductVersion])
        VALUES (N'20261229030948_DriverLastLocationUtc', N'10.0.14');
    END;
    COMMIT TRANSACTION;
END TRY
BEGIN CATCH
    IF @@TRANCOUNT > 0 ROLLBACK TRANSACTION;
    THROW;
END CATCH;
GO
