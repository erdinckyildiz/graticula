using System;
using System.Collections.Generic;
using Graticula.Platform.Identity;

namespace Graticula.Platform.Schema;

/// <summary>
/// The platform store's schema history.
/// </summary>
/// <remarks>
/// <para>
/// <b>Append only — from the first tagged release.</b> A migration that has
/// shipped is never edited, because a store that already ran it will not run it
/// again and the two would silently diverge.
/// </para>
/// <para>
/// <b>Before that release, editing a migration is correct and this says so
/// deliberately.</b> No store exists that we do not control: the only databases
/// that have run these are throwaway test schemas. Adding a column by appending
/// a migration nobody needed would leave the initial schema permanently odd, to
/// honour a rule whose purpose — preventing divergence between stores — cannot
/// yet be served. The rule binds at v1.0.0, and the reason it does not bind now
/// is written here so the judgement is not re-made silently later.
/// </para>
/// <para>
/// Scope is <c>docs/v1-scope.md</c>: PostGIS only, ArcGIS FeatureServer,
/// VectorTileServer and GeometryServer, over hosted and registered data.
/// </para>
/// </remarks>
public static class PlatformMigrations
{
    /// <summary>The schema level this build was written against.</summary>
    public static SchemaVersion ComponentSchemaVersion => new(182);

    /// <summary>Every migration, in order.</summary>
    public static MigrationSet All { get; } = new(
    [
        CatalogueV1,
        IdentityV2,
        RolesV3,
        AuditV4,
        SharingV5,
        StatusV6,
        DatastoreV7,
        AttachmentQuotaV8,
        RelationshipsV9,
        SystemServicesV10,
        ServicesV11,
        GroupLayersV12,
        TileLifetimeV13,
        ServiceStyleV14,
        FolderCaseV15,
        ServiceCapabilitiesV16,
        ServiceCostCeilingsV17,
        FolderRegisterV18,
        SystemServiceStatusV19,
        SystemServiceBoundsV20,
        SystemServicePoolingV21,
        CredentialMustChangeV22,
        LayerSymbologyV23,
        ServiceRequestDeadlineV24,
        RolePrivilegesV25,
        GroupsV26,
        GroupSettingsV27,
        JobsV28,
        JobInspectKindV29,
        CoveragesV30,
        LogsV31,
        JobClaimIdentityV32,
        OwnerKeysV33,
        DeadLayerColumnDefaultsV34,
        LayerTimeFieldV35,
        GroupVisibilityWithoutPublicV36,
        GroupMemberListAndLeavingV37,
        SymbologyIsNoLongerBoundedV38,
        AServiceNamesItsReferenceV39,
        OneTableMayBeInManyServicesV40,
        AReferenceMayBeWrittenOutV41,
        AFieldListMayCarryOverridesV42,
        TheLayersDeadColumnsGoV43,
        GrantChangesAreAnnouncedV44,
        AClaimedJobHoldsALeaseV45,
        AFolderOfGeoParquetFilesIsASourceV46,
        DuckDbSourcesBeyondAFolderV47,
        ALayerHasAVisibleScaleRangeV48,
        ATokenMayBeBoundV49,
        ASessionMayBeScopedV50,
        OAuthV51,
        AWebMapIsASavedDocumentV52,
        ARelationshipHasANumberV53,
        ThePageSizeIsOneNumberV54,
        DomainsAreSharedV55,
        SignInThroughAnIdentityProviderV56,
        DirectoriesAndGroupMappingV57,
        SamlSignInV58,
        TheDefaultPageSizeGoesV59,
        AServiceMayCarryASpriteSheetV60,
        ATileCacheMayBeSeededV61,
        AServiceMayCarrySeveralStylesV62,
        AServiceMayBeTiledInAnotherReferenceV63,
        AServiceMayBeExportedAsATilePackageV64,
        ATileMayBeServedStaleAndAServiceHaveAQuotaV65,
        OwnersChooseEditingAndProtectDeletionV66,
        AWebMapIsSharedWithGroupsV67,
        ALayersRowsMayBeExportedAsAFileV68,
        AWebMapMayBeProtectedFromDeletionV69,
        AnItemCarriesTagsV70,
        AServiceMayBeAViewOfAnotherV71,
        AMembersContentHasFoldersV72,
        AnEditorMayChangeOnlyTheirOwnV73,
        AWebMapHasADescriptionAndAPictureV74,
        AServiceCountsItsUseV75,
        AnImageMayBeDownloadedV76,
        AMosaicHasACatalogV77,
        AClassifiedImageNamesItsClassesV78,
        AServiceTurnsOgcOffV79,
        AServiceStatesItsOgcTermsV80,
        AnImageServiceTurnsWcsOffV81,
        AServiceStatesItsInspireSettingsV82,
        ALayerMayCarryATitleV83,
        AnImageMayBeAnElevationSurfaceV84,
        AServiceStatesItsCreditsV85,
        ThePythonApiIsABuiltInAppV86,
        AnItemIsItsOwnRecordV87,
        ArcGisProIsABuiltInAppV88,
        ADocumentIsAnItemV89,
        MembersHaveProfilesAndCategoriesV90,
        AGroupMayBePublicV91,
        AMemberMayHaveASecondFactorV92,
        AnItemHasTermsCategoriesAndFavoritesV93,
        ADeletedItemWaitsInTheRecycleBinV94,
        ARegisteredDatabaseMayBeOracleV95,
        ARegisteredLayerMayKeepAttachmentsV96,
        ARegisteredDatabaseMayBeMySqlV97,
        ARegisteredDatabaseMayBeSqlServerV98,
        ALayerMayBeATableV99,
        OneDeploymentHoldsSeveralOrganisationsV100,
        AnOrganisationsLogsAreItsOwnV101,
        AServiceMayBeKeptWarmV102,
        AServiceNameIsItsOrganisationsV103,
        TheOtherNamesAreTheOrganisationsV104,
        AUsernameIsItsOrganisationsV105,
        AnOrganisationsRolesAreItsOwnV106,
        TwoOrganisationsPartnerV107,
        SharedWithEveryOrganisationV108,
        AnOrganisationDescribesItselfV109,
        AnAnalysisIsAJobV110,
        ADenseTileIsNotedV111,
        AToolboxIsAnItemV112,
        AServiceAccountHoldsClientSecretsV113,
        ABuiltInAppIsEveryOrganisationsV115,
        AServiceIsFoundByAStoredKeyV116,
        ASiteKnowsItsNodesV119,
        TheServerLogIsTheSitesV120,
        ADocumentKeepsAPictureV121,
        ANodeSaysWhichSchemaItReadsV125,
        AnItemIsRelatedToTheItemItWasPublishedFromV126,
        ALayerKnowsWhenItLastChangedV127,
        AnAppIsAnItemAndAnItemKeepsResourcesV128,
        AnExportsItemNamesItsJobV129,
        AWebhookTellsAnotherSystemWhatChangedV130,
        AnItemCarriesMetadataAndCommentsV131,
        ADocumentsPictureMayBeDrawnFromItsFirstPageV132,
        AGeneratedSceneLayerIsRelatedToItsFeatureLayerV133,
        AScenePackageAboveTheDocumentLimitIsAFileV134,
        AMobileWorkerIsAUserTypeV135,
        ARegisteredDatabaseKnowsThePublishersAddressV137,
        AServiceMayBeTakenOfflineV138,
        AMapAreaIsAnItemV139,
        AMapAreaMayHoldABasemapPackageV140,
        AMapAreaHoldsOnePackagePerServiceAndKindV141,
        APackageSaysWhetherItsFileIsWrittenV142,
        AMapAreaKeepsItsRefreshScheduleAndTileScaleV143,
        AFeatureExportKeepsItsFiltersV144,
        AServiceMayTrackItsChangesV145,
        AHostedLayerKeepsItsContingentValuesV146,
        AMemberSignsInWithACertificateOrWindowsV147,
        TheStoreRemembersItsFailoversV148,
        ANetworkServiceIsAnItemV149,
        AMembersJobsGoWithThemV150,
        AMemberKeepsAppResourcesV151,
        ARemoteAiClientSignsInV152,
        AClientIdIsAnOrganisationsOwnV153,
        ASignInsAccessTokensGoWithItV154,
        TheBuiltInRolesUseTheAssistantV155,
        TheAssistantsTokensAreCountedV156,
        GraticulaFormsSignsInV157,
        AViewMayJoinAnotherLayerV158,
        AServiceMayKeepBranchVersionsV159,
        AServiceMayBeANetworkV160,
        AServiceMayBeAParcelFabricV161,
        DeploymentsCollaborateV162,
        ALayerMayHoldOrientedImageryV163,
        AServiceHasASummaryOfItsOwnV164,
        AServiceMayBeLinearlyReferencedV165,
        TheRustGisExtensionSignsInV166,
        AStreamProcessesWhatItReceivesV167,
        AnAnnouncementMayBeDismissedV168,
        AGroupMayBeCarriedV169,
        TheQgisPluginSignsInV170,
        ANotebookMayBeRunV171,
        AWorkflowHasJobsV172,
        AGraphHasEntitiesV173,
        ALayerMayBeAGeodatabaseClassV174,
        ARasterFunctionMayBeRegisteredV175,
        ArcGisProSignsInToAPortalV176,
        AMachineSaysWhatItRunsV177,
        AMachineForNotebooksJoinsByAddressV178,
        PeopleShareWhereTheyAreV179,
        MembersAreToldV180,
        DataIsCheckedV181,
        ReportsAreMadeV182,
    ]);

    /// <summary>
    /// Reports are made — ADR-404 §5.4: with whose rights and when each is made, and the file of each run. The report itself is an item.
    /// </summary>
    /// <remarks>
    /// <b>The file is in the table</b>: some hundred kilobytes, of which the store lets go after twelve, so that a backup holds what was sent and
    /// a report that is deleted takes its files with it. <b>Expand</b>: two tables that a
    /// node older than this does not read.
    /// </remarks>
    private static Migration ReportsAreMadeV182 => Migration.Expand(
        new SchemaVersion(182),
        "Reports are made on a schedule, and what they made is kept (ADR-404).",

        """
        create table if not exists report_plan (
            item_id      uuid        not null primary key references document (item_id) on delete cascade,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            principal_id uuid        not null references principal (id) on delete cascade,
            hash         text        not null,
            next_at      timestamptz,
            origin       text
        )
        """,

        "create index if not exists report_plan_due on report_plan (next_at) where next_at is not null",

        "alter table report_plan enable row level security",

        "alter table report_plan force row level security",

        "drop policy if exists tenant_floor on report_plan",

        """
        create policy tenant_floor on report_plan
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists report_run (
            id         uuid        not null primary key,
            item_id    uuid        not null references document (item_id) on delete cascade,
            tenant_id  uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            state      text        not null check (state in ('queued', 'running', 'done', 'failed')),
            asked_by   text,
            created_at timestamptz not null default now(),
            started_at timestamptz,
            ended_at   timestamptz,
            beat_at    timestamptz,
            attempts   integer     not null default 0,
            why        text,
            results    jsonb       not null default '[]',
            send       boolean     not null default true,
            sent       integer,
            pages      integer,
            file       bytea
        )
        """,

        "create unique index if not exists report_run_one on report_run (item_id) where state in ('queued', 'running')",

        "create index if not exists report_run_of on report_run (item_id, created_at desc)",

        "alter table report_run enable row level security",

        "alter table report_run force row level security",

        "drop policy if exists tenant_floor on report_run",

        """
        create policy tenant_floor on report_run
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// Data quality checks are run — ADR-403 §5.5: with whose rights and when each is run, and what each run came to. The check itself is an
    /// item, and its findings are rows of a layer.
    /// </summary>
    /// <remarks>
    /// <b>One run of a check at a time</b>, which the partial index keeps true when two people ask at once. <b>Expand</b>: two tables that a
    /// node older than this does not read.
    /// </remarks>
    private static Migration DataIsCheckedV181 => Migration.Expand(
        new SchemaVersion(181),
        "Data quality checks are run, and what they came to is kept (ADR-403).",

        """
        create table if not exists quality_check (
            item_id      uuid        not null primary key references document (item_id) on delete cascade,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            principal_id uuid        not null references principal (id) on delete cascade,
            hash         text        not null,
            next_at      timestamptz
        )
        """,

        "create index if not exists quality_check_due on quality_check (next_at) where next_at is not null",

        "alter table quality_check enable row level security",

        "alter table quality_check force row level security",

        "drop policy if exists tenant_floor on quality_check",

        """
        create policy tenant_floor on quality_check
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists quality_run (
            id         uuid        not null primary key,
            item_id    uuid        not null references document (item_id) on delete cascade,
            tenant_id  uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            state      text        not null check (state in ('queued', 'running', 'done', 'failed')),
            asked_by   text,
            created_at timestamptz not null default now(),
            started_at timestamptz,
            ended_at   timestamptz,
            beat_at    timestamptz,
            attempts   integer     not null default 0,
            why        text,
            results    jsonb       not null default '[]'
        )
        """,

        "create unique index if not exists quality_run_one on quality_run (item_id) where state in ('queued', 'running')",

        "create index if not exists quality_run_of on quality_run (item_id, created_at desc)",

        "alter table quality_run enable row level security",

        "alter table quality_run force row level security",

        "drop policy if exists tenant_floor on quality_run",

        """
        create policy tenant_floor on quality_run
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// The server tells members what waits on them, in Studio and by mail — ADR-400: the mail that waits to be sent, the links that prove
    /// an address, the notifications, and who follows what.
    /// </summary>
    /// <remarks>
    /// <b>An address is verified by what it is, not by a flag</b>: <c>email_verified</c> holds the address that answered, so a changed
    /// address is unverified without any writer having to know. A link is kept as its hash, and a mail sealed, because its text may hold
    /// the link. One unread notification stands for a subject, which the unique index keeps true when two nodes raise it at once.
    /// <b>Expand</b>: five tables and a column that a node older than this does not read.
    /// </remarks>
    private static Migration MembersAreToldV180 => Migration.Expand(
        new SchemaVersion(180),
        "Members are told what waits on them, in Studio and by mail (ADR-400).",

        "alter table principal add column if not exists email_verified text null",

        """
        create table if not exists mail_outbox (
            id           uuid        not null primary key,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            principal_id uuid        references principal (id) on delete cascade,
            purpose      text        not null,
            body         bytea,
            key_version  integer     not null,
            status       text        not null default 'pending' check (status in ('pending', 'sent', 'failed')),
            attempts     integer     not null default 0,
            next_at      timestamptz not null default now(),
            error        text,
            created_at   timestamptz not null default now(),
            finished_at  timestamptz
        )
        """,

        "create index if not exists mail_outbox_due on mail_outbox (next_at) where status = 'pending'",

        "alter table mail_outbox enable row level security",

        "alter table mail_outbox force row level security",

        "drop policy if exists tenant_floor on mail_outbox",

        """
        create policy tenant_floor on mail_outbox
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists account_link (
            token_hash   bytea       not null primary key,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            principal_id uuid        not null references principal (id) on delete cascade,
            purpose      text        not null check (purpose in ('reset', 'invite', 'verify')),
            email        text        not null,
            created_at   timestamptz not null default now(),
            expires_at   timestamptz not null
        )
        """,

        "create index if not exists account_link_of on account_link (principal_id)",

        "alter table account_link enable row level security",

        "alter table account_link force row level security",

        "drop policy if exists tenant_floor on account_link",

        """
        create policy tenant_floor on account_link
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists notification (
            id           uuid        not null primary key,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            principal_id uuid        not null references principal (id) on delete cascade,
            kind         text        not null,
            subject      text        not null,
            item_id      uuid        references item (id) on delete cascade,
            data         jsonb       not null default '{}'::jsonb,
            link         text        not null,
            count        integer     not null default 1,
            created_at   timestamptz not null default now(),
            updated_at   timestamptz not null default now(),
            read_at      timestamptz,
            mailed_at    timestamptz
        )
        """,

        "create unique index if not exists notification_one_unread on notification (principal_id, kind, subject) where read_at is null",

        "create index if not exists notification_of on notification (principal_id, updated_at desc)",

        "create index if not exists notification_unmailed on notification (updated_at) where mailed_at is null and read_at is null",

        "alter table notification enable row level security",

        "alter table notification force row level security",

        "drop policy if exists tenant_floor on notification",

        """
        create policy tenant_floor on notification
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists notification_follow (
            principal_id uuid        not null references principal (id) on delete cascade,
            item_id      uuid        not null references item (id) on delete cascade,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            created_at   timestamptz not null default now(),
            primary key (principal_id, item_id)
        )
        """,

        "create index if not exists notification_follow_item on notification_follow (item_id)",

        "alter table notification_follow enable row level security",

        "alter table notification_follow force row level security",

        "drop policy if exists tenant_floor on notification_follow",

        """
        create policy tenant_floor on notification_follow
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists notification_setting (
            principal_id uuid        not null primary key references principal (id) on delete cascade,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            mail         boolean     not null default true,
            quiet        text[]      not null default '{}',
            mailed_at    timestamptz
        )
        """,

        "alter table notification_setting enable row level security",

        "alter table notification_setting force row level security",

        "drop policy if exists tenant_floor on notification_setting",

        """
        create policy tenant_floor on notification_setting
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// People in the field share where they are, with whoever a view names — ADR-398: the positions, whether each person is sharing, the
    /// views, and the Android app's sign-in.
    /// </summary>
    /// <remarks>
    /// A position's key is its person and its time, so one sent twice is kept once. Everything goes with the member it is about.
    /// The insert skips itself when any organization holds the id, as migration 157's does. <b>Expand</b>: four tables and a built-in
    /// app that a node older than this does not read.
    /// </remarks>
    private static Migration PeopleShareWhereTheyAreV179 => Migration.Expand(
        new SchemaVersion(179),
        "People in the field share where they are with whoever a view names (ADR-398).",

        """
        create table if not exists location_fix (
            principal_id uuid        not null references principal (id) on delete cascade,
            at           timestamptz not null,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            lon          double precision not null,
            lat          double precision not null,
            accuracy     real,
            altitude     real,
            speed        real,
            heading      real,
            battery      smallint,
            primary key (principal_id, at)
        )
        """,

        "create index if not exists location_fix_age on location_fix (tenant_id, at)",

        "alter table location_fix enable row level security",

        "alter table location_fix force row level security",

        "drop policy if exists tenant_floor on location_fix",

        """
        create policy tenant_floor on location_fix
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists location_sharing (
            principal_id uuid        not null primary key references principal (id) on delete cascade,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            sharing      boolean     not null,
            since        timestamptz not null,
            heard_at     timestamptz not null
        )
        """,

        "alter table location_sharing enable row level security",

        "alter table location_sharing force row level security",

        "drop policy if exists tenant_floor on location_sharing",

        """
        create policy tenant_floor on location_sharing
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists location_view (
            id           uuid        not null primary key,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            name         text        not null
        )
        """,

        "create unique index if not exists location_view_name on location_view (tenant_id, lower(name))",

        "alter table location_view enable row level security",

        "alter table location_view force row level security",

        "drop policy if exists tenant_floor on location_view",

        """
        create policy tenant_floor on location_view
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists location_view_member (
            view_id      uuid        not null references location_view (id) on delete cascade,
            principal_id uuid        not null references principal (id) on delete cascade,
            role         text        not null check (role in ('shown', 'viewer')),
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            primary key (view_id, principal_id, role)
        )
        """,

        "create index if not exists location_view_member_person on location_view_member (principal_id, role)",

        "alter table location_view_member enable row level security",

        "alter table location_view_member force row level security",

        "drop policy if exists tenant_floor on location_view_member",

        """
        create policy tenant_floor on location_view_member
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        insert into oauth_app (tenant_id, client_id, title, redirect_uris, builtin)
        select '10000000-0000-0000-0000-000000000001', 'graticula-field', 'Graticula Field', array['graticula-field://auth/'], true
        where not exists (select 1 from oauth_app where client_id = 'graticula-field')
        """);

    /// <summary>
    /// A machine for notebooks joins by the server's address — ADR-397: who it is, the code it is waiting to take or the key it took, and
    /// what it offers while it is connected.
    /// </summary>
    /// <remarks>
    /// The code and the key are kept as hashes. It is the system's: a machine runs the notebooks of every organisation. <b>Expand</b>: one
    /// table, which a node older than this does not read.
    /// </remarks>
    private static Migration AMachineForNotebooksJoinsByAddressV178 => Migration.Expand(
        new SchemaVersion(178),
        "A machine for notebooks joins the site by its address (ADR-397).",

        """
        create table if not exists notebook_machine (
            id uuid primary key,
            name text not null unique,
            code_hash bytea unique,
            code_expires timestamptz,
            key_hash bytea,
            joined_at timestamptz,
            last_seen timestamptz,
            address text,
            version text,
            configured_state text not null default 'started'
                check (configured_state in ('started', 'stopped', 'maintenance')),
            offer text
        )
        """);

    /// <summary>
    /// A machine of a site says what it is for, and what it offers notebooks — ADR-396: its role where it has one, and the packages,
    /// the memory and the number of notebooks it runs at once.
    /// </summary>
    /// <remarks><b>Expand</b>: two nullable columns, written with the heartbeat; a node older than this neither writes nor reads them.</remarks>
    private static Migration AMachineSaysWhatItRunsV177 => Migration.Expand(
        new SchemaVersion(177),
        "A machine of a site says its role and what it offers notebooks (ADR-396).",

        "alter table site_node add column if not exists role text",

        "alter table site_node add column if not exists notebooks text");

    /// <summary>
    /// ArcGIS Pro signs in to an Enterprise portal as <c>arcgispro</c>, which is a built-in app too — ADR-076 condition 3.
    /// </summary>
    /// <remarks>
    /// Migration 88 registered <c>arcgisprodesktop</c>, the id Pro was seen to send to ArcGIS Online. To this server Pro 3.7's
    /// own window sends <c>client_id=arcgispro&amp;expiration=129600&amp;redirect_uri=urn:ietf:wg:oauth:2.0:oob&amp;response_type=code</c>,
    /// and it was answered <i>No app is registered here as 'arcgispro'</i> (2026-12-31). Both rows stay. The insert skips
    /// itself when any organization holds the id, as migration 157's does. <b>Expand</b>: one more built-in app to an older node.
    /// </remarks>
    private static Migration ArcGisProSignsInToAPortalV176 => Migration.Expand(
        new SchemaVersion(176),
        "ArcGIS Pro signs in to a portal as arcgispro, a built-in OAuth app (ADR-076 condition 3).",

        """
        insert into oauth_app (tenant_id, client_id, title, redirect_uris, builtin)
        select '10000000-0000-0000-0000-000000000001', 'arcgispro', 'ArcGIS Pro', array['urn:ietf:wg:oauth:2.0:oob'], true
        where not exists (select 1 from oauth_app where client_id = 'arcgispro')
        """);

    /// <summary>
    /// A raster function may be registered — ADR-395: its files as they were sent, and what it says it takes. Its organization's own,
    /// and one name in it.
    /// </summary>
    /// <remarks><b>Expand</b>: a node older than this refuses such a function's name as one it does not have.</remarks>
    private static Migration ARasterFunctionMayBeRegisteredV175 => Migration.Expand(
        new SchemaVersion(175),
        "A raster function may be registered with the server (ADR-395).",

        """
        create table if not exists raster_function (
            id                 uuid        not null primary key,
            tenant_id          uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            name               text        not null,
            description        text        not null default '',
            module             text        not null,
            package_name       text        not null,
            template_name      text        not null default '',
            package            bytea       not null,
            parameters         jsonb       not null,
            owner_principal_id uuid        references principal (id) on delete set null,
            revision           integer     not null default 1,
            created_at         timestamptz not null default now(),
            updated_at         timestamptz not null default now()
        )
        """,

        "alter table raster_function enable row level security",

        "alter table raster_function force row level security",

        "drop policy if exists tenant_floor on raster_function",

        """
        create policy tenant_floor on raster_function
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create unique index if not exists raster_function_name on raster_function (tenant_id, lower(name))");

    /// <summary>
    /// A layer may be a class of an enterprise geodatabase — ADR-389: which of its table's rows are the class's rows now, and
    /// whether its shape is Esri's <c>ST_GEOMETRY</c>. Null for every other layer.
    /// </summary>
    /// <remarks><b>Expand</b>: a node older than this reads such a layer's table plainly until it is upgraded.</remarks>
    private static Migration ALayerMayBeAGeodatabaseClassV174 => Migration.Expand(
        new SchemaVersion(174),
        "A layer may be a versioned, archived or ST_GEOMETRY class of an enterprise geodatabase (ADR-389).",

        "alter table layer add column if not exists geodatabase jsonb");

    /// <summary>
    /// A graph has entities and relationships — ADR-388: what a <c>Knowledge Graph</c> item's types describe, and the functions a
    /// question's values are compared and reckoned with.
    /// </summary>
    /// <remarks>
    /// <b>The functions read only what they are given</b>, so that they may stand in an index and in a parallel plan. <b>Expand</b>: a
    /// node older than this has no door to these tables. The item's removal takes them with it, into the recycle bin and back.
    /// </remarks>
    private static Migration AGraphHasEntitiesV173 => Migration.Expand(
        new SchemaVersion(173),
        "A graph has entities and relationships, and questions are asked of them (ADR-388).",

        """
        create table if not exists knowledge_entity (
            id             uuid        not null primary key,
            tenant_id      uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            item_id        uuid        not null references document (item_id) on delete cascade,
            type           text        not null,
            properties     jsonb       not null default '{}'::jsonb,
            key_value      text,
            words          tsvector    not null default ''::tsvector,
            created_by     text        not null default '',
            created_at     timestamptz not null default now(),
            changed_by     text        not null default '',
            changed_at     timestamptz not null default now(),
            version        bigint      not null default 1
        )
        """,

        "alter table knowledge_entity enable row level security",

        "alter table knowledge_entity force row level security",

        "drop policy if exists tenant_floor on knowledge_entity",

        """
        create policy tenant_floor on knowledge_entity
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists knowledge_entity_of_type on knowledge_entity (item_id, type, id)",

        "create unique index if not exists knowledge_entity_key on knowledge_entity (item_id, type, key_value) where key_value is not null",

        "create index if not exists knowledge_entity_properties on knowledge_entity using gin (properties jsonb_path_ops)",

        "create index if not exists knowledge_entity_words on knowledge_entity using gin (words)",

        """
        create table if not exists knowledge_relation (
            id             uuid        not null primary key,
            tenant_id      uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            item_id        uuid        not null references document (item_id) on delete cascade,
            type           text        not null,
            origin_id      uuid        not null references knowledge_entity (id) on delete cascade,
            destination_id uuid        not null references knowledge_entity (id) on delete cascade,
            properties     jsonb       not null default '{}'::jsonb,
            created_by     text        not null default '',
            created_at     timestamptz not null default now(),
            changed_by     text        not null default '',
            changed_at     timestamptz not null default now(),
            version        bigint      not null default 1
        )
        """,

        "alter table knowledge_relation enable row level security",

        "alter table knowledge_relation force row level security",

        "drop policy if exists tenant_floor on knowledge_relation",

        """
        create policy tenant_floor on knowledge_relation
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists knowledge_relation_of_type on knowledge_relation (item_id, type, id)",

        "create index if not exists knowledge_relation_origin on knowledge_relation (origin_id, type)",

        "create index if not exists knowledge_relation_destination on knowledge_relation (destination_id, type)",

        """
        create or replace function kg_number(j jsonb) returns numeric language sql immutable parallel safe as $$
            select case jsonb_typeof(j) when 'number' then (j #>> '{}')::numeric end
        $$
        """,

        """
        create or replace function kg_tidy(n numeric) returns numeric language sql immutable parallel safe as $$
            select case when n = trunc(n) and scale(n) > 0 then round(n, 1) else trim_scale(n) end
        $$
        """,

        """
        create or replace function kg_text(j jsonb) returns text language sql immutable parallel safe as $$
            select case jsonb_typeof(j) when 'string' then j #>> '{}' end
        $$
        """,

        """
        create or replace function kg_properties(j jsonb) returns jsonb language sql immutable parallel safe as $$
            select case when jsonb_typeof(j) = 'object' then case when j ? 'object' and j ? 'properties' then j -> 'properties' else j end end
        $$
        """,

        """
        create or replace function kg_property(j jsonb, k text) returns jsonb language sql immutable parallel safe as $$
            select case when jsonb_typeof(j) = 'object' then nullif(case when j ? 'object' and j ? 'properties' then j -> 'properties' -> k else j -> k end, 'null'::jsonb) end
        $$
        """,

        """
        create or replace function kg_keys(j jsonb) returns jsonb language sql immutable parallel safe as $$
            select case when jsonb_typeof(j) = 'object' then (select coalesce(jsonb_agg(k order by k), '[]'::jsonb) from jsonb_object_keys(j) k) end
        $$
        """,

        """
        create or replace function kg_size(j jsonb) returns jsonb language sql immutable parallel safe as $$
            select case jsonb_typeof(j) when 'array' then to_jsonb(jsonb_array_length(j)) when 'string' then to_jsonb(length(j #>> '{}')) when 'object' then case when j ->> 'object' = 'path' then to_jsonb(jsonb_array_length(j -> 'path') / 2) end end
        $$
        """,

        """
        create or replace function kg_at(j jsonb, n jsonb) returns jsonb language sql immutable parallel safe as $$
            select nullif(case when jsonb_typeof(j) = 'array' and jsonb_typeof(n) = 'number' and abs((n #>> '{}')::numeric) < 1000000000 then j -> (n #>> '{}')::numeric::integer when jsonb_typeof(n) = 'string' then kg_property(j, n #>> '{}') end, 'null'::jsonb)
        $$
        """,

        """
        create or replace function kg_slice(j jsonb, a numeric, b numeric) returns jsonb language sql immutable parallel safe as $$
            select case when jsonb_typeof(j) = 'array' then (
                select coalesce(jsonb_agg(x order by i), '[]'::jsonb) from jsonb_array_elements(j) with ordinality e(x, i)
                where i > case when coalesce(a, 0) < 0 then jsonb_array_length(j) + a else coalesce(a, 0) end
                  and i <= case when b < 0 then jsonb_array_length(j) + b else coalesce(b, jsonb_array_length(j)) end) end
        $$
        """,

        """
        create or replace function kg_in(x jsonb, l jsonb) returns boolean language sql immutable parallel safe as $$
            select case when l is null then null when jsonb_typeof(l) <> 'array' then x = l when jsonb_array_length(l) = 0 then false when x is null then null
                when exists (select 1 from jsonb_array_elements(l) e(v) where v = x) then true
                when exists (select 1 from jsonb_array_elements(l) e(v) where jsonb_typeof(v) = 'null') then null else false end
        $$
        """,

        """
        create or replace function kg_compare(a jsonb, b jsonb) returns integer language sql immutable parallel safe as $$
            select case when jsonb_typeof(a) <> jsonb_typeof(b) then null
                when jsonb_typeof(a) = 'number' then sign(kg_number(a) - kg_number(b))::integer
                when jsonb_typeof(a) in ('string', 'boolean') then case when (a #>> '{}') collate "C" < (b #>> '{}') collate "C" then -1 when a = b then 0 else 1 end end
        $$
        """,

        """
        create or replace function kg_add(a jsonb, b jsonb) returns jsonb language sql immutable parallel safe as $$
            select case when a is null or b is null then null
                when jsonb_typeof(a) = 'number' and jsonb_typeof(b) = 'number' then to_jsonb(kg_number(a) + kg_number(b))
                when jsonb_typeof(a) = 'array' and jsonb_typeof(b) = 'array' then a || b
                when jsonb_typeof(a) = 'array' then a || jsonb_build_array(b) when jsonb_typeof(b) = 'array' then jsonb_build_array(a) || b
                when jsonb_typeof(a) = 'string' or jsonb_typeof(b) = 'string' then to_jsonb((a #>> '{}') || (b #>> '{}')) end
        $$
        """,

        """
        create or replace function kg_reckon(op text, a numeric, b numeric) returns jsonb language sql immutable parallel safe as $$
            select to_jsonb(case op when '-' then a - b when '*' then a * b
                when '/' then case when scale(a) = 0 and scale(b) = 0 then trunc(a / nullif(b, 0)) else kg_tidy(a / nullif(b, 0)) end
                when '%' then a % nullif(b, 0)
                when '^' then case when abs(b) <= 100 and abs(a) <= 1e15 and (a > 0 or b = trunc(b)) and (a <> 0 or b >= 0) then kg_tidy(power(a, b)) end end)
        $$
        """,

        """
        create or replace function kg_to_number(j jsonb, whole boolean) returns jsonb language sql immutable parallel safe as $$
            select to_jsonb(case when whole then trunc(n) else n end) from (select case when jsonb_typeof(j) in ('number', 'string')
                and (j #>> '{}') ~ '^\s*[+-]?(\d{1,60}(\.\d{0,60})?|\.\d{1,60})([eE][+-]?\d{1,2})?\s*$' then (j #>> '{}')::numeric end n) v
        $$
        """,

        """
        create or replace function kg_in_box(j jsonb, west numeric, south numeric, east numeric, north numeric) returns boolean language sql immutable parallel safe as $$
            select case when jsonb_typeof(j -> 'bbox') = 'array' then
                (case when west <= east then kg_number(j #> '{bbox,0}') <= east and kg_number(j #> '{bbox,2}') >= west
                      else kg_number(j #> '{bbox,0}') <= east or kg_number(j #> '{bbox,2}') >= west end)
                and kg_number(j #> '{bbox,1}') <= north and kg_number(j #> '{bbox,3}') >= south end
        $$
        """);

    /// <summary>
    /// A workflow has jobs — ADR-387: the jobs made from its templates, what happened to each, the files added to them, and who
    /// saved the workflow as it is, with whose rights the server does what a job asks of it.
    /// </summary>
    /// <remarks>
    /// <b>A job keeps the template it was created from</b>, as text, so that changing the workflow changes no job already under way.
    /// The item's removal takes the jobs with it, into the recycle bin and back. <b>Expand</b>: a node older than this has no door to
    /// these tables, and does nothing for the jobs in them.
    /// </remarks>
    private static Migration AWorkflowHasJobsV172 => Migration.Expand(
        new SchemaVersion(172),
        "A workflow has jobs, moved through its steps by people and by the server (ADR-387).",

        """
        create table if not exists workflow_author (
            item_id      uuid        not null primary key references document (item_id) on delete cascade,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            principal_id uuid        not null references principal (id) on delete cascade,
            hash         text        not null
        )
        """,

        "alter table workflow_author enable row level security",

        "alter table workflow_author force row level security",

        "drop policy if exists tenant_floor on workflow_author",

        """
        create policy tenant_floor on workflow_author
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists workflow_job (
            id           uuid        not null primary key,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            item_id      uuid        not null references document (item_id) on delete cascade,
            template_id  text        not null,
            template     text        not null,
            author_id    uuid,
            number       integer     not null,
            title        text        not null,
            status       text        not null check (status in ('open', 'held', 'done', 'cancelled')),
            priority     text        not null,
            creator      text        not null,
            assigned     jsonb       not null,
            due          date,
            fields       jsonb       not null default '{}'::jsonb,
            answers      jsonb       not null default '{}'::jsonb,
            location     text,
            at           jsonb       not null default '[]'::jsonb,
            waits_on     text[]      not null default '{}',
            working      boolean     not null default false,
            parent_id    uuid,
            origin       text        not null default '',
            version      bigint      not null default 1,
            created_at   timestamptz not null default now(),
            changed_at   timestamptz not null default now(),
            closed_at    timestamptz,
            unique (item_id, number)
        )
        """,

        "alter table workflow_job enable row level security",

        "alter table workflow_job force row level security",

        "drop policy if exists tenant_floor on workflow_job",

        """
        create policy tenant_floor on workflow_job
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists workflow_job_waits on workflow_job using gin (waits_on)",

        "create index if not exists workflow_job_working on workflow_job (changed_at) where working",

        "create index if not exists workflow_job_parent on workflow_job (parent_id) where parent_id is not null",

        """
        create table if not exists workflow_event (
            id           bigserial   not null primary key,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            job_id       uuid        not null references workflow_job (id) on delete cascade,
            kind         text        not null,
            by_name      text        not null default '',
            step         text,
            said         text,
            created_at   timestamptz not null default now()
        )
        """,

        "alter table workflow_event enable row level security",

        "alter table workflow_event force row level security",

        "drop policy if exists tenant_floor on workflow_event",

        """
        create policy tenant_floor on workflow_event
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists workflow_event_of_job on workflow_event (job_id, id)",

        """
        create table if not exists workflow_file (
            id           uuid        not null primary key,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            job_id       uuid        not null references workflow_job (id) on delete cascade,
            name         text        not null,
            size         bigint      not null,
            by_name      text        not null,
            content      bytea       not null,
            created_at   timestamptz not null default now()
        )
        """,

        "alter table workflow_file enable row level security",

        "alter table workflow_file force row level security",

        "drop policy if exists tenant_floor on workflow_file",

        """
        create policy tenant_floor on workflow_file
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists workflow_file_of_job on workflow_file (job_id)");

    /// <summary>
    /// A notebook may be run on this server — ADR-385: the sessions people open and the runs made whole, the cells sent to each
    /// with what they answered, and what is run on a schedule.
    /// </summary>
    /// <remarks>
    /// <b>A session's id is its job's</b>, and its cells are a queue in the store, so that any node answers a request about a process
    /// another one holds. A cell's <c>version</c> grows with every change, which is how a page asks for what is new.
    /// <b>Expand</b>, with migration 61's consequence: a node older than this does not know the job's kind.
    /// </remarks>
    private static Migration ANotebookMayBeRunV171 => Migration.Expand(
        new SchemaVersion(171),
        "A notebook may be run here, by a person or on a schedule (ADR-385).",

        "alter table job drop constraint if exists job_kind_known",

        """
        alter table job add constraint job_kind_known
          check (kind in ('geodatabase.inspect', 'geodatabase.import', 'tile.seed', 'tile.export', 'feature.export',
                          'analysis.run', 'tool.run', 'group.package', 'notebook.run'))
        """,

        """
        create table if not exists portal_task (
            id           uuid        not null primary key,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            principal_id uuid        not null references principal (id) on delete cascade,
            title        text        not null,
            type         text        not null,
            item_id      uuid        not null references document (item_id) on delete cascade,
            cron         text        not null,
            parameters   jsonb       not null default '{}'::jsonb,
            most         integer     check (most > 0),
            times        integer     not null default 0,
            active       boolean     not null default true,
            origin       text        not null default '',
            created_at   timestamptz not null default now(),
            changed_at   timestamptz not null default now(),
            last_run_at  timestamptz
        )
        """,

        "alter table portal_task enable row level security",

        "alter table portal_task force row level security",

        "drop policy if exists tenant_floor on portal_task",

        """
        create policy tenant_floor on portal_task
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists portal_task_of_member on portal_task (principal_id)",

        """
        create table if not exists notebook_session (
            id           uuid        not null primary key,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            item_id      uuid        not null references document (item_id) on delete cascade,
            principal_id uuid        not null references principal (id) on delete cascade,
            whole        boolean     not null,
            state        text        not null default 'starting' check (state in ('starting', 'ready', 'ended')),
            why          text,
            origin       text        not null default '',
            parameters   jsonb,
            keep         boolean     not null default false,
            task_id      uuid,
            stop_asked   boolean     not null default false,
            failed       boolean     not null default false,
            created_at   timestamptz not null default now(),
            ended_at     timestamptz
        )
        """,

        "alter table notebook_session enable row level security",

        "alter table notebook_session force row level security",

        "drop policy if exists tenant_floor on notebook_session",

        """
        create policy tenant_floor on notebook_session
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists notebook_session_of_item on notebook_session (item_id, created_at desc)",

        "create index if not exists notebook_session_of_task on notebook_session (task_id, created_at desc) where task_id is not null",

        "create sequence if not exists notebook_cell_version",

        """
        create table if not exists notebook_cell (
            session_id   uuid        not null references notebook_session (id) on delete cascade,
            sequence     integer     not null,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            cell         text        not null,
            code         text        not null,
            state        text        not null default 'queued' check (state in ('queued', 'running', 'ok', 'error', 'stopped', 'skipped')),
            count        integer,
            outputs      jsonb       not null default '[]'::jsonb,
            seconds      double precision,
            version      bigint      not null default nextval('notebook_cell_version'),
            primary key (session_id, sequence)
        )
        """,

        "alter table notebook_cell enable row level security",

        "alter table notebook_cell force row level security",

        "drop policy if exists tenant_floor on notebook_cell",

        """
        create policy tenant_floor on notebook_cell
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>The QGIS plugin is an app that people sign in to with their browser — ADR-393.</summary>
    /// <remarks><b>Expand</b>, and migration 166's row for another client: an administrator's own row under this id stays.</remarks>
    private static Migration TheQgisPluginSignsInV170 => Migration.Expand(
        new SchemaVersion(170),
        "The QGIS plugin is registered to sign people in with their browser (ADR-393).",

        """
        insert into oauth_app (client_id, title, redirect_uris, builtin)
        values ('graticula-qgis', 'Graticula for QGIS', array['http://127.0.0.1/'], true)
        on conflict do nothing
        """);

    /// <summary>
    /// A layer of camera points may hold oriented imagery — ADR-374: what its images are, and the registered data store they
    /// are read from.
    /// </summary>
    /// <remarks>
    /// <b>Expand</b>: null for every layer before this, and a node older than this serves the layer as a feature layer.
    /// The data store is not a foreign key inside the document: a store that is gone leaves images that do not open, not a
    /// layer that cannot be read.
    /// </remarks>
    private static Migration ALayerMayHoldOrientedImageryV163 => Migration.Expand(
        new SchemaVersion(163),
        "A layer of camera points may hold oriented imagery (ADR-374).",

        "alter table layer add column if not exists oriented_imagery jsonb",

        "alter table layer add column if not exists image_store uuid");

    /// <summary>A group's items may be packed into a file, and unpacked from one, as a job — ADR-383.</summary>
    /// <remarks><b>Expand</b>, with migration 61's consequence: a node older than this does not know the kind.</remarks>
    private static Migration AGroupMayBeCarriedV169 => Migration.Expand(
        new SchemaVersion(169),
        "Packing a group's content, and unpacking it, is a job (ADR-383).",

        "alter table job drop constraint if exists job_kind_known",

        """
        alter table job add constraint job_kind_known
          check (kind in ('geodatabase.inspect', 'geodatabase.import', 'tile.seed', 'tile.export', 'feature.export',
                          'analysis.run', 'tool.run', 'group.package'))
        """);

    /// <summary>Which of the project's announcements an administrator has put away — ADR-382.</summary>
    /// <remarks><b>Expand</b>: a node older than this shows no announcements.</remarks>
    private static Migration AnAnnouncementMayBeDismissedV168 => Migration.Expand(
        new SchemaVersion(168),
        "An administrator may dismiss an announcement (ADR-382).",

        """
        create table if not exists announcement_dismissed (
            principal_id    uuid        not null references principal (id) on delete cascade,
            announcement_id text        not null,
            tenant_id       uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            dismissed_at    timestamptz not null default now(),
            primary key (principal_id, announcement_id)
        )
        """,

        "alter table announcement_dismissed enable row level security",

        "alter table announcement_dismissed force row level security",

        "drop policy if exists tenant_floor on announcement_dismissed",

        """
        create policy tenant_floor on announcement_dismissed
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A stream processes what it receives — ADR-381: its rules, where each of its tracks was last and what has been said of it, and
    /// the alerts that were raised.
    /// </summary>
    /// <remarks>
    /// <b>The rules are not in the stream's document</b>, whose content everyone it is shared with may read: a feed's address, a
    /// webhook's and the layers looked in are its owner's. The two secrets are sealed together. A track's <c>state</c> is what the
    /// processor needs of it and nothing a client reads. <b>Expand</b>: a node older than this delivers a stream as it was sent.
    /// </remarks>
    private static Migration AStreamProcessesWhatItReceivesV167 => Migration.Expand(
        new SchemaVersion(167),
        "A stream may read a feed, compute on what it receives and raise alerts (ADR-381).",

        """
        create table if not exists stream_rules (
            stream_id   uuid        not null primary key references document (item_id) on delete cascade,
            tenant_id   uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            definition  jsonb       not null,
            version     bigint      not null default 1,
            origin      text        not null default '',
            secret      bytea,
            key_version integer,
            next_at     timestamptz,
            feed        jsonb       not null default '{}'::jsonb,
            changed_at  timestamptz not null default now()
        )
        """,

        "alter table stream_rules enable row level security",

        "alter table stream_rules force row level security",

        "drop policy if exists tenant_floor on stream_rules",

        """
        create policy tenant_floor on stream_rules
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists stream_rules_next on stream_rules (next_at) where next_at is not null",

        """
        create table if not exists stream_track (
            stream_id  uuid        not null references stream_rules (stream_id) on delete cascade,
            tenant_id  uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            track      text        not null,
            heard_at   timestamptz not null,
            state      jsonb       not null,
            primary key (stream_id, track)
        )
        """,

        "alter table stream_track enable row level security",

        "alter table stream_track force row level security",

        "drop policy if exists tenant_floor on stream_track",

        """
        create policy tenant_floor on stream_track
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists stream_track_heard on stream_track (stream_id, heard_at)",

        """
        create table if not exists stream_alert (
            id         bigint      generated always as identity primary key,
            stream_id  uuid        not null references stream_rules (stream_id) on delete cascade,
            tenant_id  uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            name       text        not null,
            kind       text        not null,
            track      text        not null,
            area       text,
            raised_at  timestamptz not null default now(),
            observed_at timestamptz,
            detail     jsonb       not null default '{}'::jsonb,
            delivery   text        check (delivery in ('waiting', 'sent', 'failed')),
            attempts   integer     not null default 0,
            next_at    timestamptz,
            error      text
        )
        """,

        "alter table stream_alert enable row level security",

        "alter table stream_alert force row level security",

        "drop policy if exists tenant_floor on stream_alert",

        """
        create policy tenant_floor on stream_alert
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists stream_alert_recent on stream_alert (stream_id, id desc)",

        "create index if not exists stream_alert_due on stream_alert (next_at) where delivery = 'waiting'");

    /// <summary>The RustGIS extension is an app that people sign in to with their browser — ADR-391.</summary>
    /// <remarks>
    /// <b>One row, and not over an administrator's.</b> The address is this machine's, at whatever port the extension got. The table's key is the organisation and the id, so the conflict names no column.
    /// </remarks>
    private static Migration TheRustGisExtensionSignsInV166 => Migration.Expand(
        new SchemaVersion(166),
        "The RustGIS extension is registered to sign people in with their browser (ADR-391).",

        """
        insert into oauth_app (client_id, title, redirect_uris, builtin)
        values ('graticula-rustgis', 'Graticula for RustGIS', array['http://127.0.0.1/'], true)
        on conflict do nothing
        """);

    /// <summary>
    /// A hosted feature service may have a linear referencing system — ADR-378: its description, who holds which route while they
    /// edit it, and what each person has set for their edits.
    /// </summary>
    /// <remarks>
    /// <b>A lock is of a network's route or line, or of an event layer on it</b> (<c>event_layer</c> is -1 for the route itself), and one
    /// person has it in one version. The version is not referred to, because the default has no row; it is written as the service's own
    /// id. A system that is taken down is kept with <c>removed_at</c>, so that setting it up again on the same layers starts from what
    /// it was. <b>Expand</b>: a node older than this serves the layers, and has no linear referencing of them.
    /// </remarks>
    private static Migration AServiceMayBeLinearlyReferencedV165 => Migration.Expand(
        new SchemaVersion(165),
        "A hosted feature service may have a linear referencing system, for LRServer (ADR-378).",

        """
        create table if not exists lrs (
            service_id uuid        not null primary key references service (id) on delete cascade,
            tenant_id  uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            definition jsonb       not null,
            changed_at timestamptz not null default now(),
            removed_at timestamptz
        )
        """,

        "alter table lrs enable row level security",

        "alter table lrs force row level security",

        "drop policy if exists tenant_floor on lrs",

        """
        create policy tenant_floor on lrs
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists lrs_lock (
            id          bigint      generated always as identity primary key,
            service_id  uuid        not null references lrs (service_id) on delete cascade,
            tenant_id   uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            network_id  integer     not null,
            route       text        not null,
            event_layer integer     not null default -1,
            user_name   text        not null,
            version_id  uuid        not null,
            taken_at    timestamptz not null default now(),
            edited      boolean     not null default false,
            unique (service_id, network_id, route, event_layer)
        )
        """,

        "alter table lrs_lock enable row level security",

        "alter table lrs_lock force row level security",

        "drop policy if exists tenant_floor on lrs_lock",

        """
        create policy tenant_floor on lrs_lock
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists lrs_habit (
            service_id    uuid not null references lrs (service_id) on delete cascade,
            tenant_id     uuid not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            user_name     text not null,
            calibration   text not null default 'include' check (calibration in ('include', 'exclude')),
            carto_realign text not null default 'proportionalsnap' check (carto_realign in ('proportionalsnap', 'delete', 'ignore')),
            primary key (service_id, user_name)
        )
        """,

        "alter table lrs_habit enable row level security",

        "alter table lrs_habit force row level security",

        "drop policy if exists tenant_floor on lrs_habit",

        """
        create policy tenant_floor on lrs_habit
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A service item's summary is a text of its own — ADR-376 §5.13. It was its description, and the ArcGIS API for Python writes two
    /// different ones on every result it keeps.
    /// </summary>
    /// <remarks><b>Expand</b>: null is what every item had, the description shown as the summary.</remarks>
    private static Migration AServiceHasASummaryOfItsOwnV164 => Migration.Expand(
        new SchemaVersion(164),
        "A service item may have a summary beside its description (ADR-376).",

        "alter table item add column if not exists summary text");

    /// <summary>
    /// Deployments collaborate — ADR-372: a collaboration, who takes part, its workspaces and the group each side links, the
    /// invitations, what was sent and received, each synchronisation, and the keys of services shown without signing in.
    /// </summary>
    /// <remarks>
    /// <b>One set of tables for both sides</b>: a host and a guest hold the same rows about the same collaboration, and
    /// <c>hosting</c> says which this deployment is. A participant's secret is sealed (ADR-020) and never the shared key's
    /// parts in the open. <b>Expand</b>: a node older than this has no collaboration to serve.
    /// </remarks>
    private static Migration DeploymentsCollaborateV162 => Migration.Expand(
        new SchemaVersion(162),
        "Deployments may collaborate, sending and receiving a group's items (ADR-372).",

        """
        create table if not exists collaboration (
            id          uuid not null primary key,
            tenant_id  uuid not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            name        text not null,
            description text not null default '',
            hosting     boolean not null,
            state       text not null check (state in ('active', 'pending', 'ended')),
            host_portal text not null,
            host_url    text not null,
            host_name   text not null default '',
            config      jsonb not null default '{}'::jsonb,
            created_by  text not null,
            created_at  timestamptz not null default now(),
            changed_at  timestamptz not null default now()
        )
        """,

        "alter table collaboration enable row level security",

        "alter table collaboration force row level security",

        "drop policy if exists tenant_floor on collaboration",

        """
        create policy tenant_floor on collaboration
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists collaboration_participant (
            collaboration_id uuid not null references collaboration (id) on delete cascade,
            portal     text not null,
            tenant_id  uuid not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            hosting    boolean not null,
            status     text not null,
            url        text not null,
            name       text not null default '',
            config     jsonb not null default '{}'::jsonb,
            secret     bytea,
            key_version integer,
            seen_at    timestamptz,
            created_at timestamptz not null default now(),
            changed_at timestamptz not null default now(),
            primary key (collaboration_id, portal)
        )
        """,

        "alter table collaboration_participant enable row level security",

        "alter table collaboration_participant force row level security",

        "drop policy if exists tenant_floor on collaboration_participant",

        """
        create policy tenant_floor on collaboration_participant
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists collaboration_workspace (
            id         uuid not null primary key,
            collaboration_id uuid not null references collaboration (id) on delete cascade,
            tenant_id  uuid not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            name       text not null,
            description text not null default '',
            config     jsonb not null default '{}'::jsonb,
            asked_at   timestamptz,
            created_at timestamptz not null default now(),
            changed_at timestamptz not null default now()
        )
        """,

        "alter table collaboration_workspace enable row level security",

        "alter table collaboration_workspace force row level security",

        "drop policy if exists tenant_floor on collaboration_workspace",

        """
        create policy tenant_floor on collaboration_workspace
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists collaboration_link (
            workspace_id uuid not null references collaboration_workspace (id) on delete cascade,
            portal     text not null,
            tenant_id  uuid not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            access     text not null check (access in ('send', 'receive', 'sendAndReceive')),
            group_id   uuid references sharing_group (id) on delete set null,
            linked     boolean not null default false,
            config     jsonb not null default '{}'::jsonb,
            acts_as    text,
            origin     text,
            ran_at     timestamptz,
            primary key (workspace_id, portal)
        )
        """,

        "alter table collaboration_link enable row level security",

        "alter table collaboration_link force row level security",

        "drop policy if exists tenant_floor on collaboration_link",

        """
        create policy tenant_floor on collaboration_link
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create unique index if not exists collaboration_link_group on collaboration_link (group_id) where group_id is not null",

        """
        create table if not exists collaboration_invitation (
            id         uuid not null primary key,
            collaboration_id uuid not null references collaboration (id) on delete cascade,
            tenant_id  uuid not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            guest_url  text not null,
            guest_portal text,
            status     text not null,
            body       jsonb not null,
            secret     bytea not null,
            key_version integer not null,
            created_at timestamptz not null default now(),
            changed_at timestamptz not null default now(),
            expires_at timestamptz not null
        )
        """,

        "alter table collaboration_invitation enable row level security",

        "alter table collaboration_invitation force row level security",

        "drop policy if exists tenant_floor on collaboration_invitation",

        """
        create policy tenant_floor on collaboration_invitation
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists collaboration_item (
            workspace_id uuid not null references collaboration_workspace (id) on delete cascade,
            peer       text not null,
            local_item uuid not null,
            tenant_id  uuid not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            peer_item  text not null default '',
            received   boolean not null,
            form       text not null check (form in ('item', 'copy', 'reference')),
            two_way    boolean not null default false,
            title      text not null default '',
            kind       text not null default '',
            source_portal text not null default '',
            source_name text not null default '',
            state      jsonb not null default '{}'::jsonb,
            synced_at  timestamptz not null default now(),
            primary key (workspace_id, peer, local_item)
        )
        """,

        "alter table collaboration_item enable row level security",

        "alter table collaboration_item force row level security",

        "drop policy if exists tenant_floor on collaboration_item",

        """
        create policy tenant_floor on collaboration_item
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists collaboration_item_local on collaboration_item (local_item)",

        """
        create table if not exists collaboration_sync (
            id         uuid not null primary key,
            workspace_id uuid not null references collaboration_workspace (id) on delete cascade,
            tenant_id  uuid not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            peer       text not null,
            kind       text not null,
            status     text not null,
            started_at timestamptz not null default now(),
            ended_at   timestamptz,
            detail     jsonb not null default '{}'::jsonb
        )
        """,

        "alter table collaboration_sync enable row level security",

        "alter table collaboration_sync force row level security",

        "drop policy if exists tenant_floor on collaboration_sync",

        """
        create policy tenant_floor on collaboration_sync
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "create index if not exists collaboration_sync_recent on collaboration_sync (workspace_id, started_at desc)",

        """
        create table if not exists collaboration_reference (
            key_hash   bytea not null primary key,
            workspace_id uuid not null references collaboration_workspace (id) on delete cascade,
            tenant_id  uuid not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            peer       text not null,
            service    text not null,
            created_at timestamptz not null default now()
        )
        """,

        "alter table collaboration_reference enable row level security",

        "alter table collaboration_reference force row level security",

        "drop policy if exists tenant_floor on collaboration_reference",

        """
        create policy tenant_floor on collaboration_reference
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A hosted feature service may be a parcel fabric — ADR-371: which of its layers is what, and what the features of each
    /// version were when its topology was last validated.
    /// </summary>
    /// <remarks>
    /// Kept as a network's is (V160): one compressed body a version, the default under the service's own id, all of it gone with
    /// the service. <b>Expand</b>: a node older than this serves the layers, and has no fabric of them.
    /// </remarks>
    private static Migration AServiceMayBeAParcelFabricV161 => Migration.Expand(
        new SchemaVersion(161),
        "A hosted feature service may be a parcel fabric, for ParcelFabricServer and ValidationServer (ADR-371).",

        """
        create table if not exists parcel_fabric (
            service_id uuid        not null primary key references service (id) on delete cascade,
            tenant_id  uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            definition jsonb       not null,
            changed_at timestamptz not null default now()
        )
        """,

        "alter table parcel_fabric enable row level security",

        "alter table parcel_fabric force row level security",

        "drop policy if exists tenant_floor on parcel_fabric",

        """
        create policy tenant_floor on parcel_fabric
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists parcel_topology (
            service_id   uuid        not null references parcel_fabric (service_id) on delete cascade,
            version_id   uuid        not null,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            body         bytea       not null,
            validated_at timestamptz not null default now(),
            stamp        uuid        not null,
            primary key (service_id, version_id)
        )
        """,

        "alter table parcel_topology enable row level security",

        "alter table parcel_topology force row level security",

        "drop policy if exists tenant_floor on parcel_topology",

        """
        create policy tenant_floor on parcel_topology
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A hosted feature service may be a utility or a trace network — ADR-370: its description, what each version was when
    /// it was last validated, what was done to it, and the traces kept by name.
    /// </summary>
    /// <remarks>
    /// <b>The topology is one compressed body a version</b>, not rows: it is read whole, held in memory and written whole, and
    /// the features themselves stay where they are. The version is not referred to, because the default has no row; it is written
    /// as the service's own id, as its lock is. All of it goes with the service. <b>Expand</b>: a node older than this serves the
    /// layers, and has no network of them.
    /// </remarks>
    private static Migration AServiceMayBeANetworkV160 => Migration.Expand(
        new SchemaVersion(160),
        "A hosted feature service may be a utility or a trace network, for UtilityNetworkServer and TraceNetworkServer (ADR-370).",

        """
        create table if not exists utility_network (
            service_id uuid        not null primary key references service (id) on delete cascade,
            tenant_id  uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            definition jsonb       not null,
            changed_at timestamptz not null default now()
        )
        """,

        "alter table utility_network enable row level security",

        "alter table utility_network force row level security",

        "drop policy if exists tenant_floor on utility_network",

        """
        create policy tenant_floor on utility_network
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists utility_topology (
            service_id uuid        not null references utility_network (service_id) on delete cascade,
            version_id uuid        not null,
            tenant_id  uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            body       bytea       not null,
            built_at   timestamptz not null default now(),
            stamp      uuid        not null,
            errors     jsonb       null,
            primary key (service_id, version_id)
        )
        """,

        "alter table utility_topology enable row level security",

        "alter table utility_topology force row level security",

        "drop policy if exists tenant_floor on utility_topology",

        """
        create policy tenant_floor on utility_topology
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists utility_moment (
            service_id   uuid        not null references utility_network (service_id) on delete cascade,
            version_id   uuid        not null,
            moment       text        not null,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            at           timestamptz not null default now(),
            milliseconds bigint      not null default 0,
            primary key (service_id, version_id, moment)
        )
        """,

        "alter table utility_moment enable row level security",

        "alter table utility_moment force row level security",

        "drop policy if exists tenant_floor on utility_moment",

        """
        create policy tenant_floor on utility_moment
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists trace_configuration (
            id              uuid        not null primary key,
            service_id      uuid        not null references utility_network (service_id) on delete cascade,
            tenant_id       uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            name            text        not null,
            description     text        not null default '',
            trace_type      text        not null,
            configuration   jsonb       not null,
            result_types    jsonb       null,
            starting_points text        not null default 'many',
            tags            text[]      not null default '{}',
            creator         text        not null default '',
            created_at      timestamptz not null default now(),
            constraint trace_configuration_name_shape check (length(name) between 1 and 128),
            constraint trace_configuration_starts_known check (starting_points in ('none', 'one', 'many'))
        )
        """,

        "create unique index if not exists trace_configuration_name on trace_configuration (service_id, lower(name))",

        "alter table trace_configuration enable row level security",

        "alter table trace_configuration force row level security",

        "drop policy if exists tenant_floor on trace_configuration",

        """
        create policy tenant_floor on trace_configuration
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A hosted feature service may keep branch versions: when it began, each version, and who holds which — ADR-369.
    /// </summary>
    /// <remarks>
    /// <b>What a version changed is not here</b>: it is kept beside each table in the datastore, as the history is. These rows
    /// go with the service, into the recycle bin and back. A lock names its version without referring to it, because the
    /// default version has a lock and no row; it is written as the service's own id. <b>Expand</b>: a node older than this
    /// serves the default version, which is the table, and offers no other.
    /// </remarks>
    private static Migration AServiceMayKeepBranchVersionsV159 => Migration.Expand(
        new SchemaVersion(159),
        "A hosted feature service may keep branch versions, for VersionManagementServer (ADR-369).",

        "alter table service add column if not exists branch_versioned_at timestamptz null",

        """
        create table if not exists branch_version (
            id                 uuid        not null primary key,
            number             bigint      generated always as identity,
            tenant_id          uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            service_id         uuid        not null references service (id) on delete cascade,
            owner_principal_id uuid        not null references principal (id) on delete cascade,
            name               text        not null,
            description        text        not null default '',
            access             text        not null default 'private',
            created_at         timestamptz not null default now(),
            modified_at        timestamptz not null default now(),
            common_at          timestamptz not null,
            previous_at        timestamptz null,
            reconciled_at      timestamptz null,
            evaluated_at       timestamptz null,
            constraint branch_version_access_known check (access in ('private', 'public', 'protected', 'hidden')),
            constraint branch_version_name_shape check (length(name) between 1 and 62 and name !~ '[.;''"]')
        )
        """,

        "create unique index if not exists branch_version_name on branch_version (service_id, owner_principal_id, lower(name))",

        "alter table branch_version enable row level security",

        "alter table branch_version force row level security",

        "drop policy if exists tenant_floor on branch_version",

        """
        create policy tenant_floor on branch_version
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists branch_version_lock (
            session_id   uuid        not null,
            service_id   uuid        not null references service (id) on delete cascade,
            version_id   uuid        not null,
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            principal_id uuid        not null references principal (id) on delete cascade,
            kind         text        not null,
            locked_at    timestamptz not null default now(),
            seconds      integer     not null,
            can_post     boolean     not null default false,
            primary key (version_id, principal_id),
            constraint branch_version_lock_kind_known check (kind in ('read', 'write'))
        )
        """,

        "create index if not exists branch_version_lock_service on branch_version_lock (service_id)",

        // One writer at a time, whatever two requests arriving together find.
        "create unique index if not exists branch_version_one_writer on branch_version_lock (version_id) where kind = 'write'",

        "alter table branch_version_lock enable row level security",

        "alter table branch_version_lock force row level security",

        "drop policy if exists tenant_floor on branch_version_lock",

        """
        create policy tenant_floor on branch_version_lock
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A view may put another layer's fields beside its source's — ADR-368, ArcGIS's hosted join view.
    /// </summary>
    /// <remarks>
    /// <b>The joined service is a column, as the source is</b>, and restricts its deletion for the same reason: the
    /// view's rows are read from it. How the rows meet is the layer's, kept as it was asked for. <b>Expand</b>: a node
    /// older than this serves the view, which is a relation like any other, and does not read either column.
    /// </remarks>
    private static Migration AViewMayJoinAnotherLayerV158 => Migration.Expand(
        new SchemaVersion(158),
        "A view may join another hosted layer: the joined service, and how the rows meet (ADR-368).",

        "alter table service add column if not exists joins_service uuid null references service(id) on delete restrict",

        "create index if not exists service_joins_service on service (joins_service) where joins_service is not null",

        "alter table layer add column if not exists join_definition jsonb null");

    /// <summary>
    /// A registered database may name the address its publishers reach it at, beside the one this server uses — ADR-299,
    /// ArcGIS's <i>publisher database connection</i>.
    /// </summary>
    /// <remarks>
    /// <b>Why a second address, measured rather than supposed.</b> ArcGIS Pro shares a layer by reference only when the
    /// database its layer was added through is one the server lists as registered, compared by the connection Pro itself
    /// holds (ADR-299 §3). A desktop reaches a database as <c>db.example.org,5432</c> while the server, in a container
    /// beside it, reaches the same one as <c>datastore:5432</c>; the database is one, the addresses are two, and without
    /// the publisher's the two never match. Text — <c>host</c> or <c>host,port</c>, as ArcGIS writes
    /// DB_CONNECTION_PROPERTIES — and no credential, so it is not sealed. <b>Expand</b>: a node older than this never reads the column.
    /// </remarks>
    private static Migration ARegisteredDatabaseKnowsThePublishersAddressV137 => Migration.Expand(
        new SchemaVersion(137),
        "A registered database may name the address its publishers reach it at (ADR-299).",

        "alter table data_source add column if not exists publisher_address text");


    /// <summary>
    /// A preplanned map area is an item, and so is each package taken from it — ADR-288 §11a: the area, its packages, and
    /// the two relationship types ArcGIS names them by.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The item refers to the area, as a web map's item refers to its map</b> (<c>item.web_map_id</c>, migration 87):
    /// <c>item.map_area_id</c> and <c>item.map_area_package_id</c> cascade, so deleting a map takes its areas, their
    /// packages and their items with it, and the recycle bin, which follows foreign keys outward from the map, finds every
    /// one. The item's id is the area's or the package's own.
    /// </para>
    /// <para>
    /// <b>A package's replica is named, not referenced</b>, as a comment's author is (migration 131): unregistering a
    /// replica, or turning a service's sync off, must not delete the package item a device holds; the code that unregisters
    /// the replica of a package removes the file. <b>The file is on disk</b>, its path relative to the server directories,
    /// with its SHA-256 and size. <b>Floored</b>, as every organisation table is (ADR-204). <b>Expand</b>: two item kinds
    /// nothing older writes, two relationship types nothing older asks for, and tables nothing older reads.
    /// </para>
    /// </remarks>
    private static Migration AMapAreaIsAnItemV139 => Migration.Expand(
        new SchemaVersion(139),
        "A preplanned map area and its packages are items, related to their map by Map2Area and Area2Package (ADR-288 §11a).",

        "alter table item drop constraint item_kind_known",

        "alter table item add constraint item_kind_known check (kind in ('service', 'web map', 'document', 'toolbox', 'map area', 'map area package'))",

        "alter table item_relationship drop constraint if exists item_relationship_type_known",

        "alter table item_relationship add constraint item_relationship_type_known check (relationship_type in ('Service2Data', 'Service2Service', 'Map2Area', 'Area2Package'))",

        """
        create table if not exists map_area (
            id                   uuid             not null primary key,
            map_id               text             not null references web_map (id) on delete cascade,
            title                text             not null,
            x_min                double precision not null,
            y_min                double precision not null,
            x_max                double precision not null,
            y_max                double precision not null,
            wkid                 integer          not null,
            status               text             not null,
            created_at           timestamptz      not null default now(),
            refreshed_at         timestamptz      not null default now(),
            creator_principal_id uuid             not null,
            creator_name         text             not null,
            tenant_id            uuid             not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            constraint map_area_title_present check (length(btrim(title)) > 0),
            constraint map_area_extent_ordered check (x_min <= x_max and y_min <= y_max)
        )
        """,

        "create index if not exists map_area_by_map on map_area (map_id, created_at)",

        "create index if not exists map_area_tenant on map_area (tenant_id)",

        """
        create table if not exists map_area_package (
            id           uuid        not null primary key,
            area_id      uuid        not null references map_area (id) on delete cascade,
            service_id   uuid        not null references service (id) on delete cascade,
            replica_id   uuid        not null,
            file_name    text        not null,
            file_path    text        not null,
            sha256       text        not null,
            size         bigint      not null,
            properties   jsonb       not null,
            created_at   timestamptz not null default now(),
            refreshed_at timestamptz not null default now(),
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            constraint map_area_package_one_per_service unique (area_id, service_id)
        )
        """,

        "create index if not exists map_area_package_tenant on map_area_package (tenant_id)",

        "alter table item add column if not exists map_area_id uuid null unique references map_area (id) on delete cascade",

        "alter table item add column if not exists map_area_package_id uuid null unique references map_area_package (id) on delete cascade",

        "alter table item add constraint item_is_its_map_area check (map_area_id is null or map_area_id = id)",

        "alter table item add constraint item_is_its_map_area_package check (map_area_package_id is null or map_area_package_id = id)",

        """
        alter table item add constraint item_kind_matches_map_area check (
            (kind = 'map area') = (map_area_id is not null) and (kind = 'map area package') = (map_area_package_id is not null))
        """,

        "alter table map_area enable row level security",

        "alter table map_area force row level security",

        "drop policy if exists tenant_floor on map_area",

        """
        create policy tenant_floor on map_area
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "alter table map_area_package enable row level security",

        "alter table map_area_package force row level security",

        "drop policy if exists tenant_floor on map_area_package",

        """
        create policy tenant_floor on map_area_package
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A map area's package may be a vector tile package of the map's basemap, not only a replica of a feature service -
    /// ADR-288 section 11a (the owner's change of 2026-11-12: an area also packages its basemap).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A sibling kind in the same table, not a second table.</b> A package of either kind is a file on disk with a hash
    /// and a size, one per (area, service), related to its area by <c>Area2Package</c> and found through the same item; what
    /// differs is that a feature service's package stands for a registered replica and a basemap's stands for none. So
    /// <c>replica_id</c> loses its <c>not null</c> and a <c>format</c> says which kind a row is (<c>sqlite</c> or
    /// <c>vtpk</c>), with a check that a row has a replica exactly when it is a geodatabase.
    /// </para>
    /// <para>
    /// <b>Expand</b>: a column with a default, a constraint every existing row satisfies, and a column that was required
    /// and now is not. Nothing older writes a row this makes invalid.
    /// </para>
    /// </remarks>
    private static Migration AMapAreaMayHoldABasemapPackageV140 => Migration.Expand(
        new SchemaVersion(140),
        "A map area's package may be a vector tile package of its basemap, which has no replica (ADR-288 section 11a).",

        "alter table map_area_package alter column replica_id drop not null",

        "alter table map_area_package add column if not exists format text not null default 'sqlite'",

        "alter table map_area_package drop constraint if exists map_area_package_format_known",

        "alter table map_area_package add constraint map_area_package_format_known check (format in ('sqlite', 'vtpk'))",

        "alter table map_area_package drop constraint if exists map_area_package_replica_iff_sqlite",

        "alter table map_area_package add constraint map_area_package_replica_iff_sqlite check ((format = 'sqlite') = (replica_id is not null))");

    /// <summary>
    /// A map area holds one package per service <i>and kind</i> — ADR-288 section 11a.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Measured, not supposed.</b> A hosted service here can carry a FeatureServer and a VectorTileServer under one
    /// name, and a map can use one face for its data and the other for its basemap. On dev on 2026-11-12 such a map's area
    /// failed with <c>map_area_package_one_per_service</c>: the geodatabase and the tile package were two packages of
    /// one service. Migration 139's rule, one per (area, service), was written before an area packaged basemaps; the
    /// rule is now one per (area, service, format).
    /// </para>
    /// <para>
    /// <b>Expand</b>: a uniqueness that every row satisfying the old one also satisfies. Nothing older writes a row it
    /// rejects.
    /// </para>
    /// </remarks>
    private static Migration AMapAreaHoldsOnePackagePerServiceAndKindV141 => Migration.Expand(
        new SchemaVersion(141),
        "A map area holds one package per service and kind, so one service may give a geodatabase and a tile package (ADR-288 section 11a).",

        "alter table map_area_package drop constraint if exists map_area_package_one_per_service",

        "alter table map_area_package add constraint map_area_package_one_per_service unique (area_id, service_id, format)");

    /// <summary>
    /// A map area keeps the schedule it is refreshed on and the scales its tiles cover - ADR-288 section 11a, D-405, D-408.
    /// </summary>
    /// <remarks>
    /// <b>Expand</b>: six nullable or defaulted columns. They are ArcGIS's own properties of a Map Area item, as read on an
    /// Enterprise 12.1 portal (research note section 5a.1): <c>packageRefreshSchedule</c> (a Quartz cron or null),
    /// <c>mapAreaRefreshParams</c>, <c>mapAreasScheduledUpdatesEnabled</c> and <c>mapAreaTileScale</c>. <c>origin</c> is ours: the
    /// address the area was last reached at, which a refresh with no request writes its documents from.
    /// </remarks>
    private static Migration AMapAreaKeepsItsRefreshScheduleAndTileScaleV143 => Migration.Expand(
        new SchemaVersion(143),
        "A map area keeps its package refresh schedule, refresh parameters, tile scale and the address it was reached at (ADR-288 section 11a, D-405).",

        "alter table map_area add column if not exists package_refresh_schedule text null",

        "alter table map_area add column if not exists refresh_params jsonb null",

        "alter table map_area add column if not exists scheduled_updates boolean not null default false",

        "alter table map_area add column if not exists tile_scale_min double precision null",

        "alter table map_area add column if not exists tile_scale_max double precision null",

        "alter table map_area add column if not exists origin text null",

        "alter table map_area drop constraint if exists map_area_tile_scale_ordered",

        "alter table map_area add constraint map_area_tile_scale_ordered check (tile_scale_min is null or tile_scale_max is null or tile_scale_min >= tile_scale_max)");

    /// <summary>
    /// A map area's package says whether its file is written - ADR-288 section 11a, D-427: a basemap's tile package is written by
    /// an export job, so its row exists before its file does.
    /// </summary>
    /// <remarks>
    /// <b>Expand</b>: three nullable or defaulted columns; every row an older build wrote is <c>complete</c> with its file.
    /// A row whose job is running has <c>file_path</c> empty (a new package) or the previous file's name (a refresh, which
    /// keeps serving the old file until the new one is written). <c>export_job_id</c> is named, not referenced, as a
    /// replica is: a job's row is swept on its own schedule.
    /// </remarks>
    private static Migration APackageSaysWhetherItsFileIsWrittenV142 => Migration.Expand(
        new SchemaVersion(142),
        "A map area package has a status, the export job writing its file, and the reason the last write failed (ADR-288 section 11a, D-427).",

        "alter table map_area_package add column if not exists status text not null default 'complete'",

        "alter table map_area_package add column if not exists export_job_id uuid null",

        "alter table map_area_package add column if not exists error text null",

        "alter table map_area_package drop constraint if exists map_area_package_status_known",

        "alter table map_area_package add constraint map_area_package_status_known check (status in ('complete', 'processing', 'failed'))",

        "create unique index if not exists map_area_package_by_job on map_area_package (export_job_id) where export_job_id is not null");

    /// <summary>
    /// A hosted feature service may be taken offline and synchronised — ADR-288: whether its sync is on, and the
    /// replicas <c>createReplica</c> registers against it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>138, not 136</b>: two branches (<c>survey-forms</c>, <c>pro-reference-registered</c>) each took 136 for a
    /// different migration while this was written, and dev.graticula.com runs both with the second renumbered to 137,
    /// so this took the next number after them rather than a third 136 or a second 137 — a version-level stamp
    /// would have read a database at 137 as having run it. The set only asks that versions ascend.
    /// </para>
    /// <para>
    /// <b>A replica's layers and their server generations are one <c>jsonb</c> array</b>, read and advanced together.
    /// <b>Its owner is named, not referenced</b>, as a comment's author is (migration 131): a replica outlives nothing, but
    /// a key to <c>principal</c> would make removing a member fail on the devices they left behind. <b>Floored</b>, as every
    /// organisation table is (ADR-204). <b>Expand</b>: a column with a default and a table nothing older reads.
    /// </para>
    /// </remarks>
    private static Migration AServiceMayBeTakenOfflineV138 => Migration.Expand(
        new SchemaVersion(138),
        "A hosted feature service may be taken offline: its sync switch and its replicas (ADR-288).",

        "alter table service add column if not exists sync_enabled boolean not null default false",

        """
        create table if not exists replica (
            id                         uuid        not null primary key,
            name                       text        not null,
            service_id                 uuid        not null references service (id) on delete cascade,
            owner_principal_id         uuid        not null,
            owner_name                 text        not null,
            sync_model                 text        not null,
            layers                     jsonb       not null,
            return_attachments         boolean     not null,
            attachments_sync_direction text        not null,
            geometry                   jsonb       null,
            wkid                       integer     null,
            created_at                 timestamptz not null default now(),
            last_synced_at             timestamptz not null default now(),
            tenant_id                  uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            constraint replica_sync_model_known check (sync_model in ('perLayer')),
            constraint replica_name_is_a_word check (name ~ '^[A-Za-z0-9_]+$'),
            constraint replica_direction_known check (attachments_sync_direction in ('none', 'upload', 'bidirectional'))
        )
        """,

        "create index if not exists replica_by_service on replica (service_id, created_at)",

        "create index if not exists replica_tenant on replica (tenant_id)",

        "alter table replica enable row level security",

        "alter table replica force row level security",

        "drop policy if exists tenant_floor on replica",

        """
        create policy tenant_floor on replica
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A fifth user type, <c>fieldworker</c> — ArcGIS's Mobile Worker, beside the <c>editor</c> that is ArcGIS's
    /// Contributor and with the same ceiling — ADR-284, by owner decision.
    /// </summary>
    /// <remarks>
    /// <b>One row, and nobody moved.</b> <b>Expand</b>: a node older than this reads a member typed <c>fieldworker</c>
    /// as a type it does not know, and an unknown type permits nothing (ADR-018 §3a), so the failure is a member with too
    /// little, never too much.
    /// </remarks>
    /// <summary>
    /// A feature export keeps the filters it was asked for, by layer id — ADR-107 §8, owner decision 2026-11-09.
    /// </summary>
    /// <remarks>
    /// <b>The where clauses as they were written</b>, parsed again when the job runs, so a column dropped in between
    /// fails the job with its reason rather than exporting rows the filter was meant to leave out. Null for an export of
    /// every row, which every export before this one was. <b>Expand</b>: a node older than this never reads the column;
    /// if such a node picks up a filtered job it exports every row, which is why the dev and showcase nodes are
    /// upgraded together.
    /// </remarks>
    private static Migration AFeatureExportKeepsItsFiltersV144 => Migration.Expand(
        new SchemaVersion(144),
        "A feature export keeps the filters it was asked for (ADR-107 section 8).",

        "alter table feature_export add column if not exists wheres jsonb");

    /// <summary>
    /// A hosted feature service may track its changes, so <c>extractChanges</c> answers on it — ADR-311, owner decision
    /// 2026-11-22.
    /// </summary>
    /// <remarks>
    /// <b>One switch on the service</b>, beside <c>sync_enabled</c> and for the same reason: the owner's intent has to be kept
    /// when the service has no layer yet (the portal's <c>createService</c> asks for it before <c>addToDefinition</c> adds
    /// any), and it is honoured only while every layer keeps ADR-078's history. <b>Expand</b>: a node older than this never
    /// reads the column and serves no <c>extractChanges</c>, which is what it did before.
    /// </remarks>
    private static Migration AServiceMayTrackItsChangesV145 => Migration.Expand(
        new SchemaVersion(145),
        "A hosted feature service may track its changes, for extractChanges (ADR-311).",

        "alter table service add column if not exists change_tracking boolean not null default false");

    /// <summary>
    /// A hosted layer keeps its field groups and contingent values — ADR-312 §5.2.
    /// </summary>
    /// <remarks>
    /// <b>One nullable document per layer</b>, in grapy's model (ADR-235): null for a layer without them, which is every
    /// layer before this. <b>Expand</b>: a node older than this never reads the column and serves the layer without
    /// <c>hasContingentValuesDefinition</c>, which is what it served before.
    /// </remarks>
    private static Migration AHostedLayerKeepsItsContingentValuesV146 => Migration.Expand(
        new SchemaVersion(146),
        "A hosted layer keeps its field groups and contingent values (ADR-312).",

        "alter table layer add column if not exists contingent_values jsonb");

    /// <summary>
    /// A member signs in with a client certificate (ADR-315) or with Windows (ADR-316): two more kinds of sign-in provider.
    /// </summary>
    /// <remarks>
    /// <b>Only the kind check widens</b>: a PKI provider names the certificate field in <c>username_claim</c> and a Windows
    /// one needs nothing a row does not already hold. <b>Expand</b>: a node older than this lists such a provider and offers
    /// it nowhere, because every place that offers a provider asks for the kinds it knows.
    /// </remarks>
    private static Migration AMemberSignsInWithACertificateOrWindowsV147 => Migration.Expand(
        new SchemaVersion(147),
        "A member signs in with a client certificate or with Windows (ADR-315, ADR-316).",

        "alter table identity_provider drop constraint if exists identity_provider_kind_known",
        "alter table identity_provider add constraint identity_provider_kind_known check (kind in ('oidc', 'ldap', 'saml', 'pki', 'iwa'))");

    /// <summary>
    /// The platform store remembers each time a standby was promoted in place of its primary — ADR-319 §5.4.
    /// </summary>
    /// <remarks>
    /// <b>148</b>: given 149 beside two others taken the same day, and renumbered when they were merged, since only 147 was
    /// taken; it depends on neither. <b>Expand</b>: a new table no older node reads. Written by the
    /// node that promoted, on the new primary, so the row replicates to the standby the old primary becomes.
    /// </remarks>
    private static Migration TheStoreRemembersItsFailoversV148 => Migration.Expand(
        new SchemaVersion(148),
        "The platform store remembers its failovers (ADR-319).",

        """
        create table if not exists store_failover (
            id bigserial primary key,
            at timestamptz not null default now(),
            from_host text not null,
            to_host text not null,
            timeline integer not null,
            decided_by text not null,
            how text not null check (how in ('automatic', 'manual')),
            unreachable_ms integer
        )
        """);

    /// <summary>
    /// A member's jobs go with them — D-579, 2026-12-10: <c>job.owner_principal_id</c> cascades.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Why.</b> Migration 28 wrote the reference with no rule, which was harmless while only administrators started
    /// jobs. A member who ran a Spatial Analysis task or a toolbox tool (ADR-222, ADR-223) then could not be deleted: the
    /// delete answered 409 on <c>job_owner_principal_id_fkey</c>. ADR-106 had already repaired the same fault for exports
    /// alone, in the delete path; the foreign key repairs it for every kind and for every path that deletes a principal
    /// (an API key's service principal included).
    /// </para>
    /// <para>
    /// <b>What ArcGIS does, as far as its public pages say.</b> <i>Delete User</i> asks only that the member's items and
    /// groups be transferred or deleted first (the caller here already does that); it says nothing of jobs, and a
    /// geoprocessing job's record is the server's, removed by its own cleanup rather than kept for the account. So the job
    /// rows — status, messages, and the parameters and results their kind tables hold, which cascade from <c>job</c> —
    /// go with the member. <b>INFERRED.</b> The layers a job made are items, and are transferred or deleted with the
    /// member's other content. A running job loses its row and stops at its next renewal.
    /// </para>
    /// <para><b>Expand</b>: a node older than this deletes members as before and the cascade only lets it succeed.</para>
    /// </remarks>
    private static Migration AMembersJobsGoWithThemV150 => Migration.Expand(
        new SchemaVersion(150),
        "A member's jobs are deleted with the member, so one who ran a job can be removed (D-579).",

        // Every foreign key from job to principal, by catalogue rather than by the name PostgreSQL gave the first one,
        // so a store whose constraint was named otherwise does not end with two, one of them still restricting.
        """
        do $$
        declare c record;
        begin
            for c in select con.conname
                       from pg_constraint con
                      where con.conrelid = 'job'::regclass
                        and con.confrelid = 'principal'::regclass
                        and con.contype = 'f'
            loop
                execute format('alter table job drop constraint %I', c.conname);
            end loop;
        end $$
        """,

        """
        alter table job add constraint job_owner_principal_id_fkey
            foreign key (owner_principal_id) references principal (id) on delete cascade
        """);

    /// <summary>
    /// A network analysis service is a document item, its name, line layer and field mapping beside it — ADR-322 §5.3.
    /// </summary>
    /// <remarks>
    /// <b>149</b>, the slot this branch was given; renumbered at merge if another took it. <b>Expand</b>: a table nothing
    /// older reads. <b>The item is a document</b> of the kind <c>networkservice</c> (D-511, closed 2026-12-08), so Content,
    /// portal search, <c>content/items/{id}</c>, sharing and the recycle bin treat it as every other item; this table is
    /// the index the NAServer finds it by name through, and holds the name unique. <b>The layer is referenced and
    /// cascades</b>, so deleting the layer deletes its network service; the trigger then deletes the item the row belonged
    /// to, which would otherwise be a document whose service is gone. Behind the tenant floor from its first day.
    /// </remarks>
    private static Migration ANetworkServiceIsAnItemV149 => Migration.Expand(
        new SchemaVersion(149),
        "A network analysis service is a document item over a line layer (ADR-322).",

        """
        create table if not exists network_service (
            item_id    uuid        not null primary key references item (id) on delete cascade,
            tenant_id  uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            name       text        not null,
            layer_id   uuid        not null references layer (id) on delete cascade,
            mapping    jsonb       not null,
            created_at timestamptz not null default now(),
            constraint network_service_name_shape check (name ~ '^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$')
        )
        """,

        "create unique index if not exists network_service_name on network_service (tenant_id, lower(name))",

        "create index if not exists network_service_layer on network_service (layer_id)",

        """
        create or replace function network_service_takes_its_item() returns trigger language plpgsql as $$
        begin
            -- Only when the layer went: a row deleted with its item (or set aside with it in the recycle bin) leaves the
            -- item to whoever is deleting it.
            if not exists (select 1 from layer where id = old.layer_id) then
                delete from item where id = old.item_id;
            end if;
            return old;
        end $$
        """,

        "drop trigger if exists network_service_takes_its_item on network_service",

        "create trigger network_service_takes_its_item after delete on network_service for each row execute function network_service_takes_its_item()",

        "alter table network_service enable row level security",

        "alter table network_service force row level security",

        "drop policy if exists tenant_floor on network_service",

        """
        create policy tenant_floor on network_service
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A client that registered itself, a client that is a metadata document, and a token asked for the MCP endpoint —
    /// ADR-342 (D-635).
    /// </summary>
    /// <remarks>
    /// <b>Expand</b>: columns an older node never reads, and a relaxed id shape. <c>kind</c> says who made a client
    /// (<c>registered</c> for every row there is), <c>fetched_at</c> when a metadata client's document was last read, and
    /// <c>resource</c> on a code and a refresh token the RFC 8707 audience it was asked for. A client id that is a URL needs the
    /// shape check widened: only a <c>metadata</c> row may be an <c>https://</c> address, so no administrator's registration
    /// gains the freedom. <b>An older node</b> lists a self-registered client as an app and would sign a person in through it as an
    /// ArcGIS-scoped token that is not tied to the MCP endpoint, because it does not read <c>resource</c> or <c>audience</c> —
    /// no wider than any ArcGIS app's token (no <c>/admin</c>), but a mixed-version deployment should leave the switches that
    /// let such clients exist off until every node is upgraded (ADR-342 §6).
    /// </remarks>
    private static Migration ARemoteAiClientSignsInV152 => Migration.Expand(
        new SchemaVersion(152),
        "A client may register itself or be a metadata document; a code and a refresh token carry the audience they were asked for (ADR-342).",

        "alter table oauth_app add column if not exists kind text not null default 'registered'",

        "alter table oauth_app add column if not exists fetched_at timestamptz null",

        "alter table oauth_app drop constraint if exists oauth_app_kind_known",

        "alter table oauth_app add constraint oauth_app_kind_known check (kind in ('registered', 'dynamic', 'metadata'))",

        "alter table oauth_app drop constraint if exists oauth_app_client_id_shape",

        """
        alter table oauth_app add constraint oauth_app_client_id_shape check (
            client_id ~ '^[A-Za-z0-9._-]{1,128}$'
            or (kind = 'metadata' and length(client_id) <= 512 and client_id ~ '^https://[^[:space:]#]+$'))
        """,

        // The audience of a session — `mcp` for a token issued to a remote connector — beside its scope, which stays `arcgis`:
        // a node older than this reads a scope it does not know as every surface, but reads `arcgis` as the ArcGIS faces and
        // not /admin, so an MCP token is never wider on an older node than on this one.
        "alter table session add column if not exists audience text null",

        "alter table session drop constraint if exists session_audience_known",

        "alter table session add constraint session_audience_known check (audience is null or audience = 'mcp')",

        "alter table oauth_code add column if not exists resource text null",

        "alter table oauth_refresh add column if not exists resource text null",

        // Who made a self-registered client, so one address cannot fill the room the others share.
        "alter table oauth_app add column if not exists registered_from text null",

        "create index if not exists oauth_app_kind on oauth_app (kind) where kind <> 'registered'");

    /// <summary>
    /// A client id is unique within an organisation, not across the deployment — D-642, ADR-344 §5.4.3.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The defect.</b> <c>oauth_app.client_id</c> was the table's primary key, and <c>oauth_code</c> and
    /// <c>oauth_refresh</c> referenced it by that column alone. Since migration 100 the table is floored by organisation, so in a
    /// deployment of several the first organisation to see a client id owned its row and every other organisation had the id
    /// <i>taken but hidden</i>: claude.ai's client id is the same https address everywhere (ADR-342's metadata documents), so
    /// only the first organisation's members could ever sign in with it.
    /// </para>
    /// <para>
    /// <b>The key.</b> <c>(tenant_id, client_id)</c>: one client id may exist once per organisation (a), and the foreign keys
    /// of codes and refresh tokens become composite, <c>(app_tenant_id, client_id)</c>, with <c>on delete cascade</c>, so deleting
    /// an app still removes what was issued through it (c) — and so does purging the organisation that owns it.
    /// </para>
    /// <para>
    /// <b>Why <c>app_tenant_id</c> and not the organisation the code is written in.</b> A built-in app (ArcGIS Pro, the Python API,
    /// Field Maps) is a row of the default organisation that every organisation reads (migration 115), and its codes and
    /// refresh tokens are written in <i>whichever</i> organisation the member signs in at. A foreign key on the writing
    /// organisation would therefore fail for every built-in app outside the first organisation. The column names the organisation
    /// that owns the <i>app row</i>, which for a built-in app is the default organisation wherever the code is written.
    /// A <c>before insert</c> trigger fills it from the one app row the writer can see (its own, or a built-in), so no caller
    /// supplies it — a build before this one inserts codes as it always did, and an app the writer cannot see is refused with
    /// <c>foreign_key_violation</c> exactly as before.
    /// </para>
    /// <para>
    /// <b>A built-in id stays unique across the deployment (b).</b> A second trigger refuses an app whose id is already a
    /// built-in app's in another organisation, and a built-in app whose id another organisation already uses, with
    /// <c>unique_violation</c> — so no organisation can register <c>arcgisprodesktop</c> and shadow Pro's, and the one row every
    /// organisation reads stays the only one. A trigger rather than an exclusion constraint, which would need the
    /// <c>btree_gist</c> extension and the right to create it.
    /// </para>
    /// <para>
    /// <b>Expand.</b> Columns that are filled for every writer, a trigger an older build never notices, and a key whose old
    /// shape nothing an older build <i>reads</i> depends on: an older node still lists, finds, signs in through and deletes an app.
    /// <b>What it cannot do is register one</b>: its <c>on conflict (client_id)</c> names an index that no longer exists, so an
    /// older node's <i>Register an app</i> in Studio and a self-registration or metadata client (ADR-342) answer an error until
    /// that node is upgraded. Both are administrator-initiated or switched off by default, and the window is the length of an
    /// upgrade (D-644 is the same shape). Not a contract: a contract raises the minimum reader and closes the rollback door, and
    /// a node that must be rolled back to is still able to serve every sign-in.
    /// </para>
    /// <para>
    /// <b>Existing rows.</b> Each code and refresh token is given the organisation of the one app it named, which was unique
    /// until this migration. Every statement can run twice: the key swap runs only while the key is still the old one.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Every built-in role but the viewer holds <c>features:useAssistant</c> — ADR-348 §5: who may use the assistant is a
    /// role's, as ArcGIS's assistants are.
    /// </summary>
    /// <remarks>
    /// Built-in roles' privileges were written once, from the code of the day, so a store older than this has the privilege
    /// nowhere — the reason migration 108 wrote <c>sharing:shareToAllOrganizations</c>. The built-in roles are the
    /// deployment's (migration 106), so the rows carry no organisation. <b>A custom role is left as its administrator made
    /// it</b>: it is given the assistant by an administrator, not by an upgrade. <b>Expand</b>: an older reader does not know
    /// the name and lists nothing for it.
    /// </remarks>
    private static Migration TheBuiltInRolesUseTheAssistantV155 => Migration.Expand(
        new SchemaVersion(155),
        "Every built-in role but the viewer may use the assistant (ADR-348).",

        """
        insert into role_privilege (role_name, privilege)
        select r.name, 'features:useAssistant'
          from role r
         where r.name in ('data_editor', 'user', 'publisher', 'administrator') and r.tenant_id is null
        on conflict do nothing
        """);

    /// <summary>
    /// Graticula Forms for Android signs in as a built-in app — ADR-363 §5.3, as Field Maps does through migration 30s' row.
    /// </summary>
    /// <remarks>
    /// One row in the default organisation, which every organisation reads as it reads Pro's and Field Maps' (migration 115),
    /// whose only redirect is the app's own scheme. Since migration 153 the key is <c>(tenant_id, client_id)</c>, so the
    /// insert names the default organisation and skips itself when any organisation already holds the id — the trigger of
    /// 153 would refuse a built-in id that another organisation registered first, and a store that did so keeps its own app.
    /// <b>Expand</b>: a row an older node lists as one more built-in app.
    /// </remarks>
    private static Migration GraticulaFormsSignsInV157 => Migration.Expand(
        new SchemaVersion(157),
        "Graticula Forms for Android signs in as a built-in app (ADR-363).",

        """
        insert into oauth_app (tenant_id, client_id, title, redirect_uris, builtin)
        select '10000000-0000-0000-0000-000000000001', 'graticula-forms', 'Graticula Forms', array['graticula-forms://auth/'], true
        where not exists (select 1 from oauth_app where client_id = 'graticula-forms')
        """);

    /// <summary>
    /// The tokens the assistant uses are counted per organisation, member, month, place, provider and model, so an
    /// organisation can set a monthly budget and read what was used (ADR-348 §6).
    /// </summary>
    /// <remarks>
    /// <b>Counts, not a log</b>: one row per key, added to by an upsert, so the table grows with members times places times
    /// models times months and not with calls. The member is the user name as the turn saw it; the row is not a foreign key,
    /// so deleting a member leaves the organisation's total whole. Behind the tenant floor from its first day. <b>Expand</b>:
    /// a table an older node never reads or writes; an older node's calls are simply not counted while it serves them.
    /// </remarks>
    private static Migration TheAssistantsTokensAreCountedV156 => Migration.Expand(
        new SchemaVersion(156),
        "The assistant's tokens are counted per organisation, member, month, place, provider and model (ADR-348).",

        """
        create table if not exists assistant_usage (
            tenant_id     uuid   not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            month         date   not null,
            member        text   not null,
            place         text   not null,
            provider      text   not null,
            model         text   not null,
            input_tokens  bigint not null default 0,
            output_tokens bigint not null default 0,
            calls         bigint not null default 0,
            constraint assistant_usage_pk primary key (tenant_id, month, member, place, provider, model),
            constraint assistant_usage_month_first check (extract(day from month) = 1),
            constraint assistant_usage_counts_not_negative check (input_tokens >= 0 and output_tokens >= 0 and calls >= 0)
        )
        """,

        "alter table assistant_usage enable row level security",

        "alter table assistant_usage force row level security",

        "drop policy if exists tenant_floor on assistant_usage",

        """
        create policy tenant_floor on assistant_usage
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// Migration 154 — an MCP access token remembers the sign-in it came from, so detecting a replayed refresh token or
    /// authorization code revokes the access tokens of that sign-in as well as its refresh tokens (D-645, ADR-342 §5.6).
    /// </summary>
    /// <remarks>
    /// The sign-in is named the way its refresh tokens already name it: by the hash of the authorization code the chain began
    /// with. <b>An older node</b> neither writes nor reads the column, so a token it issues is not tied and is revoked only by
    /// expiring, which is what every access token was before this migration.
    /// </remarks>
    private static Migration ASignInsAccessTokensGoWithItV154 => Migration.Expand(
        new SchemaVersion(154),
        "An MCP access token names the sign-in it came from, so a replayed refresh token or code revokes it (D-645, ADR-342).",

        "alter table session add column if not exists oauth_code_hash bytea null",

        "create index if not exists session_oauth_code_idx on session (oauth_code_hash) where oauth_code_hash is not null");

    private static Migration AClientIdIsAnOrganisationsOwnV153 => Migration.Expand(
        new SchemaVersion(153),
        "A client id is unique within an organisation, and a built-in app's id across the deployment (D-642, ADR-344).",

        "alter table oauth_code add column if not exists app_tenant_id uuid null",

        "alter table oauth_refresh add column if not exists app_tenant_id uuid null",

        // Until the key moves, a client id names one app, so the organisation to give each existing grant is unambiguous.
        "update oauth_code c set app_tenant_id = a.tenant_id from oauth_app a where a.client_id = c.client_id and c.app_tenant_id is null",

        "update oauth_refresh r set app_tenant_id = a.tenant_id from oauth_app a where a.client_id = r.client_id and r.app_tenant_id is null",

        """
        create or replace function oauth_grant_names_its_app() returns trigger language plpgsql as $$
        begin
            if new.app_tenant_id is null then
                -- The app row the writer can see: its own organisation's, or a built-in app (the floor and the select policy of
                -- migration 115 decide which). An organisation cannot hold an id a built-in app has, so there is at most one.
                select a.tenant_id into new.app_tenant_id
                from oauth_app a
                where a.client_id = new.client_id
                order by (a.tenant_id = graticula_tenant()) desc nulls last, a.builtin desc, a.tenant_id
                limit 1;

                if new.app_tenant_id is null then
                    raise foreign_key_violation using message = 'The client ' || new.client_id || ' is not an app of this organisation.';
                end if;
            end if;

            return new;
        end $$
        """,

        "drop trigger if exists oauth_code_names_its_app on oauth_code",

        "create trigger oauth_code_names_its_app before insert on oauth_code for each row execute function oauth_grant_names_its_app()",

        "drop trigger if exists oauth_refresh_names_its_app on oauth_refresh",

        "create trigger oauth_refresh_names_its_app before insert on oauth_refresh for each row execute function oauth_grant_names_its_app()",

        "alter table oauth_code alter column app_tenant_id set not null",

        "alter table oauth_refresh alter column app_tenant_id set not null",

        // The key swap, only while the key is still client_id alone. The old foreign keys depend on it and go first.
        """
        do $$
        declare pk text;
        begin
            select c.conname into pk
            from pg_constraint c
            where c.conrelid = 'oauth_app'::regclass and c.contype = 'p'
              and c.conkey = array[(select attnum from pg_attribute where attrelid = 'oauth_app'::regclass and attname = 'client_id')];

            if pk is not null then
                alter table oauth_code drop constraint if exists oauth_code_client_id_fkey;
                alter table oauth_refresh drop constraint if exists oauth_refresh_client_id_fkey;
                execute format('alter table oauth_app drop constraint %I', pk);
                alter table oauth_app add constraint oauth_app_pkey primary key (tenant_id, client_id);
            end if;
        end $$
        """,

        "alter table oauth_code drop constraint if exists oauth_code_app_fkey",

        """
        alter table oauth_code add constraint oauth_code_app_fkey
            foreign key (app_tenant_id, client_id) references oauth_app (tenant_id, client_id) on delete cascade
        """,

        "alter table oauth_refresh drop constraint if exists oauth_refresh_app_fkey",

        """
        alter table oauth_refresh add constraint oauth_refresh_app_fkey
            foreign key (app_tenant_id, client_id) references oauth_app (tenant_id, client_id) on delete cascade
        """,

        "create index if not exists oauth_code_app on oauth_code (app_tenant_id, client_id)",

        "create index if not exists oauth_refresh_app on oauth_refresh (app_tenant_id, client_id)",

        """
        create or replace function oauth_app_id_is_a_built_ins() returns trigger language plpgsql as $$
        begin
            if exists (
                select 1 from oauth_app o
                where o.client_id = new.client_id and o.tenant_id <> new.tenant_id and (o.builtin or new.builtin)) then
                raise unique_violation using message = 'The client id ' || new.client_id || ' belongs to a built-in app.';
            end if;

            return new;
        end $$
        """,

        "drop trigger if exists oauth_app_id_is_a_built_ins on oauth_app",

        "create trigger oauth_app_id_is_a_built_ins before insert on oauth_app for each row execute function oauth_app_id_is_a_built_ins()");

    /// <summary>
    /// A member keeps files for the apps they use, as Portal's user app resources — ADR-321 §5.7, D-504.
    /// </summary>
    /// <remarks>
    /// <b>151</b>: given 152 on its branch, renumbered at merge to follow 150 (D-579). <b>Expand</b>: a table nothing
    /// older reads. Keyed by the member and the resource's key, cascading with the member, behind the tenant floor from
    /// its first day.
    /// </remarks>
    private static Migration AMemberKeepsAppResourcesV151 => Migration.Expand(
        new SchemaVersion(151),
        "A member keeps files for the apps they use, as Portal's user app resources (ADR-321).",

        """
        create table if not exists user_resource (
            principal_id uuid        not null references principal (id) on delete cascade,
            key          text        not null,
            client_id    text        null,
            access       text        not null default 'userappprivate',
            media_type   text        not null,
            size         bigint      not null,
            content      bytea       not null,
            created_at   timestamptz not null default now(),
            modified_at  timestamptz not null default now(),
            tenant_id    uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            constraint user_resource_pk primary key (principal_id, key),
            constraint user_resource_size_matches check (size = octet_length(content)),
            constraint user_resource_key_present check (length(btrim(key)) > 0),
            constraint user_resource_access_known check (access in ('userappprivate', 'userprivateallapps'))
        )
        """,

        "create index if not exists user_resource_tenant on user_resource (tenant_id)",

        "alter table user_resource enable row level security",

        "alter table user_resource force row level security",

        "drop policy if exists tenant_floor on user_resource",

        """
        create policy tenant_floor on user_resource
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    private static Migration AMobileWorkerIsAUserTypeV135 => Migration.Expand(
        new SchemaVersion(135),
        "A Mobile Worker user type, with the Contributor's ceiling (ADR-284).",

        $"insert into user_type (name, description) values ('{Literal(UserTypes.FieldWorker)}', "
        + $"'{Literal(UserTypes.DescriptionOf(UserTypes.FieldWorker))}') on conflict (name) do nothing");

    /// <summary>
    /// A scene layer package above the document limit is a file in the server directories, and its row says which —
    /// ADR-274, by owner decision ADR-272 §5.3.
    /// </summary>
    /// <remarks>
    /// <b>The file's path relative to the server directories, and its SHA-256</b>, both null for every document already
    /// kept, whose bytes stay in <c>content</c>. The size check (a document's size is its bytes') is widened to a row that
    /// names a file, and such a row must hold no bytes and name its hash. <b>Expand</b>: a node older than this never reads the columns, and a
    /// file-held row it lists has a size and empty content — it would answer such a package as unreadable, which is what
    /// it is to that node.
    /// </remarks>
    private static Migration AScenePackageAboveTheDocumentLimitIsAFileV134 => Migration.Expand(
        new SchemaVersion(134),
        "A scene layer package above the document limit is a file in the server directories (ADR-274).",

        "alter table document add column if not exists content_file text",

        "alter table document add column if not exists content_sha256 text",

        // Migration 121's rule that a document's size is its bytes' holds for every row with its bytes in the store; a
        // row whose bytes are a file has none here, its size is the file's, and it must name the file's hash.
        "alter table document drop constraint if exists document_size_matches",

        "alter table document add constraint document_size_matches check (size = octet_length(content) or content_file is not null)",

        "alter table document add constraint document_file_is_whole check (content_file is null or (octet_length(content) = 0 and content_sha256 is not null))");

    /// <summary>
    /// A scene layer this server made is related to the feature layer it was made from, as ArcGIS's
    /// <c>Service2Service</c> relates a hosted scene layer to its hosted feature layer — ADR-270 §5.4.
    /// </summary>
    /// <remarks>
    /// <b>One more relationship type admitted by migration 126's check</b>, and nothing else: the same table, the same
    /// keys, the same floor. <b>Expand</b>: a node older than this never writes the new type, and reads relationships only
    /// by the type it asks for, so it never meets one.
    /// </remarks>
    private static Migration AGeneratedSceneLayerIsRelatedToItsFeatureLayerV133 => Migration.Expand(
        new SchemaVersion(133),
        "A scene layer made here is related to the feature layer it was made from, as ArcGIS's Service2Service (ADR-270).",

        "alter table item_relationship drop constraint if exists item_relationship_type_known",

        "alter table item_relationship add constraint item_relationship_type_known check (relationship_type in ('Service2Data', 'Service2Service'))");

    /// <summary>
    /// A document's picture may be drawn from its first page, and says so — ADR-268, D-321.
    /// </summary>
    /// <remarks>
    /// <b>A picture its owner gave and one this server drew are kept apart</b>, because only the second may be drawn again:
    /// a PDF replaced by another is given the new first page, and one replaced by a spreadsheet loses the old one, while
    /// an owner's picture outlives both. One boolean beside migration 121's <c>thumbnail</c>, false for every picture
    /// already kept, because every one of them was an owner's. <b>Expand</b>: a column with a default nothing older reads.
    /// </remarks>
    private static Migration ADocumentsPictureMayBeDrawnFromItsFirstPageV132 => Migration.Expand(
        new SchemaVersion(132),
        "A document's picture may be drawn from its first page (ADR-268).",

        "alter table document add column if not exists thumbnail_drawn boolean not null default false");

    /// <summary>
    /// An item carries a metadata document and members' comments, as Portal's items do (ADR-267, the ArcGIS veteran's
    /// review of v1.0.499, #18).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two tables keyed by the item</b>, each with a cascading key to it, so the recycle bin — which follows the store's
    /// foreign keys (ADR-203) — keeps both with a deleted item and puts them back with it, and a permanent delete removes
    /// them. <b>A comment's author is named, not referenced</b>: a key to <c>principal</c> would make restoring an item
    /// fail once the comment's author was removed, so the comment keeps their id and the name they had.
    /// </para>
    /// <para><b>Floored</b>, as every organisation table is (ADR-204). <b>Expand</b>: two tables nothing older reads.</para>
    /// </remarks>
    private static Migration AnItemCarriesMetadataAndCommentsV131 => Migration.Expand(
        new SchemaVersion(131),
        "An item carries a metadata document and members' comments (ADR-267).",

        """
        create table if not exists item_metadata (
            item_id     uuid        not null primary key references item (id) on delete cascade,
            content     bytea       not null,
            size        bigint      not null,
            modified_at timestamptz not null default now(),
            tenant_id   uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            constraint item_metadata_size_matches check (size = octet_length(content)),
            constraint item_metadata_bounded check (size between 1 and 4194304)
        )
        """,

        "create index if not exists item_metadata_tenant on item_metadata (tenant_id)",

        "alter table item_metadata enable row level security",

        "alter table item_metadata force row level security",

        "drop policy if exists tenant_floor on item_metadata",

        """
        create policy tenant_floor on item_metadata
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        create table if not exists item_comment (
            id                  uuid        not null primary key,
            item_id             uuid        not null references item (id) on delete cascade,
            author_principal_id uuid        null,
            author_name         text        not null,
            comment             text        not null,
            created_at          timestamptz not null default now(),
            tenant_id           uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            constraint item_comment_text_bounded check (length(btrim(comment)) > 0 and length(comment) <= 2048)
        )
        """,

        "create index if not exists item_comment_by_item on item_comment (item_id, created_at)",

        "create index if not exists item_comment_tenant on item_comment (tenant_id)",

        "alter table item_comment enable row level security",

        "alter table item_comment force row level security",

        "drop policy if exists tenant_floor on item_comment",

        """
        create policy tenant_floor on item_comment
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A webhook tells another system what changed — an organisation's, on item, group, user and role events, and a feature
    /// service's, on its edits — through a delivery outbox that survives a restart (ADR-266, the ArcGIS veteran's review
    /// of v1.0.499, #15).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The definition and its deliveries are two tables</b>, because a delivery outlives the request that raised it
    /// and is claimed by whichever node is free: <c>for update skip locked</c> with a lease, as a job is (ADR-011 §3.2).
    /// A delivery carries the event and not the body, so the envelope, the time it was sent and the signature are made
    /// when it is sent.
    /// </para>
    /// <para>
    /// <b>The secret is sealed</b> with the deployment's key, as an identity provider's client secret is, and is never
    /// read back to anybody; only the sender unseals it to sign.
    /// </para>
    /// <para>
    /// <b>Floored</b>, both, as every organisation table is (ADR-204), and they go with the principal that owns the
    /// webhook and with the service a feature-service webhook watches. <b>Expand</b>: two tables nothing older reads.
    /// </para>
    /// </remarks>
    private static Migration AWebhookTellsAnotherSystemWhatChangedV130 => Migration.Expand(
        new SchemaVersion(130),
        "A webhook tells another system what changed, through a delivery outbox (ADR-266).",

        """
        create table if not exists webhook (
            id                 uuid        not null primary key,
            kind               text        not null,
            service_id         uuid        null references service (id) on delete cascade,
            number             int         null,
            name               text        not null,
            url                text        not null,
            events             text[]      not null,
            secret             bytea       null,
            secret_key_version int         null,
            active             boolean     not null default true,
            owner_principal_id uuid        not null references principal (id) on delete cascade,
            modified_by        uuid        null references principal (id) on delete set null,
            base_url           text        not null,
            content_type       text        not null default 'application/json',
            payload_format     text        not null default 'json',
            max_retries        int         not null default 3,
            failures_allowed   int         not null default 5,
            failure_days       int         not null default 5,
            properties         jsonb       not null default '{}',
            deactivated_reason text        null,
            created_at         timestamptz not null default now(),
            modified_at        timestamptz not null default now(),
            tenant_id          uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            constraint webhook_kind_known check (kind in ('portal', 'featureService')),
            constraint webhook_service_matches_kind check ((kind = 'featureService') = (service_id is not null)),
            constraint webhook_name_present check (length(btrim(name)) between 1 and 256),
            constraint webhook_url_shape check (url ~ '^https?://' and length(url) <= 2048),
            constraint webhook_events_present check (cardinality(events) between 1 and 64),
            constraint webhook_retries_bounded check (max_retries between 0 and 5),
            constraint webhook_policy_bounded check (failures_allowed between 1 and 1000 and failure_days between 1 and 365),
            constraint webhook_content_type_known check (content_type in ('application/json', 'application/x-www-form-urlencoded')),
            constraint webhook_format_known check (payload_format in ('json', 'pjson'))
        )
        """,

        "create unique index if not exists webhook_service_number on webhook (service_id, number) where service_id is not null",

        "create index if not exists webhook_tenant_kind on webhook (tenant_id, kind) where active",

        """
        create table if not exists webhook_delivery (
            id              uuid        not null primary key,
            webhook_id      uuid        not null references webhook (id) on delete cascade,
            event           text        not null,
            body            jsonb       not null,
            status          text        not null default 'pending',
            attempts        int         not null default 0,
            next_attempt_at timestamptz not null default now(),
            claimed_by      text        null,
            lease_until     timestamptz null,
            last_status     int         null,
            last_error      text        null,
            created_at      timestamptz not null default now(),
            finished_at     timestamptz null,
            tenant_id       uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            constraint webhook_delivery_status_known check (status in ('pending', 'delivered', 'failed', 'dropped')),
            constraint webhook_delivery_error_bounded check (last_error is null or length(last_error) <= 1024)
        )
        """,

        "create index if not exists webhook_delivery_due on webhook_delivery (next_attempt_at) where status = 'pending'",

        "create index if not exists webhook_delivery_recent on webhook_delivery (webhook_id, created_at desc)",

        "create index if not exists webhook_delivery_tenant on webhook_delivery (tenant_id)",

        "alter table webhook enable row level security",

        "alter table webhook force row level security",

        "drop policy if exists tenant_floor on webhook",

        """
        create policy tenant_floor on webhook
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "alter table webhook_delivery enable row level security",

        "alter table webhook_delivery force row level security",

        "drop policy if exists tenant_floor on webhook_delivery",

        """
        create policy tenant_floor on webhook_delivery
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// An export's item names the job that fills it, in the store rather than in the process that started it — D-384,
    /// ADR-263 §5.3.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Which job an item waits for was held in one process</b>, so on a site of several nodes a status asked of another
    /// node answered as for any document — <i>completed</i>, with the item still empty — and a restart before the job
    /// finished left the item empty for good. The job is already the store's (ADR-011) and its file is already on the
    /// site's shared exports path (D-282); the link between them was the one thing that was not.
    /// </para>
    /// <para>
    /// <b>A column on the document, not a table</b>: an item waits for at most one export, and the column is cleared when
    /// the file is in. No foreign key to the job, because a job's row may be swept before a client asks again, and that is
    /// answered as a failure rather than refused by the store. <b>Expand</b>: a nullable column a build before this one
    /// does not read.
    /// </para>
    /// </remarks>
    private static Migration AnExportsItemNamesItsJobV129 => Migration.Expand(
        new SchemaVersion(129),
        "An export's item names the job that fills it (D-384, ADR-263).",

        "alter table document add column if not exists export_job uuid");

    /// <summary>
    /// An app or a link is an item — a document whose content is its JSON and which may carry a URL — and any item keeps
    /// resources, the files an app stores beside itself (ADR-264, the ArcGIS veteran's review of v1.0.499, #1).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A document, not a fourth kind of item.</b> A Dashboard, an Experience Builder app, a Survey123 form or a service
    /// registered by its URL is listed, shared, owned, moved, deleted and recycled as a document already is; what it adds
    /// is a URL and the type keywords an app's client reads, so those are the two columns.
    /// </para>
    /// <para>
    /// <b>Resources are any item's</b>, keyed by the item and a path, with the item's tenant, and go with the item: the
    /// cascade removes them when it is deleted for good, and the recycle bin keeps them as it keeps every row it reaches.
    /// </para>
    /// <para><b>Expand.</b> Two nullable columns and a new table; a build before this one reads neither.</para>
    /// </remarks>
    private static Migration AnAppIsAnItemAndAnItemKeepsResourcesV128 => Migration.Expand(
        new SchemaVersion(128),
        "An app or a link is an item with a URL and type keywords, and any item keeps resources (ADR-264).",

        "alter table document add column if not exists url text",

        "alter table document add column if not exists type_keywords text[]",

        """
        create table if not exists item_resource (
            item_id     uuid        not null references item (id) on delete cascade,
            path        text        not null,
            media_type  text        not null,
            size        bigint      not null,
            content     bytea       not null,
            access      text        not null default 'inherit',
            created_at  timestamptz not null default now(),
            modified_at timestamptz not null default now(),
            tenant_id   uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            constraint item_resource_pk primary key (item_id, path),
            constraint item_resource_size_matches check (size = octet_length(content)),
            constraint item_resource_path_present check (length(btrim(path)) > 0),
            constraint item_resource_access_known check (access in ('inherit', 'private'))
        )
        """,

        "create index if not exists item_resource_tenant on item_resource (tenant_id)",

        "alter table item_resource enable row level security",

        "alter table item_resource force row level security",

        "drop policy if exists tenant_floor on item_resource",

        """
        create policy tenant_floor on item_resource
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// An item is related to the item it was published from — ArcGIS's <c>Service2Data</c>, ADR-257 §12.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Found by the ArcGIS veteran's review of v1.0.499.</b> The ArcGIS API for Python overwrites a hosted layer by
    /// finding the data item it was published from through <c>relatedItems</c>, and this portal kept no such link: the
    /// portal's publish made a service from a document and forgot which, so <c>manager.overwrite(csv)</c> answered
    /// <i>Cannot find related data item used to publish this Feature Layer</i>.
    /// </para>
    /// <para>
    /// <b>A table of relationships rather than a column on the document</b>, because ArcGIS's relationships are typed
    /// and go both ways between any two items, and a column would hold one type in one direction. Both ends are items
    /// and go with them; the recycle bin, which follows the store's foreign keys, keeps a relationship with whichever end
    /// it holds. <b>Floored</b>, as every organisation table is (ADR-204). <b>Expand</b>: a table nothing older reads.
    /// </para>
    /// </remarks>
    private static Migration AnItemIsRelatedToTheItemItWasPublishedFromV126 => Migration.Expand(
        new SchemaVersion(126),
        "An item is related to the item it was published from, as ArcGIS's Service2Data (ADR-257 §12).",

        """
        create table if not exists item_relationship (
            origin_item_id      uuid not null references item (id) on delete cascade,
            destination_item_id uuid not null references item (id) on delete cascade,
            relationship_type   text not null,
            created_at          timestamptz not null default now(),
            tenant_id           uuid not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            constraint item_relationship_pk primary key (origin_item_id, destination_item_id, relationship_type),
            constraint item_relationship_type_known check (relationship_type in ('Service2Data'))
        )
        """,

        "create index if not exists item_relationship_destination on item_relationship (destination_item_id, relationship_type)",

        "create index if not exists item_relationship_tenant on item_relationship (tenant_id)",

        "alter table item_relationship enable row level security",

        "alter table item_relationship force row level security",

        "drop policy if exists tenant_floor on item_relationship",

        """
        create policy tenant_floor on item_relationship
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A layer knows when its data and its schema last changed through this server, which its document states as ArcGIS's
    /// <c>editingInfo</c> — the ArcGIS veteran's review of 2026-11-03.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Numbered 127</b>, after 126 (a data item's Service2Data, built beside it the same night): written as 133 to
    /// leave room, and renumbered at the merge so no store at 133 would skip a number a later branch took.
    /// </para>
    /// <para>
    /// <b>Null on every row that existed before it</b>, because nothing recorded when those last changed and a date
    /// written now would be invented; the default is set after the columns are added, so it reaches only rows inserted
    /// later, whose data was written when they were.
    /// </para>
    /// <para><b>Expand.</b> Two nullable columns; a build before this one never reads them.</para>
    /// </remarks>
    private static Migration ALayerKnowsWhenItLastChangedV127 => Migration.Expand(
        new SchemaVersion(127),
        "A layer knows when its data and its schema last changed through this server (editingInfo).",

        "alter table layer add column if not exists data_changed_at timestamptz",

        "alter table layer add column if not exists schema_changed_at timestamptz",

        "alter table layer alter column data_changed_at set default now()",

        "alter table layer alter column schema_changed_at set default now()");

    /// <summary>
    /// A node says which schema its build reads, so a contract migration can wait until no node older than its minimum
    /// reader runs — ADR-012 §5 phase 4, the rolling upgrade.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>With the start it was written at</b>, because a build before this one updates its row at start without
    /// touching either column: a node rolled back to such a build would otherwise keep showing the newer schema it no
    /// longer reads. The number is believed only where <c>schema_version_at</c> equals the row's <c>started_at</c>, so a
    /// row an older build rewrote reads as <i>does not say</i>, which no contract migration runs past.
    /// </para>
    /// <para>
    /// <b>Numbered 125</b>: 122 to 124 were handed to branches built beside this one on 2026-11-01, and the set orders by
    /// number rather than requiring every number.
    /// </para>
    /// <para><b>Expand.</b> Two nullable columns; a build before this one never reads them, and its upsert leaves them alone.</para>
    /// </remarks>
    private static Migration ANodeSaysWhichSchemaItReadsV125 => Migration.Expand(
        new SchemaVersion(125),
        "A node says which schema its build reads, so a contract waits for the nodes older than it (ADR-012 phase 4).",

        "alter table site_node add column if not exists schema_version int",

        "alter table site_node add column if not exists schema_version_at timestamptz");

    /// <summary>
    /// The server's own warnings and errors are kept in the store with the node that logged them, so the log screen shows
    /// the whole site — ADR-012 phase 0 item 13, ArcGIS Server Manager's logs queried across the site's machines.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Written by each node every ten seconds, from the ring it already keeps</b> (ADR-045 §5a, D-300), and bounded the
    /// way the ring is: the newest two thousand per node, thirty days at most. Read only where more than one machine is
    /// up; a site of one reads its ring as before.
    /// </para>
    /// <para><b>The system's</b>, as the process log is; not floored. <b>Expand</b>: a table nothing older reads.</para>
    /// </remarks>
    private static Migration TheServerLogIsTheSitesV120 => Migration.Expand(
        new SchemaVersion(120),
        "The server's warnings and errors are kept in the store with the node that logged them (ADR-012).",

        """
        create table if not exists site_log (
            id bigserial primary key,
            node text not null,
            at timestamptz not null,
            level int not null,
            category text not null,
            event_id int not null,
            event_name text,
            message text not null,
            exception text
        )
        """,

        "create index if not exists site_log_at on site_log (at desc)",

        "create index if not exists site_log_node on site_log (node, id)");

    /// <summary>
    /// A site knows its nodes — ADR-012 phase 0 items 5, 6 and 11: each node writes itself into <c>site_node</c> at
    /// start and every ten seconds after, with what an administrator set it to and what its settings hash to; and the
    /// time it last warmed each pinned service is its own row.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The system's, not an organisation's</b>: a node serves every organisation, as a machine of an ArcGIS site
    /// serves every service. Not floored, and listed as such.
    /// </para>
    /// <para>
    /// <b>Expand.</b> Two tables nothing older reads; a build before this one starts on a store that has them and never
    /// registers, which is what it did before.
    /// </para>
    /// </remarks>
    private static Migration ASiteKnowsItsNodesV119 => Migration.Expand(
        new SchemaVersion(119),
        "A site knows its nodes: each registers itself, keeps a heartbeat, and keeps its own pinned services' warm times (ADR-012).",

        """
        create table if not exists site_node (
            name text primary key,
            address text not null,
            version text not null,
            started_at timestamptz not null,
            last_seen timestamptz not null,
            configured_state text not null default 'started'
                check (configured_state in ('started', 'stopped', 'maintenance')),
            settings text not null,
            key_check text not null,
            leads text[] not null default '{}',
            ready boolean not null default false,
            probe text
        )
        """,

        """
        create table if not exists site_node_warm (
            node text not null references site_node (name) on delete cascade,
            service_id uuid not null references service (id) on delete cascade,
            warmed_at timestamptz not null,
            primary key (node, service_id)
        )
        """);

    /// <summary>
    /// ArcGIS Pro, the ArcGIS API for Python and Field Maps are apps of every organisation, not of the first one —
    /// ADR-204 condition 3.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Found 2026-10-31 by signing in at a second organisation's host.</b> Migration 100 floored <c>oauth_app</c>
    /// with every other organisation table, and the three built-in apps that migrations 84, 86 and 88 had inserted were
    /// the default organisation's rows. At any other organisation's host <c>/sharing/rest/oauth2/authorize?client_id=
    /// arcgisprodesktop</c> answered 400, <i>Sign-in could not start</i>: Pro, the Python API and Field Maps could not
    /// sign in to any organisation but the first.
    /// </para>
    /// <para>
    /// <b>A second, permissive policy for reading only.</b> A built-in app is read by every organisation; it is changed
    /// and removed by none but the one whose row it is, because <c>tenant_floor</c> still governs every write — a
    /// <c>for select</c> policy grants nothing to <c>update</c> or <c>delete</c>. An organisation's own app stays its
    /// own. Not named <c>tenant_floor</c>, which marks the policy a purge walks (condition 2).
    /// </para>
    /// <para><b>Expand.</b> A policy; a build before this one ignores it and is as it was.</para>
    /// </remarks>
    private static Migration ABuiltInAppIsEveryOrganisationsV115 => Migration.Expand(
        new SchemaVersion(115),
        "A built-in OAuth app is read by every organisation (ADR-204 condition 3).",

        "drop policy if exists builtin_apps_are_everyones on oauth_app",

        "create policy builtin_apps_are_everyones on oauth_app for select using (builtin)");

    /// <summary>
    /// A document keeps a picture its owner gave it, as Portal's items do — D-321.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Numbered 121, not 117</b>: 117 to 120 were handed to branches built beside this one on 2026-10-31, and the set
    /// orders by number rather than requiring every number, so the merge keeps all of them in order.
    /// </para>
    /// <para>
    /// <b>Beside the file, in <c>document</c>, not on <c>item</c></b>: a web map keeps its picture on <c>web_map</c>
    /// (migration 74) and a service draws its own, so the item table has no picture column for this to share.
    /// </para>
    /// <para><b>Expand.</b> A nullable column; a build before this one never reads it.</para>
    /// </remarks>
    private static Migration ADocumentKeepsAPictureV121 => Migration.Expand(
        new SchemaVersion(121),
        "A document keeps a picture its owner gave it (D-321).",

        "alter table document add column if not exists thumbnail bytea");

    /// <summary>
    /// A service is found by a stored key, so the lookup every request makes keeps its index under the tenant floor —
    /// ADR-204 §5b and condition 11.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Found by <c>EveryPerRequestStatementKeepsItsIndexUnderTheFloorTests</c>, 2026-10-31</b> — the trap ADR-204's
    /// prototype found on 2026-10-19 and §5b wrote down, which the build of 2026-10-22 did not take: under a row-level
    /// policy PostgreSQL may not evaluate <c>lower(s.name)</c>, which is not leakproof, before the policy has filtered the
    /// row, so <c>FindServiceAsync</c>'s <c>lower(s.name) = lower(@name)</c> could not use migration 15's expression
    /// index and read every service of the catalogue on every request any face answered — for the default organisation
    /// and for a second alike, since the policy is there for both.
    /// </para>
    /// <para>
    /// <b>A plain column kept by a trigger, not a generated one</b>, because the recycle bin and the catalogue manifest
    /// write a service row back from its JSON with every column it had; the trigger recomputes the key from the name and
    /// folder on every write, so a stale key in such a row is corrected rather than refused.
    /// </para>
    /// <para><b>Expand.</b> A column, a trigger and an index; a build before this one never reads the column, and its
    /// writes go through the same trigger.</para>
    /// </remarks>
    private static Migration AServiceIsFoundByAStoredKeyV116 => Migration.Expand(
        new SchemaVersion(116),
        "A service is found by a stored key, so the per-request lookup keeps its index under the tenant floor (ADR-204 condition 11).",

        "alter table service add column if not exists lookup_key text",

        """
        create or replace function graticula_service_lookup_key() returns trigger
        language plpgsql as $f$
        begin
            new.lookup_key := coalesce(lower(new.folder), '') || chr(31) || lower(new.name);
            return new;
        end
        $f$
        """,

        "drop trigger if exists service_lookup_key on service",

        """
        create trigger service_lookup_key before insert or update on service
            for each row execute function graticula_service_lookup_key()
        """,

        "update service set lookup_key = coalesce(lower(folder), '') || chr(31) || lower(name)",

        "create index if not exists service_lookup on service (lookup_key)");

    /// <summary>
    /// A service account holds client secrets beside its keys, and a token issued for one remembers which — ADR-200
    /// condition 2, owner decision 2026-10-31 (*"Kur"*): OAuth <c>client_credentials</c> on the existing accounts.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The same table as keys, not a second credential store</b> — ADR-200 Alternative B's objection was a second store
    /// with the same lifecycle. A secret is made, expires, is revoked and was last used exactly as a key is; its kind keeps
    /// it from ever being read as a token, and a key from ever being exchanged for one.
    /// </para>
    /// <para>
    /// <b>Expand.</b> A column with a default every existing row takes, and a nullable column on <c>session</c>. <b>A
    /// rollback to a build before this one</b> reads every row as a key; a secret's text begins <c>gcs_</c>, which that
    /// build never tries as a key, so a secret still opens nothing there — and the tokens already issued for it live to
    /// their expiry, since that build does not revoke by credential.
    /// </para>
    /// </remarks>
    private static Migration AServiceAccountHoldsClientSecretsV113 => Migration.Expand(
        new SchemaVersion(113),
        "A service account holds OAuth client secrets beside its keys, and a token remembers the secret it came from (ADR-200).",

        "alter table api_key add column if not exists kind text not null default 'key'",

        "alter table api_key drop constraint if exists api_key_kind_known",

        "alter table api_key add constraint api_key_kind_known check (kind in ('key', 'secret'))",

        "alter table session add column if not exists credential_id uuid null references api_key (id) on delete cascade",

        "create index if not exists session_credential_idx on session (credential_id) where credential_id is not null");

    /// <summary>
    /// A user's Python toolbox is an item, its source and tools beside it, and a run of one of its tools is a job —
    /// ADR-223, owner decisions 2026-10-29.
    /// </summary>
    /// <remarks>
    /// <b>Expand</b>: an item kind and a job kind nothing older writes, and a table nothing older reads. The run's
    /// parameters, results and messages go in <c>analysis_job</c>, an analysis's table; the job's kind keeps the two
    /// runners apart. Behind the tenant floor from its first day.
    /// </remarks>
    private static Migration AToolboxIsAnItemV112 => Migration.Expand(
        new SchemaVersion(112),
        "A Python toolbox is an item and a run of one of its tools is a job (ADR-223).",

        "alter table item drop constraint item_kind_known",

        "alter table item add constraint item_kind_known check (kind in ('service', 'web map', 'document', 'toolbox'))",

        "alter table job drop constraint if exists job_kind_known",

        """
        alter table job add constraint job_kind_known
          check (kind in ('geodatabase.inspect', 'geodatabase.import', 'tile.seed', 'tile.export', 'feature.export',
                          'analysis.run', 'tool.run'))
        """,

        """
        create table if not exists toolbox (
            item_id    uuid        not null primary key references item (id) on delete cascade,
            tenant_id  uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            name       text        not null,
            file_name  text        not null,
            source     text        not null,
            tools      jsonb       not null,
            created_at timestamptz not null default now(),
            constraint toolbox_name_shape check (name ~ '^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$')
        )
        """,

        "create unique index if not exists toolbox_name on toolbox (tenant_id, lower(name))",

        "alter table toolbox enable row level security",

        "alter table toolbox force row level security",

        "drop policy if exists tenant_floor on toolbox",

        """
        create policy tenant_floor on toolbox
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// A tile drawn over the features a visible range is measured for is noted on its layer — D-267, owner decision
    /// 2026-10-29: the range is suggested again when the data has grown past it, and never tightened by the server.
    /// </summary>
    /// <remarks><b>Expand</b>: a column nobody older reads.</remarks>
    private static Migration ADenseTileIsNotedV111 => Migration.Expand(
        new SchemaVersion(111),
        "A layer notes the densest tile it was drawn into, so its range can be suggested again (D-267).",

        "alter table layer add column if not exists dense_tile jsonb");

    /// <summary>
    /// An analysis run is a job — ADR-222: a task of the Spatial Analysis Service, its parameters as sent, and what it
    /// answered, so <c>jobs/&lt;jobId&gt;</c> and its results can be read by any node after the node that ran it is gone.
    /// </summary>
    /// <remarks>
    /// <b>Expand</b>: a job kind nothing older claims, and a table nothing older reads. Behind the tenant floor from its
    /// first day, as every job table has been since ADR-204.
    /// </remarks>
    private static Migration AnAnalysisIsAJobV110 => Migration.Expand(
        new SchemaVersion(110),
        "An analysis run is a job, with its task, parameters, results and messages (ADR-222).",

        "alter table job drop constraint if exists job_kind_known",

        """
        alter table job add constraint job_kind_known
          check (kind in ('geodatabase.inspect', 'geodatabase.import', 'tile.seed', 'tile.export', 'feature.export',
                          'analysis.run'))
        """,

        """
        create table if not exists analysis_job (
            job_id      uuid        not null primary key references job (id) on delete cascade,
            tenant_id   uuid        not null default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'),
            task        text        not null,
            parameters  jsonb       not null,
            results     jsonb       null,
            messages    jsonb       not null default '[]'::jsonb,
            cancel_asked boolean    not null default false
        )
        """,

        "create index if not exists analysis_job_tenant on analysis_job (tenant_id)",

        "alter table analysis_job enable row level security",

        "alter table analysis_job force row level security",

        "drop policy if exists tenant_floor on analysis_job",

        """
        create policy tenant_floor on analysis_job
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// An organisation describes itself — ADR-221 condition 3: its own administrator gives it a name and a description,
    /// which its portal answers, as an ArcGIS Online administrator sets the organisation's name and description.
    /// </summary>
    /// <remarks><b>Expand</b>: a column nobody older reads.</remarks>
    private static Migration AnOrganisationDescribesItselfV109 => Migration.Expand(
        new SchemaVersion(109),
        "An organisation has a description its own administrator writes (ADR-221).",

        "alter table tenant add column if not exists description text");

    /// <summary>
    /// An item may be shared with every organisation on the server — ADR-220, owner decision 2026-10-26: *"public
    /// olmasın ama tenantlarla olsun"*. The check on <c>item.sharing</c>, the one column that holds a level since migration 87,
    /// widens to take it.
    /// </summary>
    /// <remarks><b>Expand</b>: a reader older than this never meets the value until something is shared at it.</remarks>
    private static Migration SharedWithEveryOrganisationV108 => Migration.Expand(
        new SchemaVersion(108),
        "An item may be shared with every organisation on the server (ADR-220).",

        "alter table item drop constraint if exists item_sharing_known",
        "alter table item add constraint item_sharing_known check (sharing in ('private', 'group', 'organization', 'allorganizations', 'public'))",

        // The administrator holds the new privilege: built-in roles' privileges were written once, from the code of the
        // day, so a store older than this has it nowhere and whoami never lists it.
        """
        insert into role_privilege (role_name, privilege)
        select 'administrator', 'sharing:shareToAllOrganizations'
         where exists (select 1 from role where name = 'administrator')
        on conflict do nothing
        """);

    /// <summary>
    /// Two organisations partner before their groups mix — ADR-219, ArcGIS Online's partnered collaboration: a
    /// partnership between two organisations, each side saying whether the other may find its members, and a group that
    /// admits only its organisation's partners.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The first row that is two organisations'.</b> It carries no <c>tenant_id</c>; its policy shows it to the
    /// inviter's requests, the invitee's, and the root pool, and to nobody else (ADR-219 §5.6). One pair holds one
    /// partnership that has not ended, whichever of the two invited.
    /// </para>
    /// <para><b>Expand</b>: a reader older than this sees no partnership and every group as it was.</para>
    /// </remarks>
    private static Migration TwoOrganisationsPartnerV107 => Migration.Expand(
        new SchemaVersion(107),
        "Two organisations partner before their groups mix; a group may admit only partners (ADR-219).",

        """
        create table if not exists partnership (
            id                      uuid        primary key default gen_random_uuid(),
            inviter                 uuid        not null references tenant (id) on delete cascade,
            invitee                 uuid        not null references tenant (id) on delete cascade,
            status                  text        not null default 'pending',
            inviter_shares_members  boolean     not null default false,
            invitee_shares_members  boolean     not null default false,
            invited_by              text        not null,
            invited_at              timestamptz not null default now(),
            changed_at              timestamptz not null default now(),
            status_at               timestamptz not null default now(),
            constraint partnership_status_known check (status in ('pending', 'active', 'suspended', 'ended')),
            constraint partnership_two_organisations check (inviter <> invitee)
        )
        """,
        """
        create unique index if not exists partnership_one_per_pair
            on partnership (least(inviter, invitee), greatest(inviter, invitee)) where status <> 'ended'
        """,
        "alter table partnership add column if not exists status_at timestamptz not null default now()",
        "create index if not exists partnership_invitee on partnership (invitee)",

        "alter table partnership enable row level security",
        "alter table partnership force row level security",
        // Not named tenant_floor: that name marks a table with tenant_id, which a tenant's purge walks (pg_policies).
        "drop policy if exists partnership_parties on partnership",
        """
        create policy partnership_parties on partnership
            using (graticula_tenant() is null or graticula_tenant() in (inviter, invitee))
            with check (graticula_tenant() is null or graticula_tenant() in (inviter, invitee))
        """,

        "alter table sharing_group add column if not exists admits_partners_only boolean not null default false");

    /// <summary>
    /// An organisation defines roles of its own — ADR-204 condition 16 and §5e item 18, the owner's "sıra ile" after
    /// ArcGIS Online's documents were read: there the administrator makes custom roles, named uniquely within the
    /// organisation, and the default roles are the product's.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The built-in roles stay the deployment's</b> (<c>tenant_id</c> null, seen by everyone); <b>a custom role is
    /// its organisation's</b>, floored like the rest. Its stored name keeps the primary key and the foreign keys that
    /// hang from it working: the bare name in the default organisation, <c>key\name</c> in any other — the form
    /// usernames take (migration 105) — and <c>graticula_role_named</c> / <c>graticula_role_label</c> turn one into the
    /// other, so a request names and reads a role bare. Every custom role there is today was made while there was one
    /// organisation, so it is the default organisation's.
    /// </para>
    /// <para><b>Expand</b>: a reader older than this sees every role it saw.</para>
    /// </remarks>
    private static Migration AnOrganisationsRolesAreItsOwnV106 => Migration.Expand(
        new SchemaVersion(106),
        "An organisation's custom roles are its own; the built-in roles stay the deployment's (ADR-204).",

        "alter table role add column if not exists tenant_id uuid",
        "alter table role_privilege add column if not exists tenant_id uuid",

        """
        update role set tenant_id = '10000000-0000-0000-0000-000000000001'
         where tenant_id is null and name not in ('administrator', 'publisher', 'user', 'data_editor', 'viewer')
        """,
        "update role_privilege p set tenant_id = r.tenant_id from role r where r.name = p.role_name and p.tenant_id is distinct from r.tenant_id",

        "create index if not exists role_tenant on role (tenant_id)",
        "create index if not exists role_privilege_tenant on role_privilege (tenant_id)",

        "alter table role enable row level security",
        "alter table role force row level security",
        "drop policy if exists tenant_floor on role",
        """
        create policy tenant_floor on role
            using (tenant_id is null or graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,
        "alter table role_privilege enable row level security",
        "alter table role_privilege force row level security",
        "drop policy if exists tenant_floor on role_privilege",
        """
        create policy tenant_floor on role_privilege
            using (tenant_id is null or graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        // A name as the request's organisation means it: a built-in as it is, a custom role of the default
        // organisation bare, any other organisation's under its key.
        """
        create or replace function graticula_role_named(named text) returns text
        language sql stable returns null on null input as $f$
            select case
                     when exists (select 1 from role r where r.name = named and r.tenant_id is null) then named
                     when graticula_tenant() is null
                       or graticula_tenant() = '10000000-0000-0000-0000-000000000001'::uuid then named
                     else (select t.key from tenant t where t.id = graticula_tenant()) || E'\\' || named
                   end
        $f$
        """,

        // And back: the request's own organisation's prefix taken off, anything else left as stored.
        """
        create or replace function graticula_role_label(stored text) returns text
        language sql stable returns null on null input as $f$
            select case
                     when strpos(stored, E'\\') > 0
                      and left(stored, strpos(stored, E'\\') - 1)
                          = (select t.key from tenant t where t.id = graticula_tenant())
                     then substr(stored, strpos(stored, E'\\') + 1)
                     else stored
                   end
        $f$
        """);

    /// <summary>
    /// A username is unique within its organisation — ADR-204 §5e item 16, owner decision 2026-10-22: *"bence
    /// organizasyon başına olsun"*, after *"aynı emaille 2 tenantta olma ihtimali var mı? username'in email olduğunu
    /// düşünürsek"*.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One rule for what a name means, in one place.</b> <c>graticula_principal_named</c> turns a name into an
    /// account: a bare name is a member of the request's organisation — the default one where there is none — and
    /// <c>organisation\name</c> is a member of that organisation, found only where the floor lets this organisation see
    /// them (an outsider admitted to one of its groups). Every statement that found an account by name now asks it, so an
    /// administrator's reset, removal or second-factor reset cannot reach an outsider who shares a member's name, and a
    /// sign-in cannot land on the wrong one. An exact match is preferred over one that differs only in case.
    /// </para>
    /// <para>
    /// <b>Failed sign-ins are counted per organisation</b>, so somebody failing as `ali` at one does not throttle `ali`
    /// at another. <b>Expand</b>: every name unique across the deployment is unique within its organisation.
    /// </para>
    /// </remarks>
    private static Migration AUsernameIsItsOrganisationsV105 => Migration.Expand(
        new SchemaVersion(105),
        "A username is unique within its organisation; a name means one account by one rule (ADR-204).",

        "alter table principal drop constraint if exists principal_name_key",

        "create unique index if not exists principal_name_key on principal (name, tenant_id)",

        """
        create or replace function graticula_principal_named(named text) returns uuid
        language sql stable as $f$
            select p.id
              from principal p
             where case
                     when strpos(named, E'\\') > 0 then
                          lower(p.name) = lower(substr(named, strpos(named, E'\\') + 1))
                      and p.tenant_id = (select t.id from tenant t
                                          where lower(t.key) = lower(left(named, strpos(named, E'\\') - 1)))
                     else lower(p.name) = lower(named)
                      and p.tenant_id = coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001'::uuid)
                   end
             order by (p.name = named or p.name = substr(named, strpos(named, E'\\') + 1)) desc
             limit 1
        $f$
        """,

        // And the other way: how an account is named here — bare for a member, `organisation\name` for an outsider —
        // so a list that shows both never shows two of one name.
        """
        create or replace function graticula_principal_label(name text, tenant uuid) returns text
        language sql stable as $f$
            select case
                     when graticula_tenant() is null or tenant = graticula_tenant() then name
                     else coalesce((select t.key from tenant t where t.id = tenant) || E'\\', '') || name
                   end
        $f$
        """,

        """
        alter table login_attempt add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists login_attempt_tenant_name_idx on login_attempt (tenant_id, attempted_name, attempted_at)");

    /// <summary>
    /// Data sources, groups, field domains, relationships, identity providers and categories are named within their
    /// organisation — ADR-204 §5e item 15, owner decision 2026-10-22: *"evet tenant başına tabii ki"*.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Expand</b>, as 103: a name unique across the deployment is unique within its organisation. The indexes keep
    /// their names, so a refusal that reads a constraint's name still reads it; the organisation goes last, so a lookup
    /// by name still reaches the index.
    /// </para>
    /// <para>
    /// <b>`datastore` stays the deployment's.</b> The managed datastore is every organisation's and is known by that
    /// name — by the hosted-layer paths, the guards that refuse removing or editing it, the console — so an
    /// organisation's own source called `datastore` would be taken for it. One row may carry the name, whatever the case.
    /// </para>
    /// </remarks>
    private static Migration TheOtherNamesAreTheOrganisationsV104 => Migration.Expand(
        new SchemaVersion(104),
        "Data sources, groups, domains, relationships, identity providers and categories are named within their organisation (ADR-204).",

        "alter table data_source drop constraint if exists data_source_name_key",
        "create unique index if not exists data_source_name_key on data_source (name, tenant_id)",
        """
        create unique index if not exists data_source_datastore_name_reserved
            on data_source ((lower(name) = 'datastore')) where lower(name) = 'datastore'
        """,

        "alter table relationship drop constraint if exists relationship_name_key",
        "create unique index if not exists relationship_name_key on relationship (name, tenant_id)",

        "drop index if exists sharing_group_name_unique",
        "create unique index sharing_group_name_unique on sharing_group (lower(name), tenant_id)",

        "drop index if exists field_domain_name_key",
        "create unique index field_domain_name_key on field_domain (lower(name), tenant_id)",

        "drop index if exists identity_provider_name_key",
        "create unique index identity_provider_name_key on identity_provider (lower(name), tenant_id)",

        "drop index if exists item_category_name_unique",
        """
        create unique index item_category_name_unique
            on item_category (coalesce(parent_id, '00000000-0000-0000-0000-000000000000'), lower(name), tenant_id)
        """,

        "drop index if exists member_category_name_unique",
        """
        create unique index member_category_name_unique
            on member_category (coalesce(parent_id, '00000000-0000-0000-0000-000000000000'), lower(name), tenant_id)
        """);

    /// <summary>
    /// A service's name, and a folder's, is unique within its organisation — ADR-204 §5e item 14, owner decision
    /// 2026-10-22: *"her bir tenant için servis ismi unique olmalı. farklı tenantlarda aynı servis ismi olabilir."*
    /// </summary>
    /// <remarks>
    /// <b>Expand.</b> Every name unique across the deployment is unique within its organisation, so nothing existing
    /// fails the new indexes, and an older server reading this store is only less strict than it believes.
    /// <b>The organisation last</b>, so a lookup by folder and name — which on a server of one carries no organisation —
    /// still reaches the index rather than scanning (`FolderCaseSchemaTests`).
    /// </remarks>
    private static Migration AServiceNameIsItsOrganisationsV103 => Migration.Expand(
        new SchemaVersion(103),
        "A service's and a folder's name is unique within its organisation (ADR-204).",

        "drop index if exists service_name_in_folder_ci",

        """
        create unique index service_name_in_folder_ci
            on service (coalesce(lower(folder), ''), lower(name), tenant_id)
        """,

        "drop index if exists folder_name_unique",

        "create unique index folder_name_unique on folder (lower(name), tenant_id)");

    /// <summary>
    /// A service may be pinned, and a pinned one is kept warm — ADR-218, owner decision 2026-10-22.
    /// </summary>
    /// <remarks>
    /// <b>Expand.</b> Every existing service is unpinned, which is how each was served before.
    /// </remarks>
    private static Migration AServiceMayBeKeptWarmV102 => Migration.Expand(
        new SchemaVersion(102),
        "A service may be pinned, and is then kept warm (ADR-218).",

        "alter table service add column if not exists pinned boolean not null default false");

    /// <summary>
    /// An organisation's logs are its own — ADR-204, owner decision 2026-10-22: *"Logları kendine aittir"*. The audit,
    /// request and Studio-event logs carry the tenant and are floored like its content; the server's process log, which
    /// every tenant's work writes into together, stays the system administrator's.
    /// </summary>
    /// <remarks>
    /// <b>Expand.</b> Every existing row is the default tenant's; a deployment of one reads them as before.
    /// </remarks>
    private static Migration AnOrganisationsLogsAreItsOwnV101 => Migration.Expand(
        new SchemaVersion(101),
        "An organisation's audit, request and Studio-event logs are its own (ADR-204).",

        """
        alter table audit_event add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists audit_event_tenant on audit_event (tenant_id)",

        "alter table audit_event enable row level security",

        "alter table audit_event force row level security",

        "drop policy if exists tenant_floor on audit_event",

        """
        create policy tenant_floor on audit_event
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table request_log add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists request_log_tenant on request_log (tenant_id)",

        """
        alter table client_event add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists client_event_tenant on client_event (tenant_id)",

        "alter table client_event enable row level security",

        "alter table client_event force row level security",

        "drop policy if exists tenant_floor on client_event",

        """
        create policy tenant_floor on client_event
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """);

    /// <summary>
    /// One deployment holds several organisations — ADR-204: a <c>tenant</c> table, a <c>tenant_id</c> on every row an
    /// organisation owns, and PostgreSQL's row-level security refusing another tenant's rows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Expand, and it changes nothing for a deployment of one.</b> Every existing row is the default tenant's, and the
    /// floor's policy lets a connection that names no tenant read every row — which is what every connection does until a
    /// second tenant exists (<c>TenantDataSources</c>): the column, the index and the policy are there, and inert.
    /// </para>
    /// <para>
    /// <b>The column's default is the connection's tenant</b>, so no insert anywhere names it: a statement on a tenant's
    /// connection writes that tenant's row, and the policy's <c>with check</c> refuses one written for another.
    /// </para>
    /// <para>
    /// <b>A member is seen by another tenant only through a group of that tenant which admits other tenants</b> — the
    /// one policy that reaches across (ADR-204 §5c). The rest are the tenant's own rows and nothing else.
    /// </para>
    /// <para>
    /// <b>Not floored, deliberately:</b> what is looked up by a secret and never listed (sessions, API keys, credentials,
    /// second factors, sign-in attempts, OAuth codes and refreshes, SAML assertions), the system's tables (the schema
    /// stamp, audit, request log, client events, usage, jobs, setup tokens, system services), <c>server_setting</c>
    /// (whose organisation-level names the store scopes itself), and roles, role privileges and user types, which are
    /// the deployment's in this version — ADR-204's as-built note says why.
    /// </para>
    /// </remarks>
    private static Migration OneDeploymentHoldsSeveralOrganisationsV100 => Migration.Expand(
        new SchemaVersion(100),
        "One deployment holds several organisations; a tenant's rows are floored by row-level security (ADR-204).",

        """
        create table if not exists tenant (
            id          uuid primary key,
            key         text not null unique check (key ~ '^[a-z][a-z0-9_]{0,30}$'),
            name        text not null check (length(btrim(name)) > 0),
            hosts       text[] not null default '{}',
            portal_id   text not null check (portal_id ~ '^[0-9A-F]{16}$'),
            status      text not null default 'active' check (status in ('active', 'suspended')),
            created_at  timestamptz not null default now()
        )
        """,

        """
        insert into tenant (id, key, name, portal_id)
        select '10000000-0000-0000-0000-000000000001', 'default', 'Default',
               coalesce((select value from server_setting where name = 'portal_id' and value ~ '^[0-9A-F]{16}$'),
                        upper(substr(md5(random()::text), 1, 16)))
        on conflict (id) do nothing
        """,

        """
        insert into server_setting (name, value, changed_at)
        select 'portal_id', portal_id, now() from tenant where id = '10000000-0000-0000-0000-000000000001'
        on conflict (name) do nothing
        """,

        """
        create or replace function graticula_tenant() returns uuid
        language sql stable as $f$ select nullif(current_setting('graticula.tenant', true), '')::uuid $f$
        """,

        """
        alter table content_folder add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists content_folder_tenant on content_folder (tenant_id)",

        "alter table content_folder enable row level security",

        "alter table content_folder force row level security",

        "drop policy if exists tenant_floor on content_folder",

        """
        create policy tenant_floor on content_folder
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table coverage add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists coverage_tenant on coverage (tenant_id)",

        "alter table coverage enable row level security",

        "alter table coverage force row level security",

        "drop policy if exists tenant_floor on coverage",

        """
        create policy tenant_floor on coverage
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table data_source add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists data_source_tenant on data_source (tenant_id)",

        "alter table data_source enable row level security",

        "alter table data_source force row level security",

        "drop policy if exists tenant_floor on data_source",

        """
        create policy tenant_floor on data_source
            using (graticula_tenant() is null or tenant_id = graticula_tenant() or is_datastore)
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table document add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists document_tenant on document (tenant_id)",

        "alter table document enable row level security",

        "alter table document force row level security",

        "drop policy if exists tenant_floor on document",

        """
        create policy tenant_floor on document
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table feature_export add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists feature_export_tenant on feature_export (tenant_id)",

        "alter table feature_export enable row level security",

        "alter table feature_export force row level security",

        "drop policy if exists tenant_floor on feature_export",

        """
        create policy tenant_floor on feature_export
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table field_domain add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists field_domain_tenant on field_domain (tenant_id)",

        "alter table field_domain enable row level security",

        "alter table field_domain force row level security",

        "drop policy if exists tenant_floor on field_domain",

        """
        create policy tenant_floor on field_domain
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table folder add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists folder_tenant on folder (tenant_id)",

        "alter table folder enable row level security",

        "alter table folder force row level security",

        "drop policy if exists tenant_floor on folder",

        """
        create policy tenant_floor on folder
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table group_layer add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists group_layer_tenant on group_layer (tenant_id)",

        "alter table group_layer enable row level security",

        "alter table group_layer force row level security",

        "drop policy if exists tenant_floor on group_layer",

        """
        create policy tenant_floor on group_layer
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table item add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists item_tenant on item (tenant_id)",

        "alter table item enable row level security",

        "alter table item force row level security",

        "drop policy if exists tenant_floor on item",

        """
        create policy tenant_floor on item
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table item_category add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists item_category_tenant on item_category (tenant_id)",

        "alter table item_category enable row level security",

        "alter table item_category force row level security",

        "drop policy if exists tenant_floor on item_category",

        """
        create policy tenant_floor on item_category
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table item_favorite add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists item_favorite_tenant on item_favorite (tenant_id)",

        "alter table item_favorite enable row level security",

        "alter table item_favorite force row level security",

        "drop policy if exists tenant_floor on item_favorite",

        """
        create policy tenant_floor on item_favorite
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table item_group add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists item_group_tenant on item_group (tenant_id)",

        "alter table item_group enable row level security",

        "alter table item_group force row level security",

        "drop policy if exists tenant_floor on item_group",

        """
        create policy tenant_floor on item_group
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table item_in_category add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists item_in_category_tenant on item_in_category (tenant_id)",

        "alter table item_in_category enable row level security",

        "alter table item_in_category force row level security",

        "drop policy if exists tenant_floor on item_in_category",

        """
        create policy tenant_floor on item_in_category
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table layer add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists layer_tenant on layer (tenant_id)",

        "alter table layer enable row level security",

        "alter table layer force row level security",

        "drop policy if exists tenant_floor on layer",

        """
        create policy tenant_floor on layer
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table recycle_entry add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists recycle_entry_tenant on recycle_entry (tenant_id)",

        "alter table recycle_entry enable row level security",

        "alter table recycle_entry force row level security",

        "drop policy if exists tenant_floor on recycle_entry",

        """
        create policy tenant_floor on recycle_entry
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table recycle_row add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists recycle_row_tenant on recycle_row (tenant_id)",

        "alter table recycle_row enable row level security",

        "alter table recycle_row force row level security",

        "drop policy if exists tenant_floor on recycle_row",

        """
        create policy tenant_floor on recycle_row
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table relationship add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists relationship_tenant on relationship (tenant_id)",

        "alter table relationship enable row level security",

        "alter table relationship force row level security",

        "drop policy if exists tenant_floor on relationship",

        """
        create policy tenant_floor on relationship
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table service add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists service_tenant on service (tenant_id)",

        "alter table service enable row level security",

        "alter table service force row level security",

        "drop policy if exists tenant_floor on service",

        """
        create policy tenant_floor on service
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table service_sprite add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists service_sprite_tenant on service_sprite (tenant_id)",

        "alter table service_sprite enable row level security",

        "alter table service_sprite force row level security",

        "drop policy if exists tenant_floor on service_sprite",

        """
        create policy tenant_floor on service_sprite
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table service_style add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists service_style_tenant on service_style (tenant_id)",

        "alter table service_style enable row level security",

        "alter table service_style force row level security",

        "drop policy if exists tenant_floor on service_style",

        """
        create policy tenant_floor on service_style
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table tile_export add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists tile_export_tenant on tile_export (tenant_id)",

        "alter table tile_export enable row level security",

        "alter table tile_export force row level security",

        "drop policy if exists tenant_floor on tile_export",

        """
        create policy tenant_floor on tile_export
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table tile_seed add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists tile_seed_tenant on tile_seed (tenant_id)",

        "alter table tile_seed enable row level security",

        "alter table tile_seed force row level security",

        "drop policy if exists tenant_floor on tile_seed",

        """
        create policy tenant_floor on tile_seed
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table tile_seed_level add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists tile_seed_level_tenant on tile_seed_level (tenant_id)",

        "alter table tile_seed_level enable row level security",

        "alter table tile_seed_level force row level security",

        "drop policy if exists tenant_floor on tile_seed_level",

        """
        create policy tenant_floor on tile_seed_level
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table web_map add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists web_map_tenant on web_map (tenant_id)",

        "alter table web_map enable row level security",

        "alter table web_map force row level security",

        "drop policy if exists tenant_floor on web_map",

        """
        create policy tenant_floor on web_map
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table member_category add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists member_category_tenant on member_category (tenant_id)",

        "alter table member_category enable row level security",

        "alter table member_category force row level security",

        "drop policy if exists tenant_floor on member_category",

        """
        create policy tenant_floor on member_category
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table principal_category add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists principal_category_tenant on principal_category (tenant_id)",

        "alter table principal_category enable row level security",

        "alter table principal_category force row level security",

        "drop policy if exists tenant_floor on principal_category",

        """
        create policy tenant_floor on principal_category
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table group_mapping add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists group_mapping_tenant on group_mapping (tenant_id)",

        "alter table group_mapping enable row level security",

        "alter table group_mapping force row level security",

        "drop policy if exists tenant_floor on group_mapping",

        """
        create policy tenant_floor on group_mapping
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table identity_provider add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists identity_provider_tenant on identity_provider (tenant_id)",

        "alter table identity_provider enable row level security",

        "alter table identity_provider force row level security",

        "drop policy if exists tenant_floor on identity_provider",

        """
        create policy tenant_floor on identity_provider
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table oauth_app add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists oauth_app_tenant on oauth_app (tenant_id)",

        "alter table oauth_app enable row level security",

        "alter table oauth_app force row level security",

        "drop policy if exists tenant_floor on oauth_app",

        """
        create policy tenant_floor on oauth_app
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table sharing_group add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists sharing_group_tenant on sharing_group (tenant_id)",

        "alter table sharing_group enable row level security",

        "alter table sharing_group force row level security",

        "drop policy if exists tenant_floor on sharing_group",

        """
        create policy tenant_floor on sharing_group
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "alter table sharing_group add column if not exists admits_other_tenants boolean not null default false",

        """
        alter table sharing_group_member add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists sharing_group_member_tenant on sharing_group_member (tenant_id)",

        "alter table sharing_group_member enable row level security",

        "alter table sharing_group_member force row level security",

        "drop policy if exists tenant_floor on sharing_group_member",

        """
        create policy tenant_floor on sharing_group_member
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table principal_role add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists principal_role_tenant on principal_role (tenant_id)",

        "alter table principal_role enable row level security",

        "alter table principal_role force row level security",

        "drop policy if exists tenant_floor on principal_role",

        """
        create policy tenant_floor on principal_role
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table principal_photo add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists principal_photo_tenant on principal_photo (tenant_id)",

        "alter table principal_photo enable row level security",

        "alter table principal_photo force row level security",

        "drop policy if exists tenant_floor on principal_photo",

        """
        create policy tenant_floor on principal_photo
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table external_identity add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists external_identity_tenant on external_identity (tenant_id)",

        "alter table external_identity enable row level security",

        "alter table external_identity force row level security",

        "drop policy if exists tenant_floor on external_identity",

        """
        create policy tenant_floor on external_identity
            using (graticula_tenant() is null or tenant_id = graticula_tenant())
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        """
        alter table principal add column if not exists tenant_id uuid not null
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """,

        "create index if not exists principal_tenant on principal (tenant_id)",

        "alter table principal enable row level security",

        "alter table principal force row level security",

        "drop policy if exists tenant_floor on principal",

        """
        create policy tenant_floor on principal
            using (graticula_tenant() is null or tenant_id = graticula_tenant()
                   or exists (select 1 from sharing_group_member m join sharing_group g on g.id = m.group_id
                               where m.principal_id = principal.id and g.admits_other_tenants
                                 and g.tenant_id = graticula_tenant()))
            with check (graticula_tenant() is null or tenant_id = graticula_tenant())
        """,

        "alter table principal add column if not exists system_admin boolean not null default false",

        """
        update principal set system_admin = true
         where id in (select principal_id from principal_role where role_name = 'administrator')
        """,

        """
        alter table job add column if not exists tenant_id uuid
            default coalesce(graticula_tenant(), '10000000-0000-0000-0000-000000000001')
        """);

    /// <summary>
    /// A published layer may be a table with no geometry — ArcGIS's standalone table, ADR-213.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Expand.</b> Two <c>not null</c>s dropped and a check added that every existing row satisfies, so nothing a
    /// build before this one wrote changes meaning. A build before this one cannot read a table once one has been
    /// published — its reader parses <c>geometry_type</c> and refuses a null — which is the same position migrations
    /// 95, 97 and 98 left it in with a data source of a kind it did not know: the store is readable, and the new row
    /// is not.
    /// </para>
    /// <para>
    /// <b><c>srid</c> keeps its <c>not null</c></b>: a table carries 4326, which nothing reads (ADR-213 §5c), rather than
    /// opening a third column to null for a decision that changes no answer.
    /// </para>
    /// <para>
    /// <b>The per-service uniqueness needs a second index for tables</b>, because <c>layer_table_unique_in_service</c>
    /// includes <c>geometry_column</c> and PostgreSQL counts no two nulls as equal — so without it one table could be
    /// published into one service twice.
    /// </para>
    /// </remarks>
    private static Migration ALayerMayBeATableV99 => Migration.Expand(
        new SchemaVersion(99),
        "A published layer may be a table with no geometry (ADR-213).",

        "alter table layer alter column geometry_column drop not null",
        "alter table layer alter column geometry_type drop not null",
        "alter table layer drop constraint if exists layer_table_has_no_geometry",

        """
        alter table layer add constraint layer_table_has_no_geometry
            check ((geometry_column is null) = (geometry_type is null))
        """,

        """
        create unique index if not exists layer_table_unique_in_service_without_geometry
            on layer (service_id, data_source_id, schema_name, table_name)
            where geometry_column is null
        """);

    /// <summary>A registered data source may be a SQL Server database — ADR-210.</summary>
    /// <remarks><b>Expand.</b> A constraint widened, as migrations 95 and 97 widened it for Oracle and MySQL.</remarks>
    private static Migration ARegisteredDatabaseMayBeSqlServerV98 => Migration.Expand(
        new SchemaVersion(98),
        "A registered data source may be a SQL Server database (ADR-210).",

        "alter table data_source drop constraint if exists data_source_kind_known",

        """
        alter table data_source add constraint data_source_kind_known
            check (kind in ('postgis', 'geoparquet', 'geoparquet-remote', 'duckdb', 'motherduck', 'oracle', 'mysql', 'sqlserver'))
        """);

    /// <summary>A registered data source may be an Oracle database — ADR-205.</summary>
    /// <remarks>
    /// <b>Expand.</b> A constraint widened; every existing row satisfies it, and a build before this one never writes
    /// the new kind. Its locator is <c>oracle:</c> and JSON, sealed like every other (<c>OracleLocator</c>).
    /// </remarks>
    /// <summary>A registered data source may be a MySQL database — ADR-208.</summary>
    /// <remarks><b>Expand.</b> A constraint widened, as migration 95 widened it for Oracle.</remarks>
    private static Migration ARegisteredDatabaseMayBeMySqlV97 => Migration.Expand(
        new SchemaVersion(97),
        "A registered data source may be a MySQL database (ADR-208).",

        "alter table data_source drop constraint if exists data_source_kind_known",

        """
        alter table data_source add constraint data_source_kind_known
            check (kind in ('postgis', 'geoparquet', 'geoparquet-remote', 'duckdb', 'motherduck', 'oracle', 'mysql'))
        """);

    /// <summary>
    /// A registered layer may keep attachments — ADR-207 — in its own database beside its table, or in the datastore;
    /// null keeps none. A hosted layer keeps them beside its table whatever this says, as it always has.
    /// </summary>
    /// <remarks><b>Expand.</b> A nullable column; a build before this one never reads it.</remarks>
    private static Migration ARegisteredLayerMayKeepAttachmentsV96 => Migration.Expand(
        new SchemaVersion(96),
        "A registered layer may keep attachments, in its own database or in the datastore (ADR-207).",

        """
        alter table layer add column if not exists attachments_in text null
            constraint layer_attachments_in_known check (attachments_in in ('source', 'datastore'))
        """);

    private static Migration ARegisteredDatabaseMayBeOracleV95 => Migration.Expand(
        new SchemaVersion(95),
        "A registered data source may be an Oracle database (ADR-205).",

        "alter table data_source drop constraint if exists data_source_kind_known",

        """
        alter table data_source add constraint data_source_kind_known
            check (kind in ('postgis', 'geoparquet', 'geoparquet-remote', 'duckdb', 'motherduck', 'oracle'))
        """);

    /// <summary>A deleted item waits in the recycle bin, its rows kept with their ids — ADR-203, Q-180.</summary>
    /// <remarks>
    /// <b>Expand.</b> Two new tables; a build before this one deletes for good, as it always did, and leaves any entry
    /// here alone. The rows are <c>jsonb</c> with no key to the tables they came from, on purpose: what they point at is
    /// deleted, and a key would refuse the delete they exist to undo.
    /// </remarks>
    private static Migration ADeletedItemWaitsInTheRecycleBinV94 => Migration.Expand(
        new SchemaVersion(94),
        "A deleted item waits in the recycle bin, its rows kept with their ids (ADR-203).",
        """
        create table if not exists recycle_entry (
            id                 uuid        not null primary key,
            item_id            uuid        not null,
            kind               text        not null,
            title              text        not null,
            owner_principal_id uuid        null references principal (id) on delete set null,
            deleted_by         uuid        null references principal (id) on delete set null,
            deleted_at         timestamptz not null default now(),
            expires_at         timestamptz not null,
            root_table         text        not null,
            relations          jsonb       not null default '[]'
        )
        """,
        "create index if not exists recycle_entry_expires_idx on recycle_entry (expires_at)",
        """
        create table if not exists recycle_row (
            ordinal    bigserial not null primary key,
            entry_id   uuid      not null references recycle_entry (id) on delete cascade,
            table_name text      not null,
            depth      integer   not null,
            relink     boolean   not null,
            row        jsonb     not null
        )
        """,
        "create index if not exists recycle_row_entry_idx on recycle_row (entry_id)");

    /// <summary>
    /// An item has terms of use and content categories, and a member keeps favourites — ADR-202, the ArcGIS veteran's
    /// review (V-96).
    /// </summary>
    /// <remarks>
    /// <b>Expand.</b> One nullable column and three new tables; a build before this one reads <c>item</c> by naming its
    /// columns and never touches the rest. The category tree is the item's own, apart from migration 90's member
    /// categories, as Portal keeps the two apart.
    /// </remarks>
    private static Migration AnItemHasTermsCategoriesAndFavoritesV93 => Migration.Expand(
        new SchemaVersion(93),
        "An item has terms of use and content categories, and a member keeps favourites (ADR-202).",
        "alter table item add column if not exists license_info text null",
        """
        create table if not exists item_category (
            id        uuid not null primary key,
            parent_id uuid null references item_category (id) on delete cascade,
            name      text not null,
            constraint item_category_name_present check (length(btrim(name)) > 0 and position('/' in name) = 0)
        )
        """,
        """
        create unique index if not exists item_category_name_unique
            on item_category (coalesce(parent_id, '00000000-0000-0000-0000-000000000000'::uuid), lower(name))
        """,
        """
        create table if not exists item_in_category (
            item_id     uuid not null references item (id) on delete cascade,
            category_id uuid not null references item_category (id) on delete cascade,
            constraint item_in_category_pk primary key (item_id, category_id)
        )
        """,
        "create index if not exists item_in_category_category_idx on item_in_category (category_id)",
        """
        create table if not exists item_favorite (
            principal_id uuid        not null references principal (id) on delete cascade,
            item_id      uuid        not null references item (id) on delete cascade,
            added_at     timestamptz not null default now(),
            constraint item_favorite_pk primary key (principal_id, item_id)
        )
        """);

    /// <summary>A member may have a second factor at sign-in — ADR-201.</summary>
    /// <remarks>
    /// <b>Expand.</b> A new table, read by nothing before this build; a build before it signs a member with a second factor
    /// in on the password alone, which is the rollback's cost and is named in ADR-201 §5.
    /// </remarks>
    private static Migration AMemberMayHaveASecondFactorV92 => Migration.Expand(
        new SchemaVersion(92),
        "A member may have a second factor at sign-in (ADR-201).",
        """
        create table if not exists principal_second_factor (
            principal_id uuid        not null primary key references principal (id) on delete cascade,
            secret       bytea       not null,
            key_version  integer     not null,
            last_step    bigint      not null default 0,
            recovery     bytea[]     not null default '{}',
            created_at   timestamptz not null default now(),
            enabled_at   timestamptz null
        )
        """);

    /// <summary>A group may be public again: findable by anybody, signed in or not — ADR-199.</summary>
    /// <remarks>
    /// <b>Expand.</b> It widens the check migration 36 narrowed; a build before this one reads a stored `public` as
    /// `organization` (its <c>ReadVisibility</c> says so), which shows the group to fewer people, never more.
    /// </remarks>
    private static Migration AGroupMayBePublicV91 => Migration.Expand(
        new SchemaVersion(91),
        "A group may be public again (ADR-199, reversing Q-119).",
        "alter table sharing_group drop constraint if exists sharing_group_visibility_known",
        """
        alter table sharing_group add constraint sharing_group_visibility_known
          check (visibility in ('members', 'organization', 'public'))
        """);

    /// <summary>
    /// A member has a profile — an e-mail address, a bio, who may read it, a photo — and an organization sorts its
    /// members into categories, as Portal's do.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>2026-10-17, by owner decision</b>, after Portal's Members and profile pages: *"categoryleme, category'e göre
    /// filtreleme"*, and *"kullanıcıların profil sayfaları olsa. her kullanıcı ya da admin onlara fotoğraf
    /// koyabilse."* The photo is its own row, so listing members never reads image bytes; categories are a tree, as
    /// Portal's category schema is, and a member may be in several.
    /// </para>
    /// <para>
    /// <b>Expand.</b> Three nullable or defaulted columns and three new tables; a build before this one reads
    /// <c>principal</c> by naming its columns and never touches the rest.
    /// </para>
    /// </remarks>
    private static Migration MembersHaveProfilesAndCategoriesV90 => Migration.Expand(
        new SchemaVersion(90),
        "A member has a profile and a photo, and members are sorted into categories.",
        "alter table principal add column if not exists email text null",
        "alter table principal add column if not exists bio text null",
        "alter table principal add column if not exists profile_visibility text not null default 'organization'",
        "alter table principal drop constraint if exists principal_profile_visibility_known",
        """
        alter table principal add constraint principal_profile_visibility_known
          check (profile_visibility in ('private', 'organization', 'public'))
        """,
        """
        create table if not exists principal_photo (
            principal_id uuid        not null primary key references principal (id) on delete cascade,
            content_type text        not null,
            content      bytea       not null,
            updated_at   timestamptz not null default now(),
            constraint principal_photo_type_known check (content_type in ('image/png', 'image/jpeg', 'image/gif')),
            constraint principal_photo_is_bounded check (octet_length(content) <= 1048576)
        )
        """,
        """
        create table if not exists member_category (
            id        uuid not null primary key,
            parent_id uuid null references member_category (id) on delete cascade,
            name      text not null,
            constraint member_category_name_present check (length(btrim(name)) > 0)
        )
        """,
        """
        create unique index if not exists member_category_name_unique
            on member_category (coalesce(parent_id, '00000000-0000-0000-0000-000000000000'::uuid), lower(name))
        """,
        """
        create table if not exists principal_category (
            principal_id uuid not null references principal (id) on delete cascade,
            category_id  uuid not null references member_category (id) on delete cascade,
            constraint principal_category_pk primary key (principal_id, category_id)
        )
        """,
        "create index if not exists principal_category_category_idx on principal_category (category_id)");

    /// <summary>
    /// A document is an item — ADR-188: a file somebody brought, kept beside its item in the platform store.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A third kind with nothing behind it but its own bytes.</b> Migration 87 left room for it: an item whose
    /// service and web map references are both null satisfies <c>item_kind_matches</c> already, so the item table
    /// needs only the new name. The bytes are a row keyed by the item's id, deleted with it by cascade; the times are
    /// on that row because the item carries none.
    /// </para>
    /// <para>
    /// <b>Expand.</b> A build before this one never reads a <c>document</c> item: every path it has names a service
    /// or a web map by its reference column, so a document is invisible to it rather than misread.
    /// </para>
    /// </remarks>
    private static Migration ADocumentIsAnItemV89 => Migration.Expand(
        new SchemaVersion(89),
        "A document is an item: a file kept beside it in the platform store (ADR-188).",
        "alter table item drop constraint item_kind_known",
        "alter table item add constraint item_kind_known check (kind in ('service', 'web map', 'document'))",
        """
        create table if not exists document (
            item_id     uuid        not null primary key references item (id) on delete cascade,
            file_name   text        not null,
            kind        text        not null,
            size        bigint      not null,
            content     bytea       not null,
            created_at  timestamptz not null default now(),
            modified_at timestamptz not null default now(),
            constraint document_size_matches check (size = octet_length(content)),
            constraint document_name_present check (length(btrim(file_name)) > 0)
        )
        """);

    /// <summary>
    /// ArcGIS Pro is a built-in OAuth app, as Field Maps and the Python API are — ADR-076 condition 3's precondition.
    /// </summary>
    /// <remarks>
    /// <b>Expand.</b> One row. Pro's own sign-in, read from its embedded browser's history on 2026-10-16, opens
    /// <c>/sharing/rest/oauth2/authorize?client_id=arcgisprodesktop&amp;expiration=-1&amp;redirect_uri=urn:ietf:wg:oauth:2.0:oob&amp;response_type=code</c>
    /// — a client id it carries rather than registers, out of band, with no PKCE. Without this row a portal that says
    /// <c>supportsOAuth: true</c> answers Pro *no app is registered here as 'arcgisprodesktop'*, which is the failure
    /// condition 3 was written to prevent. A build before this one has the row and offers it nothing.
    /// </remarks>
    private static Migration ArcGisProIsABuiltInAppV88 => Migration.Expand(
        new SchemaVersion(88),
        "ArcGIS Pro is a built-in OAuth app (ADR-076 condition 3).",
        """
        insert into oauth_app (client_id, title, redirect_uris, builtin)
        values ('arcgisprodesktop', 'ArcGIS Pro', array['urn:ietf:wg:oauth:2.0:oob'], true)
        on conflict (client_id) do nothing
        """);

    /// <summary>
    /// An item is a record of its own, and a service and a web map are each one kind of it — ADR-056, owner decision
    /// 2026-09-05 that the item is authoritative, built 2026-10-16 (ADR-101 condition 4).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One row answers who may see a thing, who owns it, where it is filed and how it is described.</b> Until this,
    /// <c>service</c> and <c>web_map</c> each carried an owner, a sharing scope, a content folder, a description, tags
    /// and delete protection, and each had its own table of group shares — ADR-056 §2's Alternative A, two loops where
    /// the third kind would make three. They move to <c>item</c> and <c>item_group</c>, and the service and the map
    /// keep only what is theirs: an address, faces and settings; a map document.
    /// </para>
    /// <para>
    /// <b>An item's id is its thing's id</b>, so no item address and no portal URL changes: a service's own uuid, and a
    /// web map's 32-hex id read as the uuid it already is. The reference to the thing is a column of its own as well,
    /// because it is what cascades: deleting a service or a map deletes its item, and every existing delete path stays
    /// as it is. An item with neither reference is the item that is not of anything — ADR-056 condition 2's kind.
    /// </para>
    /// <para>
    /// <b>A service's title starts as its name.</b> The name stays the service's address; the title is the item's, as
    /// a Portal item's title is not its service's name. Times stay with the thing that has them — a service's
    /// <c>updated_at</c> is written by a dozen settings — and an item of nothing will carry its own.
    /// </para>
    /// <para>
    /// <b>Contract, and it closes the rollback window at this version</b>, as migration 55 did: the columns it moves
    /// are dropped in the same step, since a build before this one reading the stale copies would show an old owner
    /// or scope — the wrong direction for a sharing rule to fail in.
    /// </para>
    /// </remarks>
    private static Migration AnItemIsItsOwnRecordV87 => Migration.Contract(
        new SchemaVersion(87),
        raisesMinimumReaderTo: new SchemaVersion(87),
        "An item is its own record: owner, sharing, folder, description, tags and protection move from services and web maps to it (ADR-056).",

        """
        create table item (
            id                 uuid        not null primary key,
            kind               text        not null,
            title              text        not null,
            snippet            text        null,
            description        text        null,
            tags               text[]      not null default '{}',
            owner_principal_id uuid        null references principal (id) on delete set null,
            sharing            text        not null default 'private',
            content_folder_id  uuid        null references content_folder (id) on delete restrict,
            delete_protected   boolean     not null default false,
            service_id         uuid        null unique references service (id) on delete cascade,
            web_map_id         text        null unique references web_map (id) on delete cascade,
            constraint item_kind_known check (kind in ('service', 'web map')),
            constraint item_title_present check (length(btrim(title)) > 0),
            constraint item_sharing_known check (sharing in ('private', 'group', 'organization', 'public')),
            constraint item_of_one_thing check (num_nonnulls(service_id, web_map_id) <= 1),
            constraint item_is_its_service check (service_id is null or service_id = id),
            constraint item_kind_matches check (
                (kind = 'service') = (service_id is not null) and (kind = 'web map') = (web_map_id is not null))
        )
        """,

        "create index item_by_owner on item (owner_principal_id)",

        """
        insert into item (id, kind, title, description, tags, owner_principal_id, sharing, content_folder_id,
                          delete_protected, service_id)
        select id, 'service', name, description, tags, owner_principal_id, sharing, content_folder_id,
               delete_protected, id
          from service
        """,

        """
        insert into item (id, kind, title, snippet, description, tags, owner_principal_id, sharing, content_folder_id,
                          delete_protected, web_map_id)
        select id::uuid, 'web map', title, snippet, description, tags, owner_principal_id, sharing, content_folder_id,
               delete_protected, id
          from web_map
        """,

        """
        create table item_group (
            group_id  uuid        not null references sharing_group (id) on delete cascade,
            item_id   uuid        not null references item (id) on delete cascade,
            shared_at timestamptz not null default now(),
            shared_by uuid        references principal (id) on delete set null,
            constraint item_group_pk primary key (group_id, item_id)
        )
        """,

        "create index item_group_by_item on item_group (item_id)",

        """
        insert into item_group (group_id, item_id, shared_at, shared_by)
        select group_id, service_id, shared_at, shared_by from sharing_group_item
        """,

        """
        insert into item_group (group_id, item_id, shared_at, shared_by)
        select group_id, map_id::uuid, shared_at, shared_by from sharing_group_map
        """,

        "drop table sharing_group_item",
        "drop table sharing_group_map",

        "alter table service drop column description",
        "alter table service drop column tags",
        "alter table service drop column owner_principal_id",
        "alter table service drop column sharing",
        "alter table service drop column content_folder_id",
        "alter table service drop column delete_protected",

        "alter table web_map drop column title",
        "alter table web_map drop column snippet",
        "alter table web_map drop column description",
        "alter table web_map drop column tags",
        "alter table web_map drop column owner_principal_id",
        "alter table web_map drop column sharing",
        "alter table web_map drop column content_folder_id",
        "alter table web_map drop column delete_protected")
        .Cautioning(
            "Nothing anybody can see changes: every service and web map keeps its owner, sharing, groups, folder, "
            + "description, tags and protection, now held by its item. A build older than this one cannot run against "
            + "the store afterwards — take a backup first, as for every contract.");

    /// <summary>
    /// The ArcGIS API for Python is a built-in OAuth app, as ArcGIS Field Maps is — owner decision 2026-10-15, Q-170.
    /// </summary>
    /// <remarks>
    /// <b>Expand.</b> One row. <c>GIS(url, username, password)</c> signs in through OAuth under the client id
    /// <c>pythonapi</c>, which it carries rather than registers, with the out-of-band redirect; an Enterprise portal
    /// knows it already. A build before this one has the row and never offers it anything it did not offer Field Maps.
    /// </remarks>
    private static Migration ThePythonApiIsABuiltInAppV86 => Migration.Expand(
        new SchemaVersion(86),
        "The ArcGIS API for Python is a built-in OAuth app (Q-170).",
        """
        insert into oauth_app (client_id, title, redirect_uris, builtin)
        values ('pythonapi', 'ArcGIS API for Python', array['urn:ietf:wg:oauth:2.0:oob'], true)
        on conflict (client_id) do nothing
        """);

    /// <summary>
    /// A service states its credits — the copyright and attribution its data asks for, ArcGIS's <c>copyrightText</c>
    /// and Portal's <c>accessInformation</c>, which every client shows in its attribution.
    /// </summary>
    /// <remarks><b>Expand.</b> A nullable column; null is the empty text every service had. A build before this one
    /// never reads it.</remarks>
    private static Migration AServiceStatesItsCreditsV85 => Migration.Expand(
        new SchemaVersion(85),
        "A service states its credits, shown in every client's attribution.",
        "alter table service add column if not exists copyright_text text");

    /// <summary>
    /// An image service may be an elevation surface — ADR-182: its owner says so, and it is then served as ArcGIS serves
    /// one, LERC tiles in the Web Mercator scheme, which a 3D scene takes as its ground.
    /// </summary>
    /// <remarks><b>Expand.</b> A column with a default; a build before this one never reads it.</remarks>
    private static Migration AnImageMayBeAnElevationSurfaceV84 => Migration.Expand(
        new SchemaVersion(84),
        "An image service may be an elevation surface (ADR-182).",
        "alter table coverage add column if not exists elevation boolean not null default false");

    /// <summary>
    /// The rows of a service's layers may be exported as a file — a GeoPackage, a Shapefile, a workbook and the
    /// rest — as a job — ADR-106.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A fifth job kind and one table beside the job, as migration 64 did it for tile packages.</b> What a feature
    /// export has that the job row has no column for is a file on disk: its format, the layers it holds, how many rows
    /// it has read, its size, the random token that names it and makes its address unguessable, the name a download is
    /// saved under, and when it expires. There is no cursor, because an export restarts from the first row rather than
    /// resuming (ADR-106 §5.1): a half-written GeoPackage has none worth keeping.
    /// </para>
    /// <para>
    /// <b>No column on <c>service</c>.</b> Who may export is <c>Extract</c>, which already lives in
    /// <c>capability_ceiling</c> and <c>editing_offered</c> (migration 66); a second setting would be a second place
    /// to forget.
    /// </para>
    /// <para>
    /// <b>The budget is the tile exports', so nothing here holds one.</b> A feature export's <c>estimated_bytes</c>
    /// while it runs and its <c>bytes</c> once written are summed with <c>tile_export</c>'s in one query, under one
    /// advisory lock, so a package and a GeoPackage compete for the same disk and neither can take the other's
    /// (ADR-106 §5.4).
    /// </para>
    /// <para>
    /// <b>The token is unique and is 32 hexadecimal characters, checked here</b> as well as where it is made, for
    /// migration 64's reason: no other writer can store one that is a path.
    /// </para>
    /// <para><b>Expand.</b> A wider check constraint and a new table. A build before this one reads a job of the new
    /// kind as a kind it does not know and refuses the listing that holds it — migration 61's and 64's consequence,
    /// again — and never reads the table.</para>
    /// </remarks>
    /// <summary>
    /// A web map may be protected from deletion, as a service may be (ADR-102 condition 2) — the ArcGIS review's second
    /// pass found maps the one item kind without it.
    /// </summary>
    /// <summary>
    /// A layer may carry a title, which the OGC faces show in place of the one they compose — ADR-179.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>What a person reads, beside what a client asks for.</b> A layer's name is its identifier in every face's
    /// address; a title is free text a publisher chooses — "Parcels, 2026" rather than <c>parcels_2026</c> — and WMS,
    /// WFS and OGC API Features each composed one from the service's and the layer's names. OGC's WMS 1.1 suite finds
    /// its standard dataset by title alone (<c>cite:Lakes</c>), which is how the column came to be wanted.
    /// </para>
    /// <para><b>Expand.</b> A nullable column with a check; null is the composed title every layer had. The minimum reader
    /// does not move.</para>
    /// </remarks>
    private static Migration ALayerMayCarryATitleV83 => Migration.Expand(
        new SchemaVersion(83),
        "A layer may carry a title, shown by the OGC faces in place of the composed one (ADR-179).",
        "alter table layer add column if not exists title text",
        "alter table layer drop constraint if exists layer_title_is_text",
        """
        alter table layer add constraint layer_title_is_text
          check (title is null or (length(btrim(title)) between 1 and 256))
        """);

    /// <summary>
    /// A service states its INSPIRE settings — ADR-172, ArcGIS's INSPIRE View and Download service extensions.
    /// </summary>
    /// <remarks><b>Expand.</b> A nullable column; null is not an INSPIRE service, which is what every service was.</remarks>
    private static Migration AServiceStatesItsInspireSettingsV82 => Migration.Expand(
        new SchemaVersion(82),
        "A service states its INSPIRE settings: its metadata record, language and data set (ADR-172).",
        "alter table service add column if not exists ogc_inspire text");

    /// <summary>
    /// An image service's WCS face may be turned off as its others are — ADR-170, WCS joins the faces ADR-166 lists.
    /// </summary>
    /// <remarks><b>Expand.</b> The check widens; every value it allowed before it still allows.</remarks>
    private static Migration AnImageServiceTurnsWcsOffV81 => Migration.Expand(
        new SchemaVersion(81),
        "An image service's WCS face may be turned off (ADR-170).",
        "alter table service drop constraint if exists service_ogc_off_known",
        """
        alter table service add constraint service_ogc_off_known
          check (ogc_off <@ array['WMS','WFS','OGCFeatures','WMTS','KML','WCS']::text[])
        """);

    /// <summary>
    /// A service states its OGC fees and access constraints — ADR-167, ArcGIS Manager's per-service OGC properties.
    /// </summary>
    /// <remarks><b>Expand.</b> Two nullable columns; null is none stated, which is what every service said before.</remarks>
    private static Migration AServiceStatesItsOgcTermsV80 => Migration.Expand(
        new SchemaVersion(80),
        "A service states its OGC fees and access constraints (ADR-167).",
        "alter table service add column if not exists ogc_fees text",
        "alter table service add column if not exists ogc_access_constraints text");

    /// <summary>
    /// A service's OGC faces may be turned off one by one — ADR-166, as ArcGIS Manager turns WMS, WFS and KML off per
    /// service: the faces its owner turned off.
    /// </summary>
    /// <remarks><b>Expand.</b> Empty by default, every face on, which is what every service did before it.</remarks>
    private static Migration AServiceTurnsOgcOffV79 => Migration.Expand(
        new SchemaVersion(79),
        "A service's OGC faces may be turned off one by one (ADR-166).",
        "alter table service add column if not exists ogc_off text[] not null default '{}'",
        """
        alter table service add constraint service_ogc_off_known
          check (ogc_off <@ array['WMS','WFS','OGCFeatures','WMTS','KML']::text[])
        """);

    /// <summary>
    /// A classified image names its classes — ADR-154, ArcGIS's raster attribute table: each value's class name and
    /// colour, set by its owner in Studio.
    /// </summary>
    /// <remarks><b>Expand.</b> A nullable column; a build before this one never reads it.</remarks>
    private static Migration AClassifiedImageNamesItsClassesV78 => Migration.Expand(
        new SchemaVersion(78),
        "A classified image names its classes: a value's class name and colour (ADR-154).",
        "alter table coverage add column if not exists classes jsonb");

    /// <summary>
    /// A mosaic's images are a catalog — ADR-152, ArcGIS's: each keeps an object id of its own when others are added and
    /// removed, its name, and when it was taken (ADR-153).
    /// </summary>
    /// <remarks><b>Expand.</b> A nullable column; a build before this one never reads it, and a coverage without it lists
    /// its files in order, numbered from one.</remarks>
    private static Migration AMosaicHasACatalogV77 => Migration.Expand(
        new SchemaVersion(77),
        "A mosaic's images are a catalog: an object id, a name and when each was taken (ADR-152, ADR-153).",
        "alter table coverage add column if not exists images jsonb");

    /// <summary>
    /// An image service may offer its file to everyone it is shared with — ADR-148, ArcGIS's <c>Download</c> capability;
    /// off by default, when only whoever manages it may take the file.
    /// </summary>
    /// <remarks><b>Expand.</b> A column with a default; a build before this one never reads it.</remarks>
    private static Migration AnImageMayBeDownloadedV76 => Migration.Expand(
        new SchemaVersion(76),
        "An image service may offer its file to everyone it is shared with (ADR-148).",
        "alter table coverage add column if not exists download boolean not null default false");

    /// <summary>
    /// A service counts the requests it answers, a row a day — ADR-135, Portal's item usage, so an administrator can
    /// find what nobody uses.
    /// </summary>
    /// <remarks><b>Expand.</b> A new table; a build before this one never reads it.</remarks>
    private static Migration AServiceCountsItsUseV75 => Migration.Expand(
        new SchemaVersion(75),
        "A service counts the requests it answers, a row a day (ADR-135).",

        // <b>A row a service a day, summed rather than a row a request</b>: a thousand services over a year is a few
        // hundred thousand rows, where a log of requests would be the server's whole traffic. Written by the host in
        // batches, not on the request path.
        """
        create table if not exists service_usage (
            service_id uuid not null references service(id) on delete cascade,
            day date not null,
            requests bigint not null default 0,
            primary key (service_id, day)
        )
        """);

    /// <summary>
    /// A web map has a description and a picture — ADR-119: Portal's item description beside its summary, and the
    /// thumbnail the Map Viewer draws of the map when it is saved, kept as the PNG it sent.
    /// </summary>
    private static Migration AWebMapHasADescriptionAndAPictureV74 => Migration.Expand(
        new SchemaVersion(74),
        "A web map has a description and a picture (ADR-119).",

        "alter table web_map add column if not exists description text null",

        "alter table web_map add column if not exists thumbnail bytea null");

    /// <summary>
    /// A layer may let its editors update and delete only the features they added — ADR-115, Portal's
    /// ownership-based access control. Per layer, as Portal's is; the owner and administrators are not bound by it.
    /// </summary>
    private static Migration AnEditorMayChangeOnlyTheirOwnV73 => Migration.Expand(
        new SchemaVersion(73),
        "A layer may let editors change only the features they added (ADR-115).",

        "alter table layer add column if not exists edit_own_only boolean not null default false");

    /// <summary>
    /// A member's content has folders — ADR-114: Portal's folders in My content, which are the member's own and are in
    /// no URL. The folder in <c>service.folder</c> is the other kind, part of the service's address, and is untouched.
    /// </summary>
    /// <remarks>
    /// <b><c>on delete restrict</c></b>, because a folder is deleted only empty (ADR-114 §5.2): the store turns the
    /// violation into the refusal, so no delete of a folder can take an item with it.
    /// </remarks>
    private static Migration AMembersContentHasFoldersV72 => Migration.Expand(
        new SchemaVersion(72),
        "A member's content has folders (ADR-114).",

        """
        create table if not exists content_folder (
          id                 uuid primary key,
          owner_principal_id uuid not null references principal(id) on delete cascade,
          title              text not null check (length(btrim(title)) between 1 and 128),
          created_at         timestamptz not null default now()
        )
        """,

        "create unique index if not exists content_folder_title on content_folder (owner_principal_id, lower(title))",

        "alter table service add column if not exists content_folder_id uuid null references content_folder(id) on delete restrict",

        "alter table web_map add column if not exists content_folder_id uuid null references content_folder(id) on delete restrict");

    /// <summary>
    /// A hosted service may be a view of another — ADR-113: the source it reads through, and each view layer's filter
    /// as it was written. The rows are the source's, read through a PostgreSQL view the host makes; the catalogue keeps
    /// only which service is whose and what the filter said.
    /// </summary>
    /// <remarks>
    /// <b><c>on delete restrict</c></b>, because a source deleted from under its views would leave services reading
    /// PostgreSQL views over a table that is gone. The host refuses first and names the views; this is the floor.
    /// </remarks>
    private static Migration AServiceMayBeAViewOfAnotherV71 => Migration.Expand(
        new SchemaVersion(71),
        "A hosted service may be a view of another (ADR-113).",

        "alter table service add column if not exists view_of uuid null references service(id) on delete restrict",

        "create index if not exists service_view_of on service (view_of) where view_of is not null",

        "alter table layer add column if not exists view_definition text null");

    /// <summary>
    /// An item carries tags — ADR-111: a service and a web map, the words Portal finds an item by.
    /// </summary>
    private static Migration AnItemCarriesTagsV70 => Migration.Expand(
        new SchemaVersion(70),
        "A service and a web map carry tags (ADR-111).",

        "alter table service add column if not exists tags text[] not null default '{}'",

        "alter table web_map add column if not exists tags text[] not null default '{}'");

    private static Migration AWebMapMayBeProtectedFromDeletionV69 => Migration.Expand(
        new SchemaVersion(69),
        "A web map may be protected from deletion.",

        "alter table web_map add column if not exists delete_protected boolean not null default false");

    private static Migration ALayersRowsMayBeExportedAsAFileV68 => Migration.Expand(
        new SchemaVersion(68),
        "The rows of a service's layers may be exported as a file, as a job (ADR-106).",

        "alter table job drop constraint if exists job_kind_known",

        """
        alter table job add constraint job_kind_known
          check (kind in ('geodatabase.inspect', 'geodatabase.import', 'tile.seed', 'tile.export', 'feature.export'))
        """,

        """
        create table if not exists feature_export (
            job_id          uuid        not null primary key references job (id) on delete cascade,
            service_id      uuid        not null references service (id) on delete cascade,
            format          text        not null,
            layers          integer[]   not null,
            rows_total      bigint      not null,
            rows_written    bigint      not null default 0,
            phase           text        not null default 'reading',
            estimated_bytes bigint      not null,
            bytes           bigint      null,
            token           char(32)    not null,
            file_name       text        not null,
            expires_at      timestamptz null,
            removed_at      timestamptz null,
            constraint feature_export_format_known
              check (format in ('gpkg', 'shapefile', 'xlsx', 'fgdb', 'kml', 'csv', 'geojson', 'esrijson')),
            constraint feature_export_phase_known check (phase in ('reading', 'writing')),
            constraint feature_export_layers_named check (cardinality(layers) >= 1),
            constraint feature_export_counts check (rows_total >= 0 and rows_written >= 0),
            constraint feature_export_sizes check (estimated_bytes >= 0 and (bytes is null or bytes >= 0)),
            constraint feature_export_token_is_a_name check (token ~ '^[0-9a-f]{32}$')
        )
        """,

        "create unique index if not exists feature_export_token on feature_export (token)",
        "create index if not exists feature_export_by_service on feature_export (service_id)");

    /// <summary>
    /// A layer's tiles may be served past their lifetime while the source cannot build them, for as long as the
    /// layer says; and a service may hold at most so many megabytes of the tile cache — ADR-010 §3 and §5.1a,
    /// owner decisions of 2026-09-29.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two nullable columns, and null is what every existing row means today.</b> <c>layer.stale_seconds</c>
    /// null is the server's own limit (<c>Graticula:TileStaleIfErrorHours</c>, 24 hours); zero is <em>never
    /// stale</em>, which is why it is a number and not a flag. <c>service.tile_cache_quota_mb</c> null is no quota:
    /// only the cache's budget applies, as before. Nothing is backfilled.
    /// </para>
    /// <para>
    /// <b>On the layer and on the service, because that is where each decision is taken.</b> How stale a picture
    /// may be is the same kind of fact as how long it stays fresh, and that is already the layer's
    /// (<c>cache_seconds</c>, migration 13); how much of the disk a map may hold is the service's, because a tile
    /// and a seed are.
    /// </para>
    /// <para>
    /// <b>Megabytes, not bytes</b>, as the budget is configured (<c>Graticula:TileCacheBudgetMB</c>): nobody sets a
    /// quota to the byte, and an integer of megabytes reaches two petabytes.
    /// </para>
    /// <para>
    /// <b>Rollback.</b> A build before this one never reads either column: it serves no tile stale, as it never
    /// did, and applies no quota. Nothing written here has to be undone.
    /// </para>
    /// <para><b>Expand.</b> Two nullable columns with checks; the minimum reader does not move.</para>
    /// </remarks>
    private static Migration ATileMayBeServedStaleAndAServiceHaveAQuotaV65 => Migration.Expand(
        new SchemaVersion(65),
        "A layer's tiles may be served stale during a source outage, and a service may have a tile cache quota (ADR-010).",

        "alter table layer add column if not exists stale_seconds integer",

        "alter table layer drop constraint if exists layer_stale_seconds_not_negative",

        """
        alter table layer add constraint layer_stale_seconds_not_negative
          check (stale_seconds is null or stale_seconds >= 0)
        """,

        "alter table service add column if not exists tile_cache_quota_mb integer",

        "alter table service drop constraint if exists service_tile_cache_quota_positive",

        """
        alter table service add constraint service_tile_cache_quota_positive
          check (tile_cache_quota_mb is null or tile_cache_quota_mb > 0)
        """);

    /// <summary>
    /// An item's owner chooses which edits it offers, inside the administrator's ceiling, and may protect it from
    /// deletion — ADR-102 conditions 1 and 2, owner decision 2026-10-01.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b><c>editing_offered</c> is the owner's choice; <c>capability_ceiling</c> stays the administrator's.</b> What is
    /// served is the two together: the ceiling (every operation when it is null) narrowed to Query and the operations
    /// the owner offers. Null means the owner has not chosen, which serves what it served before, so nothing changes
    /// for a service that exists.
    /// </para>
    /// <para>
    /// <b><c>delete_protected</c> is false for every service, existing or new</b>: the API's delete kept its answer for
    /// every caller that uses it, and protection is what an owner turns on — Portal's default. INFERRED, ADR-102 §10.
    /// </para>
    /// <para><b>Rollback.</b> A build before this one reads neither column: it serves the ceiling alone and deletes
    /// what an administrator asks it to, as it did.</para>
    /// <para><b>Expand.</b> Two columns and a check; the minimum reader does not move.</para>
    /// </remarks>
    /// <summary>
    /// A web map may be shared with groups — ADR-079 condition 4, the ArcGIS review's second pass.
    /// </summary>
    /// <remarks>
    /// <b>A table beside <c>sharing_group_item</c> rather than a second column in it.</b> That table's key is
    /// (group, service) and its service column is not null; a map's id is text and a service's a uuid, so a nullable
    /// pair of columns with a check that exactly one is set would be two tables folded into one. The scope
    /// <c>group</c> joins the three a map could have, as it did for services.
    /// </remarks>
    private static Migration AWebMapIsSharedWithGroupsV67 => Migration.Expand(
        new SchemaVersion(67),
        "A web map may be shared with groups (ADR-079 condition 4).",

        "alter table web_map drop constraint if exists web_map_sharing_known",

        "alter table web_map add constraint web_map_sharing_known check (sharing in ('private', 'group', 'organization', 'public'))",

        """
        create table if not exists sharing_group_map (
            group_id  uuid        not null references sharing_group (id) on delete cascade,
            map_id    text        not null references web_map (id) on delete cascade,
            shared_at timestamptz not null default now(),
            shared_by uuid        references principal (id) on delete set null,
            constraint sharing_group_map_pk primary key (group_id, map_id)
        )
        """,

        "create index if not exists sharing_group_map_by_map on sharing_group_map (map_id)");

    private static Migration OwnersChooseEditingAndProtectDeletionV66 => Migration.Expand(
        new SchemaVersion(66),
        "An item's owner chooses the edits it offers inside the administrator's ceiling, and may protect it from deletion (ADR-102).",

        "alter table service add column if not exists editing_offered text[]",

        "alter table service drop constraint if exists service_editing_offered_known",

        """
        alter table service add constraint service_editing_offered_known check (
          editing_offered is null
          or editing_offered <@ array['Create','Update','Delete','Extract']::text[])
        """,

        "alter table service add column if not exists delete_protected boolean not null default false");

    /// <summary>
    /// A vector tile service's tiles may be exported as a package — a VTPK or a PMTiles archive — ADR-098.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A fourth job kind, and one table beside the job, for migration 61's reason.</b> What an export has that the
    /// job row has no column for is a package on disk: its format, its levels and area, its size, the random token
    /// that names the file and makes its address unguessable, and when it expires. The walk's progress is two
    /// counts rather than a row per level, because an export restarts from the beginning rather than resuming
    /// (ADR-098 §5.4), so there is no cursor worth keeping.
    /// </para>
    /// <para>
    /// <b>Three columns on the service for the policy</b> — whether <c>exportTiles</c> is offered, whether an
    /// anonymous caller may use it, and the most tiles one export may hold. <b>Off for every service that exists</b>:
    /// the default is false and nothing is backfilled, so every service document goes on saying
    /// <c>exportTilesAllowed: false</c> until somebody turns it on.
    /// </para>
    /// <para>
    /// <b>The token is unique and is 32 hexadecimal characters, checked here</b> as well as where it is made, so no
    /// other writer can store one that is a path.
    /// </para>
    /// <para><b>Expand.</b> A wider check constraint, three columns with defaults and a new table. A build before this
    /// one reads a job of the new kind as a kind it does not know and refuses the listing that holds it — migration
    /// 61's consequence, again — and never reads the new columns.</para>
    /// </remarks>
    private static Migration AServiceMayBeExportedAsATilePackageV64 => Migration.Expand(
        new SchemaVersion(64),
        "A vector tile service's tiles may be exported as a VTPK or PMTiles package, as a job (ADR-098).",

        "alter table job drop constraint if exists job_kind_known",

        """
        alter table job add constraint job_kind_known
          check (kind in ('geodatabase.inspect', 'geodatabase.import', 'tile.seed', 'tile.export'))
        """,

        "alter table service add column if not exists export_tiles_allowed boolean not null default false",
        "alter table service add column if not exists export_tiles_anonymous boolean not null default false",
        "alter table service add column if not exists max_export_tiles integer",

        "alter table service drop constraint if exists service_max_export_tiles_positive",

        """
        alter table service add constraint service_max_export_tiles_positive
          check (max_export_tiles is null or max_export_tiles > 0)
        """,

        """
        create table if not exists tile_export (
            job_id          uuid             not null primary key references job (id) on delete cascade,
            service_id      uuid             not null references service (id) on delete cascade,
            format          text             not null,
            levels          smallint[]       not null,
            min_x           double precision not null,
            min_y           double precision not null,
            max_x           double precision not null,
            max_y           double precision not null,
            whole           boolean          not null,
            total           bigint           not null,
            done            bigint           not null default 0,
            stored          bigint           not null default 0,
            estimated_bytes bigint           not null,
            bytes           bigint           null,
            token           text             not null,
            scheme          text             not null,
            origin          text             not null,
            expires_at      timestamptz      null,
            removed_at      timestamptz      null,
            paused_until    timestamptz      null,
            paused_because  text             null,
            constraint tile_export_format_known check (format in ('vtpk', 'pmtiles')),
            constraint tile_export_origin_known check (origin in ('admin', 'arcgis')),
            constraint tile_export_levels_known
              check (cardinality(levels) between 1 and 31 and 0 <= all (levels) and 30 >= all (levels)),
            constraint tile_export_area_ordered check (min_x <= max_x and min_y <= max_y),
            constraint tile_export_counts check (total >= 0 and done between 0 and total and stored between 0 and done),
            constraint tile_export_sizes check (estimated_bytes >= 0 and (bytes is null or bytes >= 0)),
            constraint tile_export_token_is_a_name check (token ~ '^[0-9a-f]{32}$')
        )
        """,

        "create unique index if not exists tile_export_token on tile_export (token)",
        "create index if not exists tile_export_by_service on tile_export (service_id)");

    /// <summary>
    /// A vector tile service may be cut on a grid in another reference — ADR-096.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>One nullable column on the service, and null is Web Mercator.</b> Every service that exists is
    /// null, so every one is tiled exactly as before, and nothing is backfilled. The grid is stored whole —
    /// reference, origin, resolutions — rather than as a built-in's name, so a later build that changed a
    /// built-in's numbers would not move a service already set to it (<c>VectorTileScheme.ToJson</c>).
    /// </para>
    /// <para>
    /// <b>Beside the service, not in its own table.</b> A service has one grid; a table would be a join
    /// on every read of the catalogue for a fact that is almost always absent.
    /// </para>
    /// <para>
    /// <b>Rollback.</b> A build before this one never reads the column, so it serves every service —
    /// those set to another scheme included — in Web Mercator, as it always did: correct Mercator tiles
    /// under the Mercator keys it always used, which the other grid's keys never collide with (the grid is
    /// in their fingerprint). A client that had loaded the other grid's <c>tileInfo</c> draws nothing until
    /// it reloads the service document. Nothing written here has to be undone to roll back.
    /// </para>
    /// <para><b>Expand.</b> A new nullable column with a bound on its size and a check that it is an
    /// object. Nothing existing is read differently; the minimum reader does not move.</para>
    /// </remarks>
    private static Migration AServiceMayBeTiledInAnotherReferenceV63 => Migration.Expand(
        new SchemaVersion(63),
        "A vector tile service may be cut on a grid in another reference; null is Web Mercator (ADR-096).",

        "alter table service add column if not exists tiling_scheme jsonb",

        "alter table service drop constraint if exists service_tiling_scheme_is_an_object",

        """
        alter table service add constraint service_tiling_scheme_is_an_object
          check (tiling_scheme is null
                 or (jsonb_typeof(tiling_scheme) = 'object' and length(tiling_scheme::text) <= 8192))
        """);

    /// <summary>
    /// A vector tile service may carry several named styles, one of them the default — ADR-094.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The default stays in <c>service.style</c>, and the others go beside it.</b> The owner asked
    /// for light and dark on one service; ADR-028 condition 2 had asked for it since the first style
    /// was stored. Moving every style into the new table would be the tidier shape, and it would leave
    /// a build before this one reading a <c>service.style</c> nobody writes any more: after a rollback
    /// its <c>root.json</c> would serve the generated style for every service that had one. Kept where
    /// it is, the column goes on meaning exactly what it meant — <em>the style
    /// <c>resources/styles/root.json</c> serves</em> — and an older build reads and writes it correctly
    /// without knowing any other style exists. Making another style the default swaps the two
    /// documents in one transaction, so the column always holds the default.
    /// </para>
    /// <para>
    /// <b><c>service.style_name</c> is the default's name</b>, null for one stored through the old
    /// <c>/style</c> route — which the reader calls <c>default</c>. An older build that clears the style
    /// leaves the name behind; the reader ignores a name without a style, so that is harmless.
    /// </para>
    /// <para>
    /// <b>No <c>is_default</c> flag.</b> Which style is the default is <em>where</em> it is stored, so
    /// two defaults, or none while the column holds one, cannot be written.
    /// </para>
    /// <para>
    /// <b>Names are unique per service without case</b>, by the index, and the name rule is the
    /// validator's (<c>StyleNames</c>) stated again where a second writer cannot pass it. That a
    /// non-default style does not take the default's name is kept by the writer, under a lock on the
    /// service row, because a constraint cannot see across the two tables.
    /// </para>
    /// <para>
    /// <b>The allowed external origins (ADR-094's second half) need no table.</b> They are one named
    /// value in <c>server_setting</c>, which migration 54 made for exactly this: a server-wide setting
    /// an operator changes from the console arriving without a migration.
    /// </para>
    /// <para><b>Expand.</b> A new column nobody before this reads, and a new table. Nothing existing is
    /// read differently; the minimum reader does not move.</para>
    /// </remarks>
    private static Migration AServiceMayCarrySeveralStylesV62 => Migration.Expand(
        new SchemaVersion(62),
        "A vector tile service may carry several named styles, one of them the default (ADR-094).",

        "alter table service add column if not exists style_name text",

        "alter table service drop constraint if exists service_default_style_name_is_a_name",

        """
        alter table service add constraint service_default_style_name_is_a_name
          check (style_name is null
                 or (style_name ~ '^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$' and lower(style_name) <> 'root'))
        """,

        """
        create table if not exists service_style (
            service_id uuid        not null references service (id) on delete cascade,
            name       text        not null,
            style      text        not null,
            updated_at timestamptz not null default now(),
            constraint service_style_name_rule
              check (name ~ '^[A-Za-z0-9][A-Za-z0-9_-]{0,39}$' and lower(name) <> 'root'),
            constraint service_style_document_is_bounded check (length(style) <= 1048576)
        )
        """,

        "create unique index if not exists service_style_name_ci on service_style (service_id, lower(name))");

    /// <summary>
    /// A vector tile service's cache may be filled ahead of its callers, as a job — ADR-093.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A third job kind, and two tables beside the job rather than more columns on it.</b>
    /// ADR-011 condition 4 keeps payloads out of the job table, and a seed's progress is a row per
    /// level — a cursor and five counts each — which is neither a payload nor something the job
    /// table has a column for. <c>job.progress</c> still carries the percentage every job carries.
    /// </para>
    /// <para>
    /// <b>The service, not a layer.</b> A tile carries every layer of its service, so a seed of one
    /// layer would build the others anyway; the service is the unit a seed is asked for and the
    /// unit two seeds are refused for running at once — which the start does under an advisory lock
    /// on the service rather than a constraint, because *running* is the job's status and lives in
    /// the other table.
    /// </para>
    /// <para>
    /// <b>The area is kept in Web Mercator</b>, the only reference tiles are cut in, so a resumed
    /// seed walks exactly the rectangles the first run counted. <b>Deleted with the job</b>, and
    /// with the service: a seed of a service that no longer exists has nothing to resume.
    /// </para>
    /// <para><b>Expand.</b> A wider check constraint and two new tables. A build before this one
    /// reads a job of the new kind as a kind it does not know and refuses the listing that holds it,
    /// which is what migration 29 did to a build before it for the same reason; nothing it wrote is
    /// changed.</para>
    /// </remarks>
    private static Migration ATileCacheMayBeSeededV61 => Migration.Expand(
        new SchemaVersion(61),
        "A vector tile service's cache may be seeded ahead of its callers, as a job (ADR-093).",

        """
        alter table job drop constraint if exists job_kind_known
        """,

        """
        alter table job add constraint job_kind_known
          check (kind in ('geodatabase.inspect', 'geodatabase.import', 'tile.seed'))
        """,

        """
        create table if not exists tile_seed (
            job_id         uuid             not null primary key references job (id) on delete cascade,
            service_id     uuid             not null references service (id) on delete cascade,
            min_zoom       smallint         not null,
            max_zoom       smallint         not null,
            min_x          double precision not null,
            min_y          double precision not null,
            max_x          double precision not null,
            max_y          double precision not null,
            whole          boolean          not null,
            concurrency    smallint         not null,
            total          bigint           not null,
            paused_until   timestamptz      null,
            paused_because text             null,
            constraint tile_seed_levels_known
              check (min_zoom between 0 and 22 and max_zoom between min_zoom and 22),
            constraint tile_seed_area_ordered check (min_x <= max_x and min_y <= max_y),
            constraint tile_seed_concurrency_positive check (concurrency >= 1),
            constraint tile_seed_total_counted check (total >= 0)
        )
        """,

        "create index if not exists tile_seed_by_service on tile_seed (service_id)",

        """
        create table if not exists tile_seed_level (
            job_id      uuid        not null references tile_seed (job_id) on delete cascade,
            zoom        smallint    not null,
            total       bigint      not null,
            done        bigint      not null default 0,
            built       bigint      not null default 0,
            present     bigint      not null default 0,
            empty       bigint      not null default 0,
            failed      bigint      not null default 0,
            skipped     bigint      not null default 0,
            started_at  timestamptz null,
            finished_at timestamptz null,
            primary key (job_id, zoom),
            constraint tile_seed_level_cursor_inside check (done between 0 and total),
            constraint tile_seed_level_counts_add_up
              check (built + present + empty + failed + skipped = done)
        )
        """);

    /// <summary>
    /// A vector tile service's sprite sheet, uploaded by its publisher — ADR-092.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Its own table, not two columns on <c>service</c>.</b> The service row is read on every
    /// request any face answers, and the style already rides it; an eight-megabyte picture there would
    /// be carried by every catalogue read to be used by one route. Here it is read only by the sprite
    /// routes, and the image bytes only by the one that serves the image.
    /// </para>
    /// <para>
    /// <b>One row per pixel ratio, 1 and 2</b>, because those are the two sheets a MapLibre client asks
    /// for — <c>sprite</c> and <c>sprite@2x</c>. The index is text for the reason the style is:
    /// it is a document somebody made and will diff against their own copy.
    /// </para>
    /// <para>
    /// <b>The bounds are the validator's, stated again where a second writer cannot pass them</b> —
    /// a megabyte of index and eight of image, the pattern migration 14 set for the style.
    /// </para>
    /// <para><b>Expand.</b> A new table; nothing existing is read differently, and a service with no row
    /// here serves the empty sheet it always has.</para>
    /// </remarks>
    private static Migration AServiceMayCarryASpriteSheetV60 => Migration.Expand(
        new SchemaVersion(60),
        "A vector tile service may carry an uploaded sprite sheet, at pixel ratio 1 and 2 (ADR-092).",

        """
        create table if not exists service_sprite (
            service_id  uuid        not null references service (id) on delete cascade,
            pixel_ratio smallint    not null,
            index_json  text        not null,
            image       bytea       not null,
            updated_at  timestamptz not null default now(),
            primary key (service_id, pixel_ratio),
            constraint service_sprite_ratio_known check (pixel_ratio in (1, 2)),
            constraint service_sprite_index_is_bounded check (length(index_json) <= 1048576),
            constraint service_sprite_image_is_bounded check (octet_length(image) <= 8388608)
        )
        """);

    /// <summary>
    /// A server's own settings, and a service's page size as one number — V-70.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The owner's decision of 2026-09-23 (ADR-084):</b> a query that names no page size answers the
    /// page size, the document says that same number, it is 1000 unless changed, a service may change its
    /// own, and the server's is changed from a settings screen rather than a configuration file. The third
    /// ArcGIS review found a layer document saying <c>maxRecordCount</c> 50000 over a query answering 1000,
    /// and a script paging by the document skipping rows.
    /// </para>
    /// <para>
    /// <b><c>server_setting</c> is a table of named values</b>, because the page size is the first thing an
    /// operator sets for the whole server from the console and will not be the last; a row per setting is
    /// what lets the next one arrive without a migration.
    /// </para>
    /// <para>
    /// <b>The fold keeps what a service answered.</b> A service that set only its default page answered that
    /// many rows to a query naming none; it becomes its page size, so it still does. A service that set both
    /// keeps its maximum, which is what its document already said. <c>default_record_count</c> is read by
    /// nothing after this and is dropped by a later contract, so a server built before this one can still
    /// start against the store — the rollback window stays open for one release.
    /// </para>
    /// </remarks>
    private static Migration ThePageSizeIsOneNumberV54 => Migration.Expand(
        new SchemaVersion(54),
        "Server settings, and a service's page size as one number (V-70).",

        """
        create table if not exists server_setting (
            name       text        not null primary key,
            value      text        not null,
            changed_at timestamptz not null default now(),
            changed_by uuid        null references principal (id) on delete set null,
            constraint server_setting_name_not_blank check (length(btrim(name)) > 0)
        )
        """,

        """
        update service
           set max_record_count = default_record_count
         where default_record_count is not null
           and max_record_count is null
        """,

        // Emptied once folded, so migration 17's check — the default no larger than the maximum —
        // cannot refuse a later, smaller page size over a number nothing reads.
        "update service set default_record_count = null where default_record_count is not null")
        .Cautioning(
            "A service that set only a default page size takes it as its page size, which now also bounds "
            + "a query that asks for more. A service that set both keeps its maximum. What a query naming "
            + "no page size gets is unchanged for the first; for the second it becomes the maximum, which "
            + "is the number the service's document already gave.");

    /// <summary>
    /// The default page size migration 54 emptied is dropped — ADR-084 condition 2.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two releases after the fold, as condition 2 asked.</b> Migration 54 folded a service's default page into its
    /// page size, emptied <c>default_record_count</c>, and left it so a build before 54 could still start against a
    /// store 54 migrated. Nothing has read it since; <c>DeadColumnsStayDeadTests</c> says so for the source, and the
    /// showcase has run migrations 55 to 58 on top.
    /// </para>
    /// <para>
    /// <b>The minimum reader stays 55.</b> The column needs one of 54 — the first build that does not read it — and
    /// migration 55 already raised it past that; a contract names the reader it needs and does not lower one.
    /// </para>
    /// <para>
    /// <b>Migration 17's check named the column</b>, so it is replaced by the half that is left: a page size, when a
    /// service sets one, is positive.
    /// </para>
    /// </remarks>
    private static Migration TheDefaultPageSizeGoesV59 => Migration.Contract(
        new SchemaVersion(59),
        raisesMinimumReaderTo: new SchemaVersion(55),
        "The emptied default page size is dropped; a service's page size is its one number (ADR-084).",

        "alter table service drop constraint if exists service_record_counts_sane",
        "alter table service add constraint service_record_counts_sane check (max_record_count is null or max_record_count > 0)",
        "alter table service drop column if exists default_record_count")
        .Cautioning(
            "Drops a column migration 54 emptied and nothing has read since. No service's page size changes.");

    /// <summary>
    /// Sign-in through a SAML 2.0 identity provider — ADR-090.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>By owner decision, 2026-09-24:</b> SAML after LDAP; its signatures checked by an established library behind
    /// this server's own code; a sign-in only ever started here, never one a provider sends unasked; and the
    /// provider's metadata read from its URL and refreshed daily, or uploaded where the server cannot reach it.
    /// </para>
    /// <para>
    /// <b>A provider is a row of <c>identity_provider</c></b> whose issuer is its metadata URL, or its entity id when
    /// the metadata was uploaded, and whose client id is this server's entity id there. The metadata itself is in
    /// <c>saml</c>, so every node reads the same certificates without asking the provider.
    /// </para>
    /// <para>
    /// <b><c>saml_assertion_used</c> is what makes an assertion single-use across nodes</b>. The library's own replay
    /// check is held in one process's memory; an assertion somebody captured would sign in again at the next node.
    /// A row lives until the assertion would have expired anyway.
    /// </para>
    /// </remarks>
    private static Migration SamlSignInV58 => Migration.Expand(
        new SchemaVersion(58),
        "Sign-in through a SAML 2.0 identity provider (ADR-090).",

        "alter table identity_provider drop constraint if exists identity_provider_kind_known",
        "alter table identity_provider add constraint identity_provider_kind_known check (kind in ('oidc', 'ldap', 'saml'))",
        "alter table identity_provider add column if not exists saml jsonb null",

        """
        create table if not exists saml_assertion_used (
            provider_id   uuid        not null references identity_provider (id) on delete cascade,
            assertion_id  text        not null,
            until         timestamptz not null,
            primary key (provider_id, assertion_id)
        )
        """);

    /// <summary>
    /// Sign-in through an LDAP directory, and an organisation's groups mapped to roles and groups here — ADR-089.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>By owner decision, 2026-09-24:</b> LDAP after OIDC; a directory's or provider's groups map to a role and to
    /// groups here; the mapping is applied at every sign-in; a role the mapping gives is the mapping's, and not
    /// changed by hand; and the same mapping serves an OpenID Connect provider's <c>groups</c> claim.
    /// </para>
    /// <para>
    /// <b>A directory is a row of <c>identity_provider</c></b>, whose issuer is its <c>ldap://</c> or <c>ldaps://</c>
    /// address and whose client id is the account it searches with. Those two stay not null, so a build before this
    /// one reads a directory's row without failing — it offers it as a provider it cannot reach, which is what a
    /// rollback of one release costs, and nothing it can misread as a credential.
    /// </para>
    /// <para><b>Expand.</b></para>
    /// </remarks>
    private static Migration DirectoriesAndGroupMappingV57 => Migration.Expand(
        new SchemaVersion(57),
        "Sign-in through an LDAP directory, and a directory's or provider's groups mapped to roles and groups (ADR-089).",

        "alter table identity_provider drop constraint if exists identity_provider_kind_known",
        "alter table identity_provider add constraint identity_provider_kind_known check (kind in ('oidc', 'ldap'))",
        "alter table identity_provider add column if not exists ldap jsonb null",
        "alter table identity_provider add column if not exists groups_claim text not null default 'groups'",
        "alter table external_identity add column if not exists role_managed boolean not null default false",

        """
        create table if not exists group_mapping (
            id              uuid        not null primary key default gen_random_uuid(),
            provider_id     uuid        not null references identity_provider (id) on delete cascade,
            external_group  text        not null,
            role_name       text        null,
            group_id        uuid        null references sharing_group (id) on delete cascade,
            created_at      timestamptz not null default now(),
            constraint group_mapping_says_something check (role_name is not null or group_id is not null),
            constraint group_mapping_group_not_blank check (length(btrim(external_group)) > 0)
        )
        """,

        "create unique index if not exists group_mapping_key on group_mapping (provider_id, lower(external_group))");

    /// <summary>
    /// Sign-in through an OpenID Connect provider — ADR-088.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>By owner decision, 2026-09-24:</b> OIDC now, configured from the console; whether a first sign-in
    /// makes an account is the operator's choice per provider, as ArcGIS Portal leaves it; an account signed in
    /// through a provider is its own account, never joined to a local one by e-mail.
    /// </para>
    /// <para>
    /// <b>A provider's client secret is sealed with the server's key</b>, as a data source's credential is, and
    /// carries the key version that sealed it. <b>An external identity is a provider and the subject it names</b>
    /// — the one claim a provider promises never to reuse. An account an administrator made before its owner
    /// first signed in has the name the provider will give and no subject yet; the first sign-in binds it.
    /// </para>
    /// <para>
    /// <b>Expand</b>: two new tables, nothing an older build reads changes.
    /// </para>
    /// </remarks>
    private static Migration SignInThroughAnIdentityProviderV56 => Migration.Expand(
        new SchemaVersion(56),
        "Sign-in through an OpenID Connect provider, and the accounts it names (ADR-088).",

        """
        create table if not exists identity_provider (
            id                 uuid        not null primary key default gen_random_uuid(),
            name               text        not null,
            kind               text        not null default 'oidc',
            issuer             text        not null,
            client_id          text        not null,
            client_secret      bytea       null,
            key_version        int         null,
            scopes             text        not null default 'openid profile email',
            username_claim     text        not null default 'preferred_username',
            auto_create        boolean     not null default false,
            default_role       text        not null default 'viewer',
            default_user_type  text        not null default 'unrestricted',
            enabled            boolean     not null default true,
            created_at         timestamptz not null default now(),
            updated_at         timestamptz not null default now(),
            constraint identity_provider_kind_known check (kind in ('oidc')),
            constraint identity_provider_name_not_blank check (length(btrim(name)) > 0),
            constraint identity_provider_secret_has_key check ((client_secret is null) = (key_version is null))
        )
        """,

        "create unique index if not exists identity_provider_name_key on identity_provider (lower(name))",

        """
        create table if not exists external_identity (
            principal_id  uuid        not null references principal (id) on delete cascade,
            provider_id   uuid        not null references identity_provider (id) on delete restrict,
            subject       text        null,
            username      text        not null,
            created_at    timestamptz not null default now(),
            primary key (provider_id, principal_id)
        )
        """,

        "create unique index if not exists external_identity_subject_key on external_identity (provider_id, subject) where subject is not null",
        "create unique index if not exists external_identity_username_key on external_identity (provider_id, lower(username))",
        "create index if not exists external_identity_principal_idx on external_identity (principal_id)");

    /// <summary>
    /// A domain is a named object many fields point at — ADR-087.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>By owner decision, 2026-09-23 and 2026-09-24:</b> <i>"Domain'ler paylaşılsın"</i>, then, asked the four
    /// questions ADR-065 left open: the domain's owner and administrators edit it, one still in use is not
    /// deleted, names are unique across the server, and the domains stored on layers today become shared ones
    /// here rather than living beside them.
    /// </para>
    /// <para>
    /// <b>Every domain in every layer's overrides, and in its subtypes', moves into <c>field_domain</c></b> and
    /// the override keeps <c>{"id"}</c>. Two with the same name and the same content become one — which is the
    /// point: an archive whose fifty classes carried one <c>Material</c> now carries one. Two with the same
    /// name and different content cannot both keep it, so the second is <c>Material (2)</c>, and a client sees
    /// that name. Each is owned by the owner of the first service found using it.
    /// </para>
    /// <para>
    /// <b>A contract, at 55</b>: an older build reads <c>{"id"}</c> as a domain it cannot parse, leaves it out,
    /// and stops refusing values outside it — the one failure a domain exists to prevent — so no build older
    /// than this one may start against the store. The conversion runs in a temporary function that goes with
    /// the session.
    /// </para>
    /// </remarks>
    private static Migration DomainsAreSharedV55 => Migration.Contract(
        new SchemaVersion(55),
        raisesMinimumReaderTo: new SchemaVersion(55),
        "Domains are shared objects that fields point at; the domains stored on layers move into them (ADR-087).",

        """
        create table if not exists field_domain (
            id                 uuid        not null primary key default gen_random_uuid(),
            name               text        not null,
            definition         jsonb       not null,
            owner_principal_id uuid        null references principal (id) on delete set null,
            created_at         timestamptz not null default now(),
            updated_at         timestamptz not null default now(),
            constraint field_domain_name_not_blank check (length(btrim(name)) > 0),
            constraint field_domain_definition_is_object check (jsonb_typeof(definition) = 'object')
        )
        """,

        "create unique index if not exists field_domain_name_key on field_domain (lower(name))",

        """
        create or replace function pg_temp.share_domain(def jsonb, owner uuid) returns uuid
        language plpgsql as $f$
        declare
            base text := coalesce(nullif(btrim(def ->> 'name'), ''), 'Domain');
            candidate text := base;
            n int := 1;
            existing record;
            created uuid;
        begin
            loop
                select id, definition into existing from field_domain where lower(name) = lower(candidate);

                if existing.id is null then
                    insert into field_domain (name, definition, owner_principal_id)
                    values (candidate, jsonb_set(def - 'id', '{name}', to_jsonb(candidate)), owner)
                    returning id into created;
                    return created;
                elsif (existing.definition - 'name') = (def - 'name' - 'id') then
                    return existing.id;
                end if;

                n := n + 1;
                candidate := base || ' (' || n || ')';
            end loop;
        end
        $f$
        """,

        """
        do $d$
        declare
            l record;
            entry jsonb;
            rewritten jsonb;
            types jsonb;
            one jsonb;
            doms jsonb;
            col text;
            val jsonb;
            i int;
            j int;
        begin
            for l in
                select la.id, la.field_overrides, s.owner_principal_id as owner
                  from layer la join service s on s.id = la.service_id
                 where la.field_overrides::text like '%"type"%'
                 order by s.created_at, la.id
            loop
                rewritten := '[]'::jsonb;

                for i in 0 .. jsonb_array_length(l.field_overrides) - 1 loop
                    entry := l.field_overrides -> i;

                    if jsonb_typeof(entry -> 'domain') = 'object' and (entry -> 'domain') ? 'type' then
                        entry := jsonb_set(entry, '{domain}',
                            jsonb_build_object('id', pg_temp.share_domain(entry -> 'domain', l.owner)::text));
                    end if;

                    if jsonb_typeof(entry #> '{subtypes,types}') = 'array' then
                        types := '[]'::jsonb;

                        for j in 0 .. jsonb_array_length(entry #> '{subtypes,types}') - 1 loop
                            one := entry #> array['subtypes', 'types', j::text];

                            if jsonb_typeof(one -> 'domains') = 'object' then
                                doms := '{}'::jsonb;

                                for col, val in select * from jsonb_each(one -> 'domains') loop
                                    if jsonb_typeof(val) = 'object' and val ? 'type' then
                                        val := jsonb_build_object('id', pg_temp.share_domain(val, l.owner)::text);
                                    end if;

                                    doms := doms || jsonb_build_object(col, val);
                                end loop;

                                one := jsonb_set(one, '{domains}', doms);
                            end if;

                            types := types || jsonb_build_array(one);
                        end loop;

                        entry := jsonb_set(entry, '{subtypes,types}', types);
                    end if;

                    rewritten := rewritten || jsonb_build_array(entry);
                end loop;

                update layer set field_overrides = rewritten where id = l.id;
            end loop;
        end
        $d$
        """,

        "drop function if exists pg_temp.share_domain(jsonb, uuid)")
        .Cautioning(
            "Every domain stored on a layer becomes a shared domain that the layer's field points at. Domains "
            + "with the same name and the same values become one, and editing it will change every layer that "
            + "uses it. Two with the same name and different values cannot share it: the later one is renamed "
            + "with a number, as in 'Material (2)', and clients see that name. A server built before schema 55 "
            + "can no longer start against this store.");

    /// <remarks>
    /// <b>V-46, the third ArcGIS review, decided by the owner 2026-09-23.</b> ArcGIS names a relationship by an
    /// integer — <c>relationships[].id</c> in a layer document and <c>relationshipId</c> on
    /// <c>queryRelatedRecords</c> — and clients parse it as one. Ours was the row's uuid. An identity column
    /// numbers the rows that exist when it is added and every one after, and a number is never reused, so a
    /// client that stored one does not come to mean a different relationship. The uuid stays the key the
    /// administration surface uses.
    /// </remarks>
    private static Migration ARelationshipHasANumberV53 => Migration.Expand(
        new SchemaVersion(53),
        "A relationship has an integer id, as ArcGIS's relationshipId is (V-46).",

        "alter table relationship add column if not exists number integer generated always as identity",

        "create unique index if not exists relationship_number on relationship (number)");


    /// <summary>
    /// A saved web map — ADR-079: an ArcGIS Web Map document with an owner and a sharing scope.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Its own table, and the first item with no service behind it.</b> ADR-056 describes a
    /// generic item table that services would move into; ADR-079 §2 alternative D records why a web
    /// map did not wait for it. This row is authoritative for the map's own ownership and sharing,
    /// which is what ADR-056 §5 asks of an item.
    /// </para>
    /// <para>
    /// <b><c>jsonb</c>, and nothing about its content is checked here.</b> A map saved by ArcGIS Pro
    /// carries fields this server never reads, and they are kept; the only rule is that the
    /// document is an object, which the check states so a hand-written insert cannot store an
    /// array. <c>jsonb</c> keeps every field and value and normalises key order and whitespace,
    /// which no reader of the format depends on.
    /// </para>
    /// <para>
    /// <b>Three scopes and not <c>group</c></b> — ADR-079 condition 4 is where groups are decided.
    /// <b>The owner cascades</b>: removing a member removes their maps unless the removal
    /// transferred them first, which the member directory does alongside services and folders.
    /// </para>
    /// </remarks>
    private static Migration AWebMapIsASavedDocumentV52 => Migration.Expand(
        new SchemaVersion(52),
        "Saved web maps: an ArcGIS Web Map document with an owner and a sharing scope (ADR-079).",

        """
        create table if not exists web_map (
            id                 text        not null primary key,
            title              text        not null,
            snippet            text        null,
            owner_principal_id uuid        not null references principal (id) on delete cascade,
            sharing            text        not null default 'private',
            document           jsonb       not null,
            created_at         timestamptz not null default now(),
            modified_at        timestamptz not null default now(),
            constraint web_map_id_shape check (id ~ '^[0-9a-f]{32}$'),
            constraint web_map_title_present check (length(btrim(title)) > 0),
            constraint web_map_sharing_known check (sharing in ('private', 'organization', 'public')),
            constraint web_map_document_is_object check (jsonb_typeof(document) = 'object')
        )
        """,

        "create index if not exists web_map_owner_idx on web_map (owner_principal_id)");

    /// <summary>
    /// A coverage: imagery registered where it lives, rather than a table.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Its own table, because a raster is not a feature layer and bending
    /// <c>layer</c> to hold one would reach every face at once.</b> `layer` requires a
    /// schema, a table, a geometry column and an identity column — every layer this
    /// server holds is a PostGIS table, and a GeoTIFF on a disk is not one. Making
    /// those columns nullable would make them nullable for the seven faces that read
    /// them and rely on them being there.
    /// </para>
    /// <para>
    /// <b>No new service kind is needed.</b> `service.kind` is free text defaulting to
    /// `FeatureServer`, so an ImageServer is a service whose kind says so, and the
    /// sharing, status, owner and folder rules that already govern a service govern
    /// this one unchanged. That is the property worth keeping: a coverage is private or
    /// public by the same mechanism as everything else, and the authorisation path has
    /// no second case to get wrong.
    /// </para>
    /// <para>
    /// <b>One coverage per service, deliberately.</b>
    /// [ADR-043](../../../docs/adr/ADR-043-imageserver-and-the-raster-face.md) §3.2
    /// scopes the first cut to one raster, one rendering rule, one request — a mosaic
    /// is a second decision with a dataset model behind it. The unique constraint says
    /// so in the schema rather than in a comment, and relaxing it later is an expand.
    /// </para>
    /// <para>
    /// <b>What is stored is what registration read, and it is stored because the file
    /// is not opened again until somebody asks for pixels.</b> ADR-043 §3.3 registers
    /// in place; the service document has to be answerable without touching a disk that
    /// may be an object store.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Two logs a person can ask questions of: what was requested, and what the studio saw.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>`audit_event` already existed and is untouched by this.</b> It has recorded every
    /// administrative action since the store's first migrations — 18,215 rows on the
    /// development store when this was written — and nothing has ever read it. What was
    /// missing was never the audit trail; it was a way to ask it anything, and the two
    /// things this adds beside it.
    /// [ADR-045](../../../docs/adr/ADR-045-the-server-keeps-a-log-you-can-ask-questions-of.md).
    /// </para>
    /// <para>
    /// <b>`request_log.query` holds a redacted query string, and the column comment says so
    /// because a schema outlives the code that fills it.</b> Esri clients send a session
    /// token as `?token=` — [D-120](../../../docs/architecture-debt.md) — so an unredacted
    /// query string is a credential, and this table has an index on it. Everything written
    /// here goes through `QueryRedaction.Redact` first.
    /// </para>
    /// <para>
    /// <b>No foreign key to `principal`, unlike `audit_event`.</b> A request log row is
    /// written for anonymous callers too, and one that referenced a principal would have to
    /// resolve it on the hot path. The name is copied instead: a log records what was true
    /// when it was written, and a principal renamed afterwards does not retroactively change
    /// who made a request.
    /// </para>
    /// <para>
    /// <b>Indexed on time descending only, and that is a deliberate floor rather than a
    /// finished answer.</b> Newest-first is how every one of these is read; a status or path
    /// index is a decision to make when a real query is slow, on evidence, rather than three
    /// speculative indexes making every insert more expensive on the hot path this ADR's
    /// first condition is about.
    /// </para>
    /// </remarks>
    /// <summary>
    /// A claim says who took the job and what request shape it speaks.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[D-96](../../../docs/architecture-debt.md), and it was found the expensive way.</b> A
    /// Python worker built and reversed earlier the same day was still running in a Docker
    /// container three hours after its project was deleted, still polling this table, and it
    /// claimed a real upload and failed it with `KeyError: 'archive'`. Two uploads succeeded and
    /// the third did not, because the race went the other way. The failure named a program nobody
    /// was running, and it took about forty minutes to trace to a container.
    /// </para>
    /// <para>
    /// <b>`claimed_by` is the diagnosis half.</b> `for update skip locked` gives the row to
    /// whoever asks first, which is ADR-011 §3.2 working exactly as designed; what the table
    /// could not say is who that was. A failure that names the worker is a failure an operator
    /// can act on.
    /// </para>
    /// <para>
    /// <b>`protocol` is the prevention half, and only for workers that read it.</b> It is the
    /// version of the request shape in `detail`: a worker claims a job only when it speaks that
    /// version or later. So changing what `detail` holds and bumping this stops an un-updated
    /// worker claiming, rather than letting it claim and fail. **It does nothing about a foreign
    /// worker that ignores the column** — that one is diagnosed by `claimed_by` and not
    /// prevented, and pretending otherwise would be the kind of guarantee this repository refuses
    /// to store.
    /// </para>
    /// <para>
    /// <b>Default 1 on the existing rows</b>, because every job already in the table was written
    /// by the only shape there has ever been.
    /// </para>
    /// </remarks>
    /// <summary>
    /// The dead layer columns stop needing to be written (D-24, D-33).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Expand, and <c>minimum_reader_version</c> stays where it is.</b> Nothing is dropped
    /// and nothing changes meaning: <c>layer.is_hosted</c> gains a default, so a build that
    /// stops mentioning it inserts <c>false</c> exactly as the build that mentions it does. A
    /// version-33 reader is unaffected — the column is still there and still holds what it
    /// always held.
    /// </para>
    /// <para>
    /// <b>Why a default is worth a migration for a column nobody reads.</b>
    /// [D-24](../../../docs/architecture-debt.md)'s sentence is that *a dead column is a live
    /// hazard while a writer can still reach it*, and its expensive incident was a writer:
    /// <c>PUT /admin/layers/{name}/sharing</c> wrote <c>layer.sharing</c>, answered 200, and
    /// left the layer readable by anybody. Two of the three writers were stopped on
    /// 2026-08-24 because <c>sharing</c> already defaulted and <c>owner_principal_id</c> was
    /// nullable. <c>is_hosted</c> is <c>not null</c> with no default, so it was the one that
    /// could not stop — and the shape of the repair was a migration rather than an edit.
    /// </para>
    /// <para>
    /// <b>This is not the contract migration and does not pretend to be.</b> The three columns
    /// are still there, which is what the rollback window requires; what changes is that
    /// nothing in the serving or publishing path writes any of them. Dropping them is
    /// [D-33](../../../docs/architecture-debt.md) and waits for the release after the one that
    /// ships migration 11. <i>(It came on 2026-09-11, as migration 43.)</i>
    /// </para>
    /// </remarks>
    private static Migration DeadLayerColumnDefaultsV34 => Migration.Expand(
        new SchemaVersion(34),
        "The layer's dead columns carry defaults, so nothing has to write them (D-24).",

        "alter table layer alter column is_hosted set default false");

    /// <summary>
    /// The two owner columns anything reads gain the key the dead one already had.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[D-66](../../../docs/architecture-debt.md): the one owner column nothing reads has a
    /// foreign key; the two that are read have none.</b> <c>layer.owner_principal_id</c> —
    /// vestigial since migration 11 moved ownership onto the service — carries
    /// <c>references principal on delete set null</c>. <c>service.owner_principal_id</c> and
    /// <c>folder.owner_principal_id</c>, which the catalogue reports and the console displays,
    /// carried none. Measured against the live schema on 2026-08-18: both counts zero.
    /// </para>
    /// <para>
    /// <b>What that permitted.</b> A plain <c>delete from principal</c> cascaded the credential,
    /// the sessions, the roles and the api keys, set the dead column to null, and left every
    /// service and folder that member owned pointing at a principal that does not exist — with
    /// nothing raised. The catalogue reports an owner by joining to <c>principal</c>, so the
    /// orphan reports no owner, which is indistinguishable from a service published before
    /// ownership was recorded. The fact is simply gone.
    /// </para>
    /// <para>
    /// <b><c>on delete set null</c>, matching the key that was already here.</b> Not
    /// <c>restrict</c>: a member delete that a foreign key refuses is a delete an administrator
    /// cannot complete, and [ADR-015](../../../docs/adr/ADR-015-authentication.md) §6c already
    /// requires a disposition — this is the floor under that rule, not a second copy of it. Not
    /// <c>cascade</c>, which would delete somebody's services because their account was removed.
    /// </para>
    /// <para>
    /// <b>An expand, and it is worth saying why a constraint counts as one.</b> Nothing is
    /// dropped and no column changes shape, so a previous release runs unchanged against this
    /// schema — it writes owner ids that are principal ids, because that is all it has ever
    /// written. What the constraint forbids is a value no version of this server produces. §6c's
    /// dispositions are what keep the rows valid; this is what catches the writer who has not
    /// read §6c.
    /// </para>
    /// <para>
    /// <b>Orphans are cleared first, in the same migration.</b> Adding the constraint to a table
    /// that already holds a dangling id fails, and a migration that fails on somebody's data
    /// leaves them with a server that will not start. There were none here — measured — but a
    /// deployment that deleted a principal by hand before this shipped is exactly who this is
    /// for, and setting the column null is what the constraint would have done at the time.
    /// </para>
    /// </remarks>
    private static Migration OwnerKeysV33 => Migration.Expand(
        new SchemaVersion(33),
        "A service's and a folder's owner is a principal that exists (D-66).",

        """
        update service set owner_principal_id = null
         where owner_principal_id is not null
           and not exists (select 1 from principal p where p.id = service.owner_principal_id)
        """,

        """
        update folder set owner_principal_id = null
         where owner_principal_id is not null
           and not exists (select 1 from principal p where p.id = folder.owner_principal_id)
        """,

        """
        alter table service
          add constraint service_owner_is_a_principal
          foreign key (owner_principal_id) references principal (id) on delete set null
        """,

        """
        alter table folder
          add constraint folder_owner_is_a_principal
          foreign key (owner_principal_id) references principal (id) on delete set null
        """);

    private static Migration JobClaimIdentityV32 => Migration.Expand(
        new SchemaVersion(32),
        "A job records who claimed it and which request shape it was written in (D-96).",

        """
        alter table job
          add column claimed_by text    null,
          add column protocol   integer not null default 1
        """,

        "comment on column job.claimed_by is "
        + "'Which worker took this row. D-96: a failure has to name a program somebody is running.'",

        "comment on column job.protocol is "
        + "'The version of the request shape in detail. A worker claims only what it speaks.'",

        """
        alter table job
          add constraint job_protocol_positive check (protocol >= 1)
        """);

    private static Migration LogsV31 => Migration.Expand(
        new SchemaVersion(31),
        "A request log and a studio event log, so what the server and the studio did can be "
        + "asked rather than grepped (ADR-045).",

        """
        create table request_log (
            id              bigserial   not null primary key,
            occurred_at     timestamptz not null default now(),
            method          text        not null,
            path            text        not null,
            query           text        null,
            status          integer     not null,
            duration_ms     integer     not null,
            principal_name  text        null,
            source_address  inet        null,
            face            text        null,
            service         text        null,
            bytes           bigint      null,
            constraint request_log_status_plausible check (status between 100 and 599),
            constraint request_log_duration_not_negative check (duration_ms >= 0)
        )
        """,

        "comment on column request_log.query is "
        + "'Redacted by QueryRedaction before insert: an Esri token arrives here (D-120).'",

        "create index request_log_time_idx on request_log (occurred_at desc)",

        """
        create table client_event (
            id              bigserial   not null primary key,
            occurred_at     timestamptz not null default now(),
            kind            text        not null,
            page            text        null,
            message         text        not null,
            detail          jsonb       not null default '{}'::jsonb,
            principal_name  text        null,
            source_address  inet        null,
            agent           text        null,
            constraint client_event_kind_not_blank check (length(btrim(kind)) > 0),
            constraint client_event_message_not_blank check (length(btrim(message)) > 0),
            constraint client_event_message_bounded check (length(message) <= 2000),
            constraint client_event_page_bounded check (page is null or length(page) <= 2000),
            constraint client_event_agent_bounded check (agent is null or length(agent) <= 512)
        )
        """,

        "comment on table client_event is "
        + "'Written from an unauthenticated endpoint. Every text column here is untrusted "
        + "input and the length bounds are the last line of defence, not the first.'",

        "create index client_event_time_idx on client_event (occurred_at desc)");

    private static Migration CoveragesV30 => Migration.Expand(
        new SchemaVersion(30),
        "Imagery is registered where it lives and described here, so a service document "
        + "needs no disk (ADR-043).",

        """
        create table coverage (
            id             uuid        not null primary key,
            service_id     uuid        not null references service (id) on delete cascade,
            name           text        not null,
            path           text        not null,
            srid           integer     not null,
            width          integer     not null,
            height         integer     not null,
            band_count     integer     not null,
            sample_kind    integer     not null,
            no_data        double precision,
            min_x          double precision not null,
            min_y          double precision not null,
            max_x          double precision not null,
            max_y          double precision not null,
            tile_width     integer     not null default 0,
            tile_height    integer     not null default 0,
            overview_count integer     not null default 0,
            style          text,
            registered_at  timestamptz not null default now(),
            constraint coverage_size_positive
              check (width > 0 and height > 0 and band_count > 0),
            constraint coverage_extent_ordered
              check (max_x > min_x and max_y > min_y)
        )
        """,

        // One per service — see the remark. Relaxing this is an expand, and tightening
        // it later would not be.
        "create unique index coverage_one_per_service on coverage (service_id)",

        // <b>The path is unique, and this is a registration rule rather than a physical
        // one.</b> Publishing one file twice gives two services that answer identically
        // and diverge the moment one is restyled, which is the shape D-61 recorded for
        // a setting living on the wrong object. A deployment that genuinely wants two
        // views of one raster wants two rendering rules on one coverage, and that is a
        // different feature.
        "create unique index coverage_path_once on coverage (lower(path))");

    /// <summary>
    /// A system service can be stopped, like every other service.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The owner, 2026-08-17, looking at the geometry service's row:</b> *"geometry server'in,
    /// startı stop'u, timeout'u vs si yok mu?"* — hasn't the geometry server got a start, a stop,
    /// a timeout and so on? It had none of the first two: <c>system_service</c> carried name,
    /// kind, folder and sharing, and nothing else. **And the console was showing a
    /// <c>started</c> pill anyway** — hard-coded in the row, a value the server never sent. That
    /// is the same class as <see href="../../../docs/architecture-debt.md">D-26</see>'s
    /// complaint: a control that displays a figure it did not read.
    /// </para>
    /// <para>
    /// <b>Expand-only: a column with a default, no contract change.</b> A version-18 reader does
    /// not select it and is unaffected, so <c>minimum_reader_version</c> does not move —
    /// <see href="../../../docs/adr/ADR-016-packaging-deployment-upgrade.md">ADR-016</see>'s
    /// rule.
    /// </para>
    /// <para>
    /// <b>Started is the default and that is a decision.</b> The geometry service has answered
    /// since it shipped; a migration that stopped it would take a working endpoint away from
    /// every existing deployment as a side effect of adding a column.
    /// </para>
    /// </remarks>
    private static Migration SystemServiceStatusV19 => Migration.Expand(
        new SchemaVersion(19),
        "Give a system service a started/stopped status, so it can be stopped like any other.",

        "alter table system_service add column status text not null default 'started'",

        """
        alter table system_service add constraint system_service_status_known
          check (status in ('started', 'stopped'))
        """)

        // <b>ADR-018 condition 4.</b> *Silently privatising somebody's published data
        // is a worse regression than the closed default was.* The description above is
        // true and is about the schema; this is the sentence an operator needs before
        // they run it, and until 2026-08-27 the plan had no way to carry one.
        .Cautioning(
            "Every layer that already exists becomes PRIVATE, and none of them will be "
            + "visible to anybody but an administrator until it is shared again. This "
            + "server had no sharing scope before this version, so there is no previous "
            + "setting to preserve and private is the only safe default. Nothing is "
            + "deleted: re-share with PUT /admin/layers/{name}/sharing, and "
            + "GET /admin/layers lists what you have.");

    /// <summary>
    /// A system service's own bounds, so an administrator can set them.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The owner, on being told the overlay timeout was a configuration-file setting:</b> *"iyi
    /// de neden yok. yani ben neden max timeout süresi tanımlayamıyorum?"* — fine, but why not;
    /// why can I not define a maximum timeout? The reason given was that changing it live would
    /// mean rebuilding the worker pool under in-flight requests. **That was wrong.** The pool
    /// applies the deadline per operation, so only the number ever had to move, and the deferral
    /// was caution about work nobody needed to do.
    /// </para>
    /// <para>
    /// <b>Null means nobody has said, and the configured default answers.</b> The same three-way
    /// rule as a layer's cache TTL (migration 13) and its stored style: absent, set, and set to
    /// something meaning *none* are three different states, and collapsing the first two would
    /// make a fresh install indistinguishable from one where an administrator chose the default
    /// on purpose.
    /// </para>
    /// <para>
    /// <b>On the service rather than in a settings table.</b> This is the geometry service's
    /// timeout — it is the only consumer of the pool — so it belongs on the row somebody edits
    /// when they mean *that service*. A server-wide settings table would put one service's bound
    /// somewhere nothing else in it lives, and the next engine consumer would want its own value
    /// anyway.
    /// </para>
    /// </remarks>
    private static Migration SystemServiceBoundsV20 => Migration.Expand(
        new SchemaVersion(20),
        "Let a system service carry its own deadline and pre-flight threshold.",

        "alter table system_service add column deadline_seconds integer",
        "alter table system_service add column preflight_pairs bigint",

        """
        alter table system_service add constraint system_service_deadline_positive
          check (deadline_seconds is null or deadline_seconds between 1 and 3600)
        """,

        """
        alter table system_service add constraint system_service_preflight_not_negative
          check (preflight_pairs is null or preflight_pairs >= 0)
        """);

    /// <summary>
    /// The other two numbers on the reference's pooling page.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The owner, with a screenshot of ArcGIS Server Manager's <em>Pooling</em> page for the
    /// geometry service:</b> *"e bunlar güzel örnekler değil mi?"* — aren't these good examples?
    /// They are. It carries five controls, and three of them named real gaps here:
    /// </para>
    /// <list type="bullet">
    /// <item><description>
    /// *The maximum time a client can use a service* — we had it for overlay, and migration 20
    /// made it settable.
    /// </description></item>
    /// <item><description>
    /// *The maximum time a client will wait to get a service* — we bounded the wait by the
    /// **work's** deadline, one number doing two jobs. Their split is right: a deployment can
    /// accept long work and still refuse to hold a connection behind somebody else's.
    /// </description></item>
    /// <item><description>
    /// *The maximum time an idle instance can be kept running* — we had **nothing**. A returned
    /// worker went into a bag and came out again for ever, so one overlay at nine in the morning
    /// held two processes until the server was restarted.
    /// </description></item>
    /// </list>
    /// <para>
    /// The two it did not transfer are the instance minimum and maximum per machine. Ours is one
    /// number, <c>OverlayWorkers</c>, so minimum and maximum are the same by construction — and
    /// elastic pooling needs a concrete problem before it is worth the machinery (§82). *Per
    /// machine* does not transfer at all: this is one process.
    /// </para>
    /// <para>
    /// <b>Null means nobody has said</b>, as with migration 20 — and for the idle budget **zero is
    /// a third answer**, meaning keep workers for ever, which is what this pool did before.
    /// </para>
    /// </remarks>
    private static Migration SystemServicePoolingV21 => Migration.Expand(
        new SchemaVersion(21),
        "Let a system service carry its own queue-wait and idle-worker budgets.",

        "alter table system_service add column wait_seconds integer",
        "alter table system_service add column idle_seconds integer",

        """
        alter table system_service add constraint system_service_wait_positive
          check (wait_seconds is null or wait_seconds between 1 and 3600)
        """,

        """
        alter table system_service add constraint system_service_idle_not_negative
          check (idle_seconds is null or idle_seconds between 0 and 86400)
        """);

    /// <summary>
    /// A password an administrator issued is dirty until its owner replaces it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner correction 2026-08-17, and it is better than what it replaced:</b> *"kullanıcıya
    /// yeni parola veremem. sistem bana yeni bir parola verir. bunu kullanıcı ile paylaşabilirim.
    /// ama sistem otomatik olarak o parolayı kirli kabul eder. kullanıcı giriş yapınca değiştirmek
    /// zorunda kalır."* — I cannot give the user a new password; the system gives me one, I can
    /// share it, and the system treats that password as dirty automatically, so the user has to
    /// change it when they sign in.
    /// </para>
    /// <para>
    /// <b>What was wrong with the version this replaces.</b> An administrator typed the first
    /// password, and the endpoint's own note admitted the consequence — *"this one is known to
    /// whoever typed it here"* — and then did nothing about it. A note describing a hazard is not a
    /// control. Worse, it was the administrator's choice of password: their habits, their reuse,
    /// their idea of *long enough*, on somebody else's account.
    /// </para>
    /// <para>
    /// <b>On the credential rather than on the principal, because that is what is dirty.</b> A
    /// person is not dirty; the secret they were handed is. It also means the flag disappears with
    /// the credential — a member who moves to an identity provider has no local password to be made
    /// to change.
    /// </para>
    /// <para>
    /// <b>Default false, so no existing account is locked out by a migration.</b> Every credential
    /// in a store before this was either chosen by its owner at setup or changed by them, which is
    /// exactly the state this column means by *clean*.
    /// </para>
    /// </remarks>
    /// <summary>
    /// A layer's canonical symbology, which is the document every face derives from.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>ADR-033 §5a: one column on the layer, holding a MapLibre style.</b> It is the
    /// only authored artefact for appearance; the tile face and the feature face are both
    /// derived from it on read, so the two cannot drift apart by being edited separately.
    /// </para>
    /// <para>
    /// <i>(<b>A CIM renderer from 2026-09-03</b>,
    /// [ADR-052](../../../docs/adr/ADR-052-the-canonical-symbology-document-is-cim.md)
    /// §3.1. The column and its type are exactly what this migration made them and the
    /// vocabulary inside it is not, so this is annotated rather than rewritten — the same
    /// treatment the withdrawn size bound got a few paragraphs down. The migration's own
    /// <c>Description</c> is left alone: that string records what migration 23 did on the
    /// day it ran, which is still true.)</i>
    /// </para>
    /// <para>
    /// <b>Text, not <c>jsonb</c>, for migration 14's reason and one more.</b> 14 said it
    /// first: <c>jsonb</c> normalises whitespace, reorders keys and collapses duplicates,
    /// so a cartographer diffing their style against the one the server returned would
    /// find spurious changes every time. The extra reason here is that this document is
    /// *normalised on write by us* — <c>sources</c>, <c>sprite</c> and <c>glyphs</c> are
    /// stripped (§5c) and an absolute URL is refused — and a caller can only be told what
    /// changed if what comes back is byte-for-byte what was stored.
    /// </para>
    /// <para>
    /// <b>On the layer, not the service, and that is the difference from migration 14.</b>
    /// A style names source layers and orders them, which is a service-level fact; a
    /// symbol is a fact about one layer's features. §5d keeps both: the per-service style
    /// survives as an override for the tile face, and this is the authoring unit.
    /// </para>
    /// <para>
    /// <b>The bound was a check constraint because ADR-033 §7's fifth condition said so in
    /// those words, and migration 38 drops it.</b> The reasoning here was right about
    /// *where* a bound belongs and wrong about the number: 256 KB was said to be *high
    /// enough never to be met by a real style*, and a colour per Turkish province meets it.
    /// ADR-054 withdrew the bound by owner decision 2026-09-05. This paragraph is left
    /// standing rather than rewritten, because a migration is a record of what was done on
    /// the day and the constraint really was added here.
    /// </para>
    /// <para><b>Expand.</b> Two nullable columns and a check that permits null; a layer
    /// with no symbology keeps the generated appearance, which §5b makes a real answer
    /// rather than a placeholder.</para>
    /// </remarks>
    /// <summary>
    /// How long a client may occupy this service, in seconds.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner requirement, restated 2026-08-18:</b> *"sadece geometri değil, tüm servislerde
    /// timeout olmalı"* — every service needs a timeout, not only the geometry service. Migrations
    /// 20 and 21 gave the geometry service a deadline, a queue wait and an idle bound because that
    /// is where the request arrived; this is the same fact for every other service.
    /// </para>
    /// <para>
    /// <b>It is the whole request, not the database statement.</b> There has been a fixed
    /// 30-second `statement_timeout` on the connection pool since ADR-007 §4.8, and it bounds a
    /// query — not the projecting, encoding and writing that happen after the query returns. The
    /// reference calls this *the maximum time a client can use a service*, and nothing in this
    /// server bounded it before.
    /// </para>
    /// <para>
    /// <b>Null means the server's own default</b>, which is `Graticula:RequestDeadlineSeconds` and
    /// defaults to 600. So this column changes nothing on a service nobody configures — which is
    /// every service that exists today.
    /// </para>
    /// <para>
    /// <b>The check permits only a positive number, and there is no ceiling here.</b> A service may
    /// ask for less than the server allows and its request is bounded by the smaller of the two
    /// (`RequestDeadline.LowerTo`), so a large value stored here is harmless rather than a way
    /// around the deployment's limit — and a ceiling written into the schema would be a second
    /// place for the same rule to disagree from. Zero is refused rather than treated as *no bound*:
    /// a service that wants no bound of its own leaves this null, and a column where 0 and null
    /// mean different things is a column somebody reads wrong.
    /// </para>
    /// <para><b>Expand.</b> One nullable column and a check that permits null.</para>
    /// </remarks>
    /// <summary>
    /// What each role grants, as rows rather than as compiled code.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>ADR-035, owner decision 2026-08-18:</b> *"sistemde tanımlı tüm rollerin yetkileri
    /// değiştirilebilir, admin hariç."* Until now role-to-privilege lived entirely in
    /// <c>Roles.BuildGrants()</c> — a C# dictionary compiled into the platform assembly — and the
    /// <c>role</c> table carried a name and a description and nothing else. So a role row could be
    /// inserted and would grant nothing, with no way to give it anything.
    /// </para>
    /// <para>
    /// <b>The seed is the point of this migration, more than the table is.</b> Every built-in
    /// role's grants are written from <c>Roles.Grants</c>, so a deployment upgrading to this schema
    /// keeps exactly the behaviour it had. An upgrade that silently widened or narrowed what a role
    /// confers is the worst outcome available here and the one nobody would notice, which is why
    /// ADR-035 condition 1 asks for it to be asserted rather than assumed.
    /// </para>
    /// <para>
    /// <b>The administrator is seeded like the others and is not read like the others.</b> Its rows
    /// exist so the roles screen can show what it holds; the authorization check short-circuits
    /// before consulting them (ADR-035 §4b), because *"admin can do everything"* stated as data is
    /// a claim an <c>UPDATE</c> can falsify. Deleting its rows changes nothing about what an
    /// administrator may do.
    /// </para>
    /// <para>
    /// <b>The four group privileges are in the catalogue and granted to nobody.</b> ADR-035 §4c
    /// defines them; no built-in role receives them here, so this migration cannot widen anything.
    /// A deployment that wants groups edits a role — which is the feature this migration exists to
    /// enable, and it makes the upgrade a genuine non-event rather than a nearly-one.
    /// </para>
    /// <para>
    /// <b>The privilege is text with no foreign key, deliberately.</b> There is no
    /// <c>privilege</c> table: the catalogue is the enum, and a table of it would be a second place
    /// for the same list to disagree from. An unknown name is refused on write by the application
    /// and ignored-with-a-log on read, so a store written by a newer version does not stop an older
    /// one from starting. The lesson is [D-70]: <c>sharing</c> was called *"a value rather than a
    /// migration"* and carries a check constraint on three tables, so a check constraint listing
    /// eighteen privilege names would be the same mistake at four times the size.
    /// </para>
    /// <para><b>Expand.</b> One new table and rows in it. Nothing existing changes shape.</para>
    /// </remarks>
    /// <summary>
    /// Groups: members, what is shared with them, and the fourth sharing scope.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-036], answering Q-112 on the owner's requirement:</b> *"studio tarafında gruplar
    /// olacak … gruba kullanıcılar ve nesneler atanabilir. şu an için grupla paylaşılabilecek yegane
    /// şey servisler."* Groups were deferred by ADR-018 §3b — *"adding them here would be adopting a
    /// subsystem to complete a table"* — and are undeferred now that every group operation has a
    /// privilege to hang from (ADR-035).
    /// </para>
    /// <para>
    /// <b>`sharing_group` rather than `group`, because `GROUP` is a reserved word.</b> The
    /// alternative is quoting it in every statement for the life of the product, and a care
    /// requirement that has to be remembered is the shape of defect this project keeps finding.
    /// </para>
    /// <para>
    /// <b>The fourth scope needs the check widened, and ADR-018 §3b said it would not.</b> That
    /// paragraph claimed the column *"takes a string so adding `group` later is a value rather than a
    /// migration"*; all three tables carrying it also carry a three-value check. The claim was
    /// corrected before this migration needed it — see [D-70]'s neighbours — and widening a check is
    /// expand-only, so the cost is this migration and not a rewrite.
    /// </para>
    /// <para>
    /// <b>`item_update` is written at creation and never changed</b> (ADR-036 §4c). Flipping a group
    /// from *view* to *update all* would make every item already shared with it editable by every
    /// member, retroactively, in one click. The column is here so that editing through a group is an
    /// addition later rather than a redesign; nothing in v1 reads it, and ADR-036 §4a says so.
    /// </para>
    /// <para>
    /// <b>Expand.</b> Three new tables, and three widened checks. Nothing existing loses a value.
    /// </para>
    /// </remarks>
    /// <summary>
    /// A group's four editable policies, and a summary.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-036] §4g, by owner decision 2026-08-18</b> — the reference's group Settings tab, sent
    /// with *"bizim ekranımız yetersiz ve basit kalıyor"*. Four axes an operator may set and could
    /// not: who may see the group exists, how people join it, who may add items to it, and whether
    /// it is protected from deletion.
    /// </para>
    /// <para>
    /// <b>Every default is what this server already did, so this migration changes no behaviour.</b>
    /// A group was discoverable only by its members, joinable only by invitation, contributed to only
    /// by its owner and managers, and deletable with a confirmation — so the columns record what was
    /// true and give somebody the ability to say otherwise. The same shape as migration 25's seed and
    /// for the same reason: an upgrade that quietly widened who may see a group is the worst outcome
    /// available here and the one nobody would notice.
    /// </para>
    /// <para>
    /// <b>`join_policy` admits a value the application refuses.</b> `request` needs a queue of
    /// pending requests — a table, a screen and a decision about who reviews them — and none of that
    /// exists. The check permits it so the column does not have to be widened later; the write path
    /// refuses it, because a policy the server stores and does not honour is
    /// [D-67](../../docs/architecture-debt.md) over again, and that debt was about exactly this:
    /// a setting reported and unenforced for two days.
    /// </para>
    /// <para>
    /// <b>`item_update` is not here and stays immutable.</b> §4c: widening it would make every service
    /// already shared with the group editable by every member, retroactively. The reference's own
    /// Settings page does not offer it either, which is the evidence that they draw the same line —
    /// *who may contribute* and *what a share confers* are different questions.
    /// </para>
    /// <para><b>Expand.</b> Five nullable-or-defaulted columns and three checks. Nothing loses a value.</para>
    /// </remarks>
    /// <summary>
    /// A record of long work: what was asked for, how it went, and what came of it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-037] and the first increment of [ADR-011], which until now was a decision with no
    /// implementation.</b> There is no job table, no queue and no status endpoint in this product; a
    /// File Geodatabase import cannot be answered on the request that asks for it, because reading one
    /// takes minutes. So this is the smallest record that lets a caller be told *later*.
    /// </para>
    /// <para>
    /// <b>It is deliberately not a queue.</b> ADR-011 describes fair-shared scheduling, an OGC API
    /// Processes surface and a job engine two subsystems share; none of that is here. What is here is a
    /// row per request with a status somebody can poll, and the honest name for it is *a record*, not
    /// *the job system*. Building the queue to hold one job type would be deciding ADR-011's open
    /// questions by accident — the failure §82 exists to prevent, and the one
    /// [D-46](../../docs/architecture-debt.md) records for UI.
    /// </para>
    /// <para>
    /// <b>`owner_principal_id` is not null, and that is an authorization decision rather than a
    /// column.</b> A job is somebody's; the status endpoint shows a caller their own and an
    /// administrator everybody's, which is the same two-axis shape ADR-036 §3 uses for groups. A
    /// nullable owner would make *whose is this* unanswerable for exactly the rows where it matters —
    /// an import that wrote a table.
    /// </para>
    /// <para>
    /// <b>`detail` is text holding JSON rather than `jsonb`.</b> Nothing queries inside it: it carries
    /// what the request asked for and what the worker answered, read whole by one screen. `jsonb` would
    /// buy indexing nobody needs and cost a rewrite of every value on the way in — the same reasoning
    /// `audit_event.detail` already uses, and consistency with the row beside it is worth more here
    /// than a capability with no caller.
    /// </para>
    /// <para>
    /// <b>`progress` is an integer 0–100 and it is a report, not a promise.</b> A reader needs to know
    /// whether a five-minute import is moving; a worker that cannot say how far along it is leaves it
    /// at zero, which is honest. The check keeps a worker from reporting 140% because it counted
    /// features instead of fractions.
    /// </para>
    /// <para><b>Expand.</b> One new table and two indexes. Nothing existing loses a value.</para>
    /// </remarks>
    /// <summary>
    /// A second job kind: looking inside a geodatabase before choosing what to take from it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Two kinds because the operator cannot name a layer they have not seen.</b> A geodatabase holds
    /// many feature classes — one of the owner's real archives holds 55 — so an upload cannot say which
    /// one to import. The first job answers *what is in here*; the operator chooses; the second imports
    /// the chosen layer. Squeezing both into one job would mean either importing everything, or asking
    /// for a layer name before the archive has been read.
    /// </para>
    /// <para>
    /// <b>`inspect` is cheap and `import` is not, which is why they are separate rows rather than two
    /// phases of one.</b> Listing layers reads headers; importing reads features. A screen that has to
    /// wait for the second to offer the first would make choosing a layer as slow as importing one.
    /// </para>
    /// <para>
    /// <b>Migration 28's check constraint named one kind, and it was written knowing it would move.</b>
    /// That is the shape [D-74](../../docs/architecture-debt.md) argues for: a closed set with one
    /// value is cheap to widen and stops a typo becoming a job nobody can run. This is the widening.
    /// </para>
    /// <para><b>Expand.</b> One check constraint replaced by a wider one. No row loses a value.</para>
    /// </remarks>
    private static Migration JobInspectKindV29 => Migration.Expand(
        new SchemaVersion(29),
        "A second job kind, so a geodatabase can be looked into before a layer is chosen (ADR-037).",

        """
        alter table job drop constraint if exists job_kind_known
        """,

        """
        alter table job add constraint job_kind_known
          check (kind in ('geodatabase.inspect', 'geodatabase.import'))
        """);

    private static Migration JobsV28 => Migration.Expand(
        new SchemaVersion(28),
        "A record of long work, so an import can be answered later (ADR-037, ADR-011's first step).",

        """
        create table if not exists job (
            id                  uuid primary key,
            kind                text        not null,
            status              text        not null,
            progress            int         not null default 0,
            owner_principal_id  uuid        not null references principal (id),
            subject             text,
            detail              text,
            failure             text,
            created_at          timestamptz not null default now(),
            started_at          timestamptz,
            finished_at         timestamptz
        )
        """,

        """
        alter table job add constraint job_status_known
          check (status in ('queued', 'running', 'done', 'failed', 'cancelled'))
        """,

        """
        alter table job add constraint job_progress_ranged
          check (progress between 0 and 100)
        """,

        """
        alter table job add constraint job_kind_known
          check (kind in ('geodatabase.import'))
        """,

        // The two questions a screen asks: what is mine, newest first, and what is still running.
        """
        create index if not exists job_by_owner
            on job (owner_principal_id, created_at desc)
        """,

        """
        create index if not exists job_unfinished
            on job (status) where status in ('queued', 'running')
        """);

    private static Migration GroupSettingsV27 => Migration.Expand(
        new SchemaVersion(27),
        "A group's visibility, join policy, contributor policy and delete lock (ADR-036 §4g).",

        """
        alter table sharing_group
            add column visibility   text        not null default 'members',
            add column join_policy  text        not null default 'invitation',
            add column contribute   text        not null default 'managers',
            add column delete_locked boolean    not null default false,
            add column summary      text
        """,

        """
        alter table sharing_group add constraint sharing_group_visibility_known
          check (visibility in ('members', 'organization', 'public'))
        """,

        """
        alter table sharing_group add constraint sharing_group_join_policy_known
          check (join_policy in ('invitation', 'request', 'self'))
        """,

        """
        alter table sharing_group add constraint sharing_group_contribute_known
          check (contribute in ('members', 'managers'))
        """);

    private static Migration GroupsV26 => Migration.Expand(
        new SchemaVersion(26),
        "Groups, their members, what is shared with them, and the group sharing scope (ADR-036).",

        """
        create table sharing_group (
            id                 uuid        not null primary key,
            name               text        not null,
            title              text,
            description        text,

            -- <b>The owner, and it is required.</b> A group with no owner is one nobody may delete
            -- or transfer, which is the state ADR-015 6c refuses for a service.
            owner_principal_id uuid        not null references principal (id) on delete restrict,

            -- ADR-036 4b and 4c: a property of the group, fixed at creation. `none` is the default
            -- because a group whose purpose is *these people may read this* should not have to
            -- declare an editing posture it will never use.
            item_update        text        not null default 'none',

            created_at         timestamptz not null default now(),
            updated_at         timestamptz not null default now(),

            constraint sharing_group_name_not_blank check (length(btrim(name)) > 0),
            constraint sharing_group_item_update_known
                check (item_update in ('none', 'ownItems', 'allItems'))
        )
        """,

        // Case-insensitively unique, like every other name in this schema: two groups differing
        // only in case is the defect two services differing only in the case of their folder already
        // caused once.
        "create unique index sharing_group_name_unique on sharing_group (lower(name))",

        """
        create table sharing_group_member (
            group_id     uuid        not null references sharing_group (id) on delete cascade,
            principal_id uuid        not null references principal (id) on delete cascade,

            -- ADR-036 3: the second axis. `manager` holds the group's operations inside it without
            -- owning it — the owner's *"yönetici olarak atanırsan"*.
            membership   text        not null default 'member',

            added_at     timestamptz not null default now(),
            added_by     uuid        references principal (id) on delete set null,

            constraint sharing_group_member_pk primary key (group_id, principal_id),
            constraint sharing_group_membership_known
                check (membership in ('member', 'manager'))
        )
        """,

        """
        create table sharing_group_item (
            group_id   uuid        not null references sharing_group (id) on delete cascade,

            -- <b>A service today, and the table is named for the general case.</b> The owner: other
            -- things follow when the map model settles. A second column beside this one is a smaller
            -- change than a renamed table.
            service_id uuid        not null references service (id) on delete cascade,

            shared_at  timestamptz not null default now(),
            shared_by  uuid        references principal (id) on delete set null,

            constraint sharing_group_item_pk primary key (group_id, service_id)
        )
        """,

        // The read path asks *which groups is this shared with* far more often than the reverse.
        "create index sharing_group_item_by_service on sharing_group_item (service_id)",

        // And *which groups am I in*, on every request by a signed-in principal.
        "create index sharing_group_member_by_principal on sharing_group_member (principal_id)",

        // <b>The fourth scope, by name.</b> All three checks were created with explicit names in
        // migrations 11, 16 and 18 — verified against the live schema rather than assumed — so this
        // is three plain statements instead of a `do` block that reads the catalogue. A migration
        // that has to discover what it is altering is one nobody can read.
        "alter table service drop constraint service_sharing_known",
        """
        alter table service add constraint service_sharing_known
          check (sharing in ('private', 'organization', 'public', 'group'))
        """,

        "alter table layer drop constraint layer_sharing_known",
        """
        alter table layer add constraint layer_sharing_known
          check (sharing in ('private', 'organization', 'public', 'group'))
        """,

        "alter table system_service drop constraint system_service_sharing_known",
        """
        alter table system_service add constraint system_service_sharing_known
          check (sharing in ('private', 'organization', 'public', 'group'))
        """);

    private static Migration RolePrivilegesV25 => Migration.Expand(
        new SchemaVersion(25),
        "What each role grants, editable per deployment (ADR-035).",
        [.. RolePrivilegeStatements()]);

    /// <summary>The table, then one row per grant the code holds today.</summary>
    private static IEnumerable<string> RolePrivilegeStatements()
    {
        yield return
            """
            create table role_privilege (
                role_name text not null references role (name) on delete cascade,
                privilege text not null,
                constraint role_privilege_pk primary key (role_name, privilege),
                constraint role_privilege_not_blank check (length(btrim(privilege)) > 0)
            )
            """;

        // <b>Generated from the code that has been the answer until now.</b> Writing the list by
        // hand here would create a second statement of the same fact, and the two would disagree
        // the first time either moved — which is the failure mode the whole of ADR-035 §2 is about.
        foreach (string role in Roles.All)
        {
            foreach (Privilege privilege in Roles.PrivilegesOf(role))
            {
                yield return
                    "insert into role_privilege (role_name, privilege) values ("
                    + $"'{Literal(role)}', '{Literal(Roles.NameOf(privilege))}')";
            }
        }
    }

    private static Migration ServiceRequestDeadlineV24 => Migration.Expand(
        new SchemaVersion(24),
        "How long a client may occupy a service, per service, in seconds.",

        "alter table service add column request_deadline_seconds integer",

        """
        alter table service add constraint service_request_deadline_is_positive
          check (request_deadline_seconds is null or request_deadline_seconds > 0)
        """);

    private static Migration LayerSymbologyV23 => Migration.Expand(
        new SchemaVersion(23),
        // <b>Left exactly as it ran.</b> A migration's description records what that
        // migration did on the day it was applied, and migration 23 really did add a
        // column holding a MapLibre document. The vocabulary in it is a CIM renderer
        // from 2026-09-03 (ADR-052 §3.1); the column is unchanged. The summary above
        // carries that correction, because a summary describes what the thing is and
        // a description records what was done.
        "A canonical MapLibre symbology document per layer, which both faces derive from.",

        "alter table layer add column symbology text",

        "alter table layer add column symbology_updated_at timestamptz",

        """
        alter table layer add constraint layer_symbology_is_bounded
          check (symbology is null or length(symbology) <= 262144)
        """);

    private static Migration CredentialMustChangeV22 => Migration.Expand(
        new SchemaVersion(22),
        "Mark a credential an administrator issued as one its owner must replace.",

        "alter table local_credential add column must_change boolean not null default false");

    /// <summary>
    /// A folder becomes a thing rather than a string on a service.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner request 2026-08-17: publish into a folder, or make one.</b>
    /// *"örneğin turkiye folderi. o zaman veri … /rest/services/turkiye/tr_il/featureserver
    /// diye gidecek"* — and then, looking at their reference's folder list: *"hosted da bir
    /// folder"*. Both halves need this table.
    /// </para>
    /// <para>
    /// <b>Because an empty folder has to be able to exist.</b> Until now a folder was a
    /// text column on <c>service</c>, so it existed exactly as long as something was in it:
    /// deleting the last service in <c>turkiye</c> deleted the folder, and creating one
    /// before publishing into it was impossible. That is the whole reason this is a table
    /// and not a validation rule.
    /// </para>
    /// <para>
    /// <b>And because the directory was lying by omission.</b> The root advertised
    /// <c>["hosted", "Utilities"]</c> as two constants in the host, so a service in any
    /// other folder was reachable at its URL and invisible to every client that browses the
    /// catalogue. A folder register is what lets that list be read rather than typed.
    /// </para>
    /// <para>
    /// <b>Case-insensitive on <c>lower(name)</c>, storing what the operator typed.</b>
    /// Migration 15 fixed the service index to match folders case-insensitively, so
    /// <c>Hosted</c> and <c>hosted</c> already had to be one folder; this keeps that true
    /// while letting the directory show <c>Turkiye</c> if that is how it was written.
    /// </para>
    /// <para>
    /// <b>Expand only, and deliberately no foreign key yet.</b> A key from
    /// <c>service.folder</c> to here would need every existing folder value normalised to
    /// one case first, which is a contract migration and a separate risk. So this seeds the
    /// register from what exists and the read path unions the two — nothing can disappear
    /// from the directory because a row is missing. The missing key is recorded as debt
    /// rather than left as an assumption.
    /// </para>
    /// </remarks>
    private static Migration FolderRegisterV18 => Migration.Expand(
        new SchemaVersion(18),
        "Folders become a register, so an empty one can exist and the directory can read them.",

        """
        create table folder (
            name        text        not null,
            created_at  timestamptz not null default now(),
            owner_principal_id uuid,
            constraint folder_name_is_addressable
              check (name <> '' and name !~ '[/\\?#%]' and length(name) <= 128)
        )
        """,

        // One folder per name regardless of case, matching how every service lookup
        // resolves a folder since migration 15.
        """
        create unique index folder_name_unique on folder (lower(name))
        """,

        // Seeded from what is already in use, so the register starts complete: the two
        // names the host had hard-coded, plus any folder a service or system service is
        // already in. `on conflict do nothing` because 'Utilities' arrives from both.
        """
        insert into folder (name)
        select distinct folder from service where folder is not null and folder <> ''
        on conflict do nothing
        """,

        """
        insert into folder (name)
        select distinct folder from system_service where folder is not null and folder <> ''
        on conflict do nothing
        """,

        """
        insert into folder (name) values ('hosted')
        on conflict do nothing
        """);

    /// <summary>
    /// The initial schema: the stamp itself, registered data sources, and
    /// published layers.
    /// </summary>
    private static Migration CatalogueV1 => Migration.Expand(
        new SchemaVersion(1),
        "Create the platform stamp, data source registrations and the layer catalogue.",

        // The stamp. Read before any other migration runs, so its absence is how
        // the migrator recognises an empty store (IPlatformSchemaStore.ReadStamp).
        // Single-row by constraint rather than by convention: two stamps would be
        // a store that disagrees with itself about what it is.
        """
        create table platform_schema (
            only_row               boolean     not null default true,
            applied_version        integer     not null,
            minimum_reader_version integer     not null,
            applied_at             timestamptz not null default now(),
            constraint platform_schema_pk primary key (only_row),
            constraint platform_schema_single_row check (only_row),
            constraint platform_schema_reader_not_ahead
                check (minimum_reader_version <= applied_version)
        )
        """,

        // A registered source. v1 is PostGIS only (Q-88), but the kind is stored
        // rather than assumed so that adding one later is a data change and not
        // a schema change.
        //
        // The connection secret is encrypted at rest with a key supplied
        // externally at startup (ADR-002 §4.7). key_version is here from the
        // start because independent review O7 found that rotation has no design
        // and that a restore across a rotation makes every credential
        // undecryptable with no diagnosis. Recording which key sealed a row is
        // what makes that diagnosable, and it cannot be added afterwards to rows
        // already written.
        """
        create table data_source (
            id                 uuid        not null primary key,
            name               text        not null unique,
            kind               text        not null,
            connection_secret  bytea       not null,
            key_version        integer     not null,
            created_at         timestamptz not null default now(),
            updated_at         timestamptz not null default now(),
            constraint data_source_kind_known check (kind in ('postgis')),
            constraint data_source_name_not_blank check (length(btrim(name)) > 0)
        )
        """,

        // A published layer over a table in a registered source.
        //
        // identity_column is declared, never inferred — Q-57. We do not
        // synthesise from row_number(), which is not stable across queries, and
        // we do not keep a side mapping table, which would be state about
        // somebody else's table and would drift on their first edit.
        //
        // geometry_type is declared rather than inferred from the data. ArcGIS
        // puts it in the response header before any row has been read, and a
        // layer whose query matches nothing still has a type — inferring from
        // the first feature would make an empty result untypeable.
        //
        // object_id_column is nullable, and its nullability is ADR-013 §2a made
        // physical: OGC API Features accepts a string id, ArcGIS FeatureServer
        // requires a unique integer. A registered table keyed by uuid or text is
        // servable natively and not through the ArcGIS surface. Null here means
        // exactly that, and the capability report reads it rather than
        // discovering it during a request.
        """
        create table layer (
            id                uuid        not null primary key,
            name              text        not null unique,
            data_source_id    uuid        not null references data_source (id) on delete restrict,
            schema_name       text        not null,
            table_name        text        not null,
            geometry_column   text        not null,
            srid              integer     not null,
            identity_column   text        not null,
            object_id_column  text        null,
            geometry_type     text        not null,
            is_hosted         boolean     not null,
            created_at        timestamptz not null default now(),
            updated_at        timestamptz not null default now(),
            constraint layer_name_not_blank check (length(btrim(name)) > 0),
            constraint layer_srid_positive check (srid > 0),
            constraint layer_geometry_type_known check (geometry_type in (
                'Point', 'MultiPoint', 'LineString', 'MultiLineString', 'Polygon', 'MultiPolygon')),
            constraint layer_table_unique unique (data_source_id, schema_name, table_name, geometry_column)
        )
        """,

        "create index layer_data_source_idx on layer (data_source_id)");

    /// <summary>
    /// Identity: principals, local credentials, sessions and API keys
    /// ([ADR-015](../../../docs/adr/ADR-015-authentication.md)).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>No role set is defined here.</b> Q-59 — what the roles are and what
    /// each may do — is open, and independent review O3 found that citing
    /// "administrators only" as a control while the term is undefined is not a
    /// control at all. The <em>shape</em> is created; the contents are not
    /// invented.
    /// </para>
    /// <para>
    /// <b>Nothing stores a token.</b> Sessions and API keys hold a hash. A table
    /// of live bearer tokens is a credential database, and the whole argument for
    /// opaque server-side tokens (ADR-015 §3) was that revocation should work —
    /// which is undermined if a database dump hands over every live credential.
    /// </para>
    /// </remarks>
    private static Migration IdentityV2 => Migration.Expand(
        new SchemaVersion(2),
        "Create principals, local credentials, sessions, API keys and the role shape.",

        // disabled_at rather than a boolean: when matters as much as whether,
        // and ADR-015 §3 promises an administrator can see and terminate.
        """
        create table principal (
            id           uuid        not null primary key,
            kind         text        not null,
            name         text        not null unique,
            display_name text        null,
            created_at   timestamptz not null default now(),
            disabled_at  timestamptz null,
            constraint principal_kind_known check (kind in ('user', 'service', 'anonymous')),
            constraint principal_name_not_blank check (length(btrim(name)) > 0)
        )
        """,

        // Anonymous is a principal (ADR-015 §2a), so it exists as a row rather
        // than as a null check scattered through the authorization code. Seeded
        // here because it is structural, not configuration.
        """
        insert into principal (id, kind, name, display_name)
        values ('00000000-0000-0000-0000-000000000001', 'anonymous', 'anonymous', 'Anonymous')
        """,

        // Separate from principal because most principals have no password: a
        // service authenticates with a key, an OIDC user authenticates elsewhere,
        // and anonymous authenticates not at all.
        //
        // algorithm and parameters are stored per row so that a future hardening
        // — Argon2id cost increase, or a different algorithm — can re-hash on
        // next login rather than invalidating every password at once.
        """
        create table local_credential (
            principal_id  uuid        not null primary key references principal (id) on delete cascade,
            algorithm     text        not null,
            parameters    jsonb       not null,
            password_hash bytea       not null,
            updated_at    timestamptz not null default now()
        )
        """,

        // token_hash, never the token. Unique so a hash collision or a duplicate
        // issue is a constraint violation rather than two live sessions.
        """
        create table session (
            id             uuid        not null primary key,
            principal_id   uuid        not null references principal (id) on delete cascade,
            token_hash     bytea       not null unique,
            created_at     timestamptz not null default now(),
            expires_at     timestamptz not null,
            revoked_at     timestamptz null,
            source_address inet        null,
            constraint session_expiry_after_creation check (expires_at > created_at)
        )
        """,

        "create index session_principal_idx on session (principal_id)",

        // Long-lived by nature, so scoped narrowly and revocable (ADR-015 §5).
        """
        create table api_key (
            id           uuid        not null primary key,
            principal_id uuid        not null references principal (id) on delete cascade,
            name         text        not null,
            token_hash   bytea       not null unique,
            created_at   timestamptz not null default now(),
            expires_at   timestamptz null,
            revoked_at   timestamptz null,
            last_used_at timestamptz null,
            constraint api_key_name_unique_per_principal unique (principal_id, name)
        )
        """,

        // The shape only. Q-59 decides what roles exist and what each carries;
        // inventing them here would be the "administrators only" problem review
        // O3 named — a control resting on a term nobody has defined.
        """
        create table role (
            name        text not null primary key,
            description text not null,
            constraint role_name_not_blank check (length(btrim(name)) > 0)
        )
        """,

        """
        create table principal_role (
            principal_id uuid        not null references principal (id) on delete cascade,
            role_name    text        not null references role (name) on delete restrict,
            granted_at   timestamptz not null default now(),
            granted_by   uuid        null references principal (id) on delete set null,
            constraint principal_role_pk primary key (principal_id, role_name)
        )
        """,

        // Rate limiting state, in the store rather than in memory. Two reasons,
        // and the second is the one that decides it: a restart must not clear an
        // attacker's budget, and ADR-007's deployment model allows more than one
        // worker, where in-memory counters mean the limit is really N times what
        // it says.
        //
        // The name attempted is recorded, not a principal id, because a guess at
        // a name that does not exist must be counted too — counting only real
        // accounts turns the endpoint into a free enumeration oracle.
        """
        create table login_attempt (
            id             uuid        not null primary key,
            attempted_name text        not null,
            source_address inet        null,
            attempted_at   timestamptz not null default now(),
            succeeded      boolean     not null
        )
        """,

        // Both indexes carry attempted_at because every read is windowed. A
        // lookup by name alone would scan an ever-growing history to answer a
        // question about the last fifteen minutes.
        "create index login_attempt_name_idx on login_attempt (attempted_name, attempted_at)",
        "create index login_attempt_address_idx on login_attempt (source_address, attempted_at)",

        // ADR-015 §6. In the store rather than in memory because condition 4
        // requires the token to survive a restart that happens mid-setup and
        // still be single-use: an in-memory token would be reissued on restart,
        // which is a second valid token rather than the same one.
        //
        // used_at is what makes it single-use, and it is set in the same
        // transaction as the administrator it creates.
        """
        create table setup_token (
            id         uuid        not null primary key,
            token_hash bytea       not null unique,
            created_at timestamptz not null default now(),
            expires_at timestamptz not null,
            used_at    timestamptz null,
            constraint setup_token_expiry_after_creation check (expires_at > created_at)
        )
        """);

    /// <summary>
    /// The role set ADR-018 §2 decides.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>A separate migration rather than an edit to <see cref="IdentityV2"/>,
    /// and the reason is not the append-only rule</b> — that rule does not bind
    /// until v1.0.0 and the class remarks say so. It is that the role set is
    /// <c>INFERRED</c> (ADR-018 condition 1) and may change on one sentence from
    /// the project owner. Keeping it in its own migration means amending it
    /// touches one place, and it gives the version handshake a real 2 → 3
    /// upgrade to perform against a store that already exists.
    /// </para>
    /// <para>
    /// <b>Expand, and <c>minimum_reader_version</c> stays 1.</b> It only inserts
    /// rows. A server built against schema 2 reads this store perfectly well —
    /// it simply ignores rows in a table it never queries — so nothing here
    /// closes the rollback window (ADR-016 §4a).
    /// </para>
    /// <para>
    /// <b>Anonymous is granted nothing</b> (ADR-018 §3). A fresh server publishes
    /// nothing to the unauthenticated, and making a portal public is one grant.
    /// This is a behaviour change and it will look like a regression: until now
    /// every published layer was world-readable. The failure modes are not
    /// symmetric — a public portal that needs a grant is found in a minute by
    /// the person setting it up, and a private dataset that was public by
    /// default is found by someone else.
    /// </para>
    /// </remarks>
    /// <summary>
    /// The role set and user types of ADR-018, which are ArcGIS Portal's.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Amended 2026-08-14, one day after it was written</b>, when the owner
    /// directed that we adopt Portal's role and user-type capability matrix
    /// rather than the four roles we had invented. The previous version of this
    /// migration said in as many words that keeping the role seed in its own
    /// migration meant amending it would touch one place. This is that.
    /// </para>
    /// <para>
    /// Editing a shipped migration is correct before v1.0.0 and the class
    /// remarks say why: the only stores that have run it are ours.
    /// </para>
    /// <para>
    /// <b>Expand, and <c>minimum_reader_version</c> stays 1.</b> It inserts
    /// rows and adds one nullable column with a default, so a server built
    /// against an earlier schema still reads this store.
    /// </para>
    /// </remarks>
    private static Migration RolesV3 => Migration.Expand(
        new SchemaVersion(3),
        "Seed the ArcGIS Portal role set and user types from ADR-018.",
        RoleAndUserTypeStatements());

    /// <summary>
    /// The role and user-type rows, generated from the code that resolves them.
    /// </summary>
    /// <remarks>
    /// <b>Generated rather than typed.</b> The names exist in two places — the
    /// code that resolves privileges, and the rows a grant references — and two
    /// hand-maintained copies of one fact eventually disagree. When they do, a
    /// grant names something the server does not know, and the principal
    /// silently loses what it carried rather than getting an error.
    /// </remarks>
    private static string[] RoleAndUserTypeStatements()
    {
        List<string> statements = [];

        foreach (string role in Roles.All)
        {
            statements.Add(
                $"insert into role (name, description) values ('{Literal(role)}', "
                + $"'{Literal(Roles.DescriptionOf(role))}')");
        }

        // ADR-018 3a. A ceiling on what any role may confer, enforced so that
        // importing a Portal deployment (Q-16) cannot silently widen what the
        // source system granted.
        statements.Add(
            """
            create table user_type (
                name        text not null primary key,
                description text not null,
                constraint user_type_name_not_blank check (length(btrim(name)) > 0)
            )
            """);

        // The four this migration has always written: a type added later is its own migration's (ADR-284, 135), so a
        // store built today and one built in 2026-08 hold the same rows after this step.
        foreach (string userType in (string[])[UserTypes.Viewer, UserTypes.Editor, UserTypes.Creator, UserTypes.Unrestricted])
        {
            statements.Add(
                $"insert into user_type (name, description) values ('{Literal(userType)}', "
                + $"'{Literal(UserTypes.DescriptionOf(userType))}')");
        }

        // Nullable with a default rather than not-null: a principal row written
        // by an older server must remain readable, and the default is the
        // no-ceiling type so nothing is withheld by accident.
        statements.Add(
            $"""
            alter table principal add column user_type text not null
              default '{Literal(UserTypes.Unrestricted)}'
              references user_type (name) on delete restrict
            """);

        return [.. statements];
    }

    private static string Literal(string value) =>
        value.Contains('\'', StringComparison.Ordinal)
            ? throw new InvalidOperationException(
                $"'{value}' contains a quote. These values are written into migration SQL as "
                + "literals, so this would need parameterised migrations rather than an escape.")
            : value;

    private static Migration AuditV4 => Migration.Expand(
        new SchemaVersion(4),
        "Create the administrative audit trail.",

        """
        create table audit_event (
            id             uuid        not null primary key,
            occurred_at    timestamptz not null default now(),
            principal_id   uuid        null references principal (id) on delete set null,
            principal_name text        not null,
            source_address inet        null,
            action         text        not null,
            resource       text        null,
            detail         jsonb       not null default '{}'::jsonb,
            succeeded      boolean     not null,
            constraint audit_event_action_not_blank check (length(btrim(action)) > 0)
        )
        """,

        // Newest first is the only order anyone reads an audit trail in.
        "create index audit_event_time_idx on audit_event (occurred_at desc)",

        // "What did this account do" and "what happened to this layer" are the
        // two questions asked, so both get an index rather than a scan.
        "create index audit_event_principal_idx on audit_event (principal_id, occurred_at desc)",
        "create index audit_event_resource_idx on audit_event (resource, occurred_at desc)");

    /// <summary>
    /// Ownership and sharing on layers (ADR-018 §3b).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>This is how reading works</b>, not an enhancement to it. Portal has no
    /// read privilege: whether a caller may see an item comes from the item's
    /// owner and scope. Adopting Portal's matrix therefore made the sharing axis
    /// due immediately, having been deferred one day earlier.
    /// </para>
    /// <para>
    /// <b>Existing layers become private</b>, which is the safe direction and
    /// will look like a regression to whoever published them. ADR-018 condition
    /// 4 requires the upgrade to say so rather than let it be discovered.
    /// </para>
    /// <para>
    /// The scope is text, not an enum type, so Portal's fourth scope — shared
    /// with a group — arrives without a new column. <b>Not without a migration, which this
    /// comment claimed until 2026-08-18:</b> the check constraint written three lines below
    /// lists exactly three values, so the fourth scope needs it widened. That is expand-only
    /// and cheap — the wrong part was the claim that nothing schema-shaped is needed.
    /// </para>
    /// </remarks>
    private static Migration SharingV5 => Migration.Expand(
        new SchemaVersion(5),
        "Add ownership and sharing scope to layers.",

        // No owner for a layer registered before ownership existed. Null rather
        // than assigning one arbitrarily: an owner nobody chose is a lie the
        // audit trail would then repeat.
        "alter table layer add column owner_principal_id uuid null "
        + "references principal (id) on delete set null",

        """
        alter table layer add column sharing text not null default 'private'
        """,

        """
        alter table layer add constraint layer_sharing_known
          check (sharing in ('private', 'organization', 'public'))
        """,

        // Every read filters on this, and a portal with one public layer among
        // a thousand private ones should not scan them all to find it.
        "create index layer_sharing_idx on layer (sharing)");

    /// <summary>
    /// Service status: started or stopped (ADR-020 §3).
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Not the sharing scope.</b> Sharing answers <em>who may see this</em>
    /// and status answers <em>does it run at all</em>. Making a service
    /// unavailable by marking it private would hide it from everybody except
    /// its owner and administrators — who would then still hit a source that is
    /// mid-rebuild — and it would overwrite the sharing setting that has to be
    /// restored afterwards.
    /// </para>
    /// <para>
    /// <b>Default started.</b> A layer that has just been published is one
    /// somebody wanted; a second call to turn it on would make publishing a
    /// two-step operation for no benefit.
    /// </para>
    /// </remarks>
    private static Migration StatusV6 => Migration.Expand(
        new SchemaVersion(6),
        "Add operational status to layers.",

        "alter table layer add column status text not null default 'started'",

        """
        alter table layer add constraint layer_status_known
          check (status in ('started', 'stopped'))
        """);

    /// <summary>
    /// Marks which registered source is the datastore, so <c>is_hosted</c> can
    /// stop being a column nobody ever sets.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The bug this repairs.</b> <c>layer.is_hosted</c> has existed since
    /// version 1 and every insert wrote <c>false</c>. Nothing could ever be
    /// hosted, which made [Q-67]'s rule — vector tiles come only from hosted
    /// data — refuse every layer in existence. The VectorTileServer surface was
    /// built, correct, and unreachable.
    /// </para>
    /// <para>
    /// <b>Hosted is derived, not declared.</b> A layer is hosted when its data
    /// lives in the datastore, and the datastore is a specific registered
    /// source rather than a property somebody ticks at publish time. Deriving it
    /// means the two facts cannot drift: there is no way to publish against an
    /// external Oracle and mark it hosted, and no way to move a table into the
    /// datastore and forget to.
    /// </para>
    /// <para>
    /// <b>At most one.</b> The partial unique index is the whole guarantee —
    /// [ADR-019](../../../docs/adr/ADR-019-portal-server-split.md) fuses one
    /// datastore into the product and [Q-69] makes it mandatory, so two would
    /// mean *hosted* had two answers and Q-67's rule had none.
    /// </para>
    /// <para>
    /// <b>Expand, so the reader floor does not move.</b> The column has a
    /// default and the index is partial; a version 6 reader ignores both and
    /// keeps working, which is what makes this safe to apply before every node
    /// is upgraded.
    /// </para>
    /// </remarks>
    private static Migration DatastoreV7 => Migration.Expand(
        new SchemaVersion(7),
        "Mark which registered source is the datastore, so hosted data can exist.",

        "alter table data_source add column is_datastore boolean not null default false",

        """
        create unique index data_source_one_datastore
          on data_source ((true)) where is_datastore
        """);

    /// <summary>
    /// Gives every layer an attachment quota, because attachments cannot ship
    /// without one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-013](../../../docs/adr/ADR-013-feature-service-data-model.md) §4e
    /// states this as a precondition, not a follow-up:</b> the datastore is
    /// mandatory and is about to contain arbitrary user binaries, so its backup
    /// size stops being a function of feature count and grows without bound.
    /// *"Per-layer quotas are the control, and they must exist before
    /// attachments ship rather than after the first full disk."*
    /// </para>
    /// <para>
    /// <b>One gigabyte, and it is a starting point rather than a finding.</b> It
    /// is large enough that a few thousand photographs fit and small enough that
    /// a runaway upload loop is noticed before it fills a volume. Per-layer so
    /// one layer cannot consume the appliance; adjustable because the right
    /// number is a property of the deployment and nobody here knows it.
    /// </para>
    /// <para>
    /// <b>Expand.</b> A column with a default; a version 7 reader ignores it
    /// entirely, so <c>minimum_reader_version</c> does not move.
    /// </para>
    /// </remarks>
    private static Migration AttachmentQuotaV8 => Migration.Expand(
        new SchemaVersion(8),
        "Give every layer an attachment quota, which ADR-013 §4e requires before attachments ship.",

        "alter table layer add column attachment_quota_bytes bigint not null default 1073741824",

        """
        alter table layer add constraint layer_attachment_quota_not_negative
          check (attachment_quota_bytes >= 0)
        """);

    /// <summary>
    /// Declared relationships between layers.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Declared, not reverse-engineered</b> —
    /// [ADR-013](../../../docs/adr/ADR-013-feature-service-data-model.md) §3.
    /// Reading relationship classes out of a geodatabase's <c>GDB_ITEMS</c>
    /// tables is reverse-engineering Esri internals, which CLAUDE.md §5 forbids;
    /// it only works when the source is a geodatabase, which most PostGIS
    /// schemas are not; and it breaks silently whenever Esri changes the layout.
    /// </para>
    /// <para>
    /// <b>Which makes this strictly more capable than the model it replaces.</b>
    /// An administrator can relate two ordinary tables that were never designed
    /// to be related, on any supported database, with no geodatabase anywhere.
    /// </para>
    /// <para>
    /// <b>The keys are column names, and nothing here can check them.</b> A
    /// declaration is metadata; whether <c>parcels.parcel_id</c> actually joins
    /// to <c>owners.parcel_id</c> is a fact about two tables this row does not
    /// see. §7's condition is that publish validates it, and that validation
    /// lives in the admin API where both tables can be reached.
    /// </para>
    /// <para>
    /// <b>Expand.</b> A new table only; nothing existing is touched, so
    /// <c>minimum_reader_version</c> stays where it is and a version 8 reader
    /// runs unchanged — it simply reports no relationships.
    /// </para>
    /// </remarks>
    private static Migration RelationshipsV9 => Migration.Expand(
        new SchemaVersion(9),
        "Declared relationships between layers (ADR-013 §3).",

        """
        create table relationship (
            id                uuid        not null primary key,
            name              text        not null unique,
            origin_layer_id   uuid        not null references layer (id) on delete cascade,
            origin_key        text        not null,
            related_layer_id  uuid        not null references layer (id) on delete cascade,
            related_key       text        not null,
            cardinality       text        not null,
            composite         boolean     not null default false,
            created_at        timestamptz not null default now(),
            constraint relationship_cardinality_known
              check (cardinality in ('OneToOne', 'OneToMany')),
            constraint relationship_name_not_blank
              check (length(btrim(name)) > 0),
            constraint relationship_not_reflexive
              check (origin_layer_id <> related_layer_id or origin_key <> related_key)
        )
        """,

        // Both directions are queried — a client asks for a parcel's owners and
        // for an owner's parcels — and without these each is a sequential scan
        // of the relationship table on every request.
        "create index relationship_origin on relationship (origin_layer_id)",
        "create index relationship_related on relationship (related_layer_id)");

    /// <summary>
    /// Services that are not layers, so they can be shared like everything else.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner correction, 2026-08-15: "geometry server is also a service."</b>
    /// Until now sharing was a property of a <em>layer</em>, and GeometryServer —
    /// which has no layer — was therefore governed by nothing at all and reachable
    /// anonymously. That was not a decision; it was a gap nobody had named,
    /// because the authorization model was built around content and the geometry
    /// service is not content.
    /// </para>
    /// <para>
    /// <b>One table, and the same three scopes.</b> A system service is private,
    /// organisation-wide or public exactly as a layer is
    /// ([ADR-018](../../../docs/adr/ADR-018-authorization-and-roles.md) §3b), so
    /// an administrator has one concept to learn rather than two.
    /// </para>
    /// <para>
    /// <b>Seeded organisation-wide rather than public.</b> ADR-018's default is
    /// closed, and *private* is meaningless for a service with no owner — there
    /// would be nobody it was private to. Organisation-wide is the closed default
    /// that still leaves the service usable, and an administrator can open it.
    /// </para>
    /// <para>
    /// <b>Expand.</b> A new table and one seeded row; nothing existing is touched.
    /// </para>
    /// </remarks>
    private static Migration SystemServicesV10 => Migration.Expand(
        new SchemaVersion(10),
        "Services that are not layers, so GeometryServer can be shared like everything else.",

        """
        create table system_service (
            name        text        not null primary key,
            kind        text        not null,
            folder      text,
            sharing     text        not null default 'private',
            updated_at  timestamptz not null default now(),
            constraint system_service_sharing_known
              check (sharing in ('private', 'organization', 'public'))
        )
        """,

        """
        insert into system_service (name, kind, folder, sharing)
        values ('Geometry', 'GeometryServer', 'Utilities', 'organization')
        """);

    /// <summary>
    /// A service becomes a container of layers, which is what a service is.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner correction, 2026-08-15: "a service is a combination of layers
    /// actually. so multiple layers can be shown as a service."</b> Until now
    /// one published layer <em>was</em> one service, and the assumption was
    /// wired in hard enough to be visible in the URLs: every route in the server
    /// ended in <c>/0</c>, because there could never be a layer 1.
    /// </para>
    /// <para>
    /// <b>The old model was not a simplification, it was a different product.</b>
    /// ArcGIS's unit of publication, sharing, naming and stopping is the
    /// <em>service</em>; layers are what a service contains. Somebody publishing
    /// three related layers — points, lines, fences — publishes one service with
    /// three layers, and every client adds it as one thing. One-layer-per-service
    /// makes them add three unrelated services and gives an administrator three
    /// sharing switches to keep in step.
    /// </para>
    /// <para>
    /// <b>Sharing, status, folder and owner move to the service, and only to the
    /// service.</b> A service with three layers and three sharing scopes has no
    /// answer to "who may see this service", so those columns cannot stay on the
    /// layer and also mean anything. The layer's copies are left in place by this
    /// migration and read by nothing — see the warning below.
    /// </para>
    /// <para>
    /// <b>Expand, and the backfill is the point.</b> Every existing layer gets a
    /// service of its own name, in the folder its data implies, carrying its
    /// sharing, status and owner — so every URL that worked before this migration
    /// works after it, at the same address, with the same authorization. The new
    /// model contains the old one exactly.
    /// </para>
    /// <para>
    /// <b>Two sources of truth exist between this migration and its contract, and
    /// that is a real hazard rather than a formality.</b> The <c>is_hosted</c>
    /// column is the cautionary tale in this very file: it stayed writable, drifted
    /// to false everywhere, and silently disabled every vector tile service. The
    /// defence here is that <c>layer.sharing</c> and <c>layer.status</c> are read
    /// by nothing after this migration — the catalogue query selects the service's
    /// columns — so a stale value cannot be believed. Dropping them is a contract
    /// migration and is tracked as <b>D-29</b>.
    /// </para>
    /// </remarks>
    private static Migration ServicesV11 => Migration.Expand(
        new SchemaVersion(11),
        "A service contains layers, so three related layers can be published as one service.",

        """
        create table service (
            id           uuid        not null primary key,
            name         text        not null,
            folder       text,
            kind         text        not null default 'FeatureServer',
            description  text,
            owner_principal_id uuid,
            sharing      text        not null default 'private',
            status       text        not null default 'started',
            created_at   timestamptz not null default now(),
            updated_at   timestamptz not null default now(),
            constraint service_sharing_known
              check (sharing in ('private', 'organization', 'public')),
            constraint service_status_known
              check (status in ('started', 'stopped'))
        )
        """,

        // Unique per folder rather than globally: /rest/services/roads and
        // /rest/services/hosted/roads are two addresses and may be two services.
        // A null folder is the root, and null is not distinct from null here, so
        // the root cannot hold two services of one name either.
        """
        create unique index service_name_in_folder
          on service (coalesce(folder, ''), lower(name))
        """,

        "alter table layer add column service_id uuid references service (id)",

        // The number in the URL. Unique within a service, and it is what
        // /FeatureServer/{id} resolves against.
        "alter table layer add column layer_index integer",

        // One service per existing layer, keeping its name, folder, sharing,
        // status and owner — so nothing moves and no URL changes.
        """
        insert into service (id, name, folder, kind, owner_principal_id, sharing, status)
        select
            gen_random_uuid(),
            l.name,
            case when d.is_datastore then 'hosted' else null end,
            'FeatureServer',
            l.owner_principal_id,
            l.sharing,
            l.status
        from layer l
        join data_source d on d.id = l.data_source_id
        """,

        """
        update layer l
        set service_id = s.id, layer_index = 0
        from service s
        where s.name = l.name
          and s.folder is not distinct from
              (select case when d.is_datastore then 'hosted' else null end
               from data_source d where d.id = l.data_source_id)
        """,

        "alter table layer alter column service_id set not null",
        "alter table layer alter column layer_index set not null",

        """
        alter table layer add constraint layer_index_unique_in_service
          unique (service_id, layer_index)
        """,

        "create index layer_service_idx on layer (service_id)",
        "create index service_sharing_idx on service (sharing)",

        // The layer name is no longer the service address, so it no longer needs
        // to be unique across the whole server — two services may each have a
        // layer called "Parcels". It stays unique within its service.
        "alter table layer drop constraint layer_name_key",

        """
        alter table layer add constraint layer_name_unique_in_service
          unique (service_id, name)
        """);

    /// <summary>
    /// Group layers: a service's layer list becomes a tree.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner request, 2026-08-15: "enable group layers also."</b> The
    /// screenshot behind the previous correction showed exactly this — one
    /// service whose first entry contained three others — and the previous
    /// migration flattened it, on the mistaken grounds that group layers were a
    /// MapServer concept. ArcGIS documents <c>type: "Group Layer"</c> with
    /// <c>subLayerIds</c> for feature services too.
    /// </para>
    /// <para>
    /// <b>A group layer holds no data, so it is not a row in <c>layer</c>.</b>
    /// Putting it there would mean making <c>data_source_id</c>,
    /// <c>schema_name</c>, <c>table_name</c>, <c>geometry_column</c> and
    /// <c>srid</c> nullable — five columns that are currently guaranteed and
    /// that every reader would then have to defend against — to store a row that
    /// is a name and a parent. The tables are separate and the thing they share
    /// is the number.
    /// </para>
    /// <para>
    /// <b>Which makes index allocation the real problem, and
    /// <c>next_layer_index</c> the answer.</b> Two tables cannot share a unique
    /// constraint, so nothing at the database level would stop a group and a
    /// feature layer both taking index 3 — and <c>/FeatureServer/3</c> would then
    /// be ambiguous. Computing <c>max(index) + 1</c> across both tables reads
    /// correct and races: two concurrent publishes see the same maximum. A
    /// counter on the service row makes allocation a single <c>update … returning</c>,
    /// which takes a row lock and therefore serialises. It also gives
    /// <em>never reused</em> for free — the counter does not go backwards when a
    /// layer is removed, and a saved web map that stored index 2 can never be
    /// silently repointed at something new.
    /// </para>
    /// <para>
    /// <b>Cycles are impossible by construction rather than by a check.</b> A
    /// parent must already exist when its child is created — that is what the
    /// foreign key says — and nothing can be re-parented. A cycle needs one of
    /// those two to be false. If re-parenting is ever added, it needs its own
    /// guard, and this paragraph is where to look for why.
    /// </para>
    /// <para>
    /// <b>Expand.</b> One new table and two new columns; the counter is
    /// backfilled from what each service already has, so nothing is renumbered.
    /// </para>
    /// </remarks>
    private static Migration GroupLayersV12 => Migration.Expand(
        new SchemaVersion(12),
        "Group layers, so a service's layer list can be a tree as ArcGIS's is.",

        "alter table service add column next_layer_index integer not null default 0",

        """
        update service s
        set next_layer_index =
            coalesce((select max(l.layer_index) + 1 from layer l where l.service_id = s.id), 0)
        """,

        """
        create table group_layer (
            id                 uuid        not null primary key,
            service_id         uuid        not null references service (id) on delete cascade,
            layer_index        integer     not null,
            name               text        not null,
            parent_layer_index integer,
            created_at         timestamptz not null default now(),
            constraint group_layer_name_not_blank check (length(btrim(name)) > 0),
            constraint group_layer_index_unique unique (service_id, layer_index),
            constraint group_layer_not_its_own_parent check (parent_layer_index <> layer_index)
        )
        """,

        // The parent of anything is a group layer, and the database says so.
        // Without this a client could be handed a subLayerIds list naming a
        // feature layer as a container, which no client knows how to draw.
        """
        alter table group_layer add constraint group_layer_parent_is_a_group
          foreign key (service_id, parent_layer_index)
          references group_layer (service_id, layer_index)
        """,

        "alter table layer add column parent_layer_index integer",

        """
        alter table layer add constraint layer_parent_is_a_group
          foreign key (service_id, parent_layer_index)
          references group_layer (service_id, layer_index)
        """,

        "create index group_layer_service_idx on group_layer (service_id)");

    /// <summary>
    /// How long a layer's tiles stay fresh, set by whoever knows.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>D-25, and [ADR-010](../../../docs/adr/ADR-010-caching.md) §5.3 asked
    /// for this from the start.</b> Tile cache lifetime was one global number —
    /// an hour — applied to a cadastral reference layer and a live incident
    /// layer alike. A-028 records why that cannot work: volatility is domain
    /// knowledge nobody but the administrator has.
    /// </para>
    /// <para>
    /// <b>Nullable, and null is not zero.</b> Null means <em>this layer has
    /// never been told</em>, and the server's configured default applies. A
    /// zero would mean <em>never cache</em>, which is a real and different
    /// answer that an administrator may want for a layer that changes
    /// continuously.
    /// </para>
    /// <para>
    /// <b>On the layer rather than the service.</b> Tiles are cached per layer
    /// and volatility is a property of the data, not of the container — a
    /// service may hold a monthly boundary layer beside a live sensor layer,
    /// and one number for both is the problem being fixed rather than a
    /// smaller version of it.
    /// </para>
    /// <para><b>Expand.</b> One nullable column; nothing existing is touched.</para>
    /// </remarks>
    private static Migration TileLifetimeV13 => Migration.Expand(
        new SchemaVersion(13),
        "Per-layer tile cache lifetime, so volatility is set by whoever knows it.",

        "alter table layer add column cache_seconds integer",

        """
        alter table layer add constraint layer_cache_seconds_not_negative
          check (cache_seconds is null or cache_seconds >= 0)
        """);

    /// <summary>
    /// A cartographic style a person wrote, instead of one this server guessed.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The generated style is a placeholder and always was.</b> Every polygon
    /// layer came out the same blue, drawn in publication order, with no labels
    /// because there were no glyphs to draw them with (that half is
    /// [ADR-027](../../../docs/adr/ADR-027-glyphs-and-sprites.md)). Choosing a
    /// colour is not a decision a server can make: it depends on what the layer
    /// means, what it sits on top of, and who is looking at it.
    /// </para>
    /// <para>
    /// <b>Text, not jsonb, and that is deliberate.</b> A style is a document
    /// somebody authored and will read again. <c>jsonb</c> normalises whitespace,
    /// reorders keys and collapses duplicates, so what came back would not be
    /// what was sent — and a cartographer diffing their style against the one
    /// the server returned would find spurious changes every time. Validity is
    /// checked before the write instead, which is where the caller can be told
    /// what is wrong with it.
    /// </para>
    /// <para>
    /// <b>On the service, because that is what a style describes.</b> A style
    /// names source layers and orders them; half a style per layer is not a
    /// thing that renders.
    /// </para>
    /// <para><b>Expand.</b> Two nullable columns; nothing existing is touched,
    /// and a service with no style keeps getting the generated one.</para>
    /// </remarks>
    private static Migration ServiceStyleV14 => Migration.Expand(
        new SchemaVersion(14),
        "A stored cartographic style per service, replacing the generated default.",

        "alter table service add column style text",

        "alter table service add column style_updated_at timestamptz",

        // A style large enough to matter is a style somebody generated by
        // accident. Real ones are tens of kilobytes; the cap is high enough
        // never to be met on purpose and low enough that the column cannot
        // become a place to store something else.
        """
        alter table service add constraint service_style_is_bounded
          check (style is null or length(style) <= 1048576)
        """);

    /// <summary>
    /// The service name index becomes case-insensitive on the folder too.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>The index and the lookup disagreed, and the lookup is the one callers
    /// experience.</b> Migration 11 created
    /// <c>unique (coalesce(folder, ''), lower(name))</c> — case-insensitive on
    /// the name and case-<em>sensitive</em> on the folder. Every read asks
    /// <c>coalesce(lower(folder), '') = coalesce(lower(@folder), '')</c>, which
    /// is case-insensitive on both. So the constraint permitted
    /// <c>Hosted/parcels</c> and <c>hosted/parcels</c> as two services, and the
    /// lookup then matched both and returned whichever row came first.
    /// </para>
    /// <para>
    /// <b>That is a correctness defect and not only a tidiness one.</b> The two
    /// services can carry different sharing scopes, so the same URL could
    /// resolve to the public one or the private one depending on row order —
    /// which means an anonymous caller sees it or gets a 404 for reasons nobody
    /// can predict or explain. Folders are taken from the administrator's
    /// request rather than generated, so creating the pair needs no trick.
    /// Reproduced against a real Postgres before this was written: both inserts
    /// succeeded and the lookup matched two rows.
    /// </para>
    /// <para>
    /// <b>The lookup wins the disagreement, deliberately.</b> An ArcGIS REST
    /// address is matched case-insensitively in practice, and the server already
    /// behaves that way at every URL; it is the constraint underneath that was
    /// the odd one out. Making the index agree with the behaviour is the smaller
    /// change and it is the one that removes the ambiguity rather than moving
    /// it.
    /// </para>
    /// <para>
    /// <b>Expand, and it refuses rather than half-applies.</b> Building the new
    /// unique index fails outright if a deployment already holds a colliding
    /// pair — which is the correct outcome: two services that were legal
    /// yesterday and ambiguous today need an administrator to say which one
    /// survives, and a migration must not choose. The check before it exists to
    /// make that failure say so in words rather than as a duplicate-key error on
    /// an index name nobody recognises.
    /// </para>
    /// <para>
    /// <b>The old index is dropped in the same step, and that is expand rather
    /// than contract</b> because nothing reads an index by name: a reader
    /// running the previous build issues the same SQL and the planner picks
    /// whatever exists. Keeping both would leave the case-sensitive uniqueness
    /// in force, which is the thing being removed.
    /// </para>
    /// </remarks>
    private static Migration FolderCaseV15 => Migration.Expand(
        new SchemaVersion(15),
        "Folder names are matched case-insensitively, as every read already assumed.",

        // Named, so the failure explains itself. Without this the migration
        // fails on create-index with "could not create unique index ...
        // Key (coalesce(folder, ''), lower(name))=(...) is duplicated", which
        // says nothing about what an administrator should do next.
        """
        do $$
        declare
            clash text;
        begin
            select string_agg(distinct coalesce(folder, '') || '/' || name, ', ')
              into clash
            from service
            group by coalesce(lower(folder), ''), lower(name)
            having count(*) > 1;

            if clash is not null then
                raise exception
                    'Two or more services differ only in the case of their folder or name: %. '
                    'Until now the catalogue permitted that and every lookup matched both, '
                    'returning whichever row came first. Rename or remove one of each pair, '
                    'then run this migration again. It cannot choose for you: the pair may '
                    'carry different sharing scopes.', clash;
            end if;
        end $$
        """,

        """
        create unique index service_name_in_folder_ci
          on service (coalesce(lower(folder), ''), lower(name))
        """,

        "drop index service_name_in_folder");

    /// <summary>
    /// A service's configured capability ceiling, and a timeout it may lower.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Every column is nullable, and null is the whole compatibility
    /// story.</b> Null means *unset* — the service offers whatever its data
    /// supports and its caller's privileges allow, which is exactly what every
    /// service did before this migration existed. So this is additive in the
    /// strongest sense: no row changes, no default changes behaviour, and a
    /// reader that does not know about these columns produces the same documents
    /// it produced yesterday. ADR-031 condition 4 asks for that to be proven
    /// rather than asserted, and it is provable precisely because null is the
    /// default.
    /// </para>
    /// <para>
    /// <b>Two nullable booleans rather than a set of face names.</b> A
    /// <c>text[]</c> of faces reads well and cannot be constrained without a
    /// trigger; two columns can be checked, and there are two faces because
    /// v1-scope says there are two. A third face becomes a third column and a
    /// migration, which is the right cost for adding a protocol.
    /// </para>
    /// <para>
    /// <b>The ceiling is a set and is constrained to known names.</b> An
    /// unrecognised capability in this column would be silently dropped by the
    /// intersection — the failure mode where a service looks configured and is
    /// not — so the constraint refuses it at write time instead. The names are
    /// ArcGIS's, because that is the vocabulary the document speaks; mapping them
    /// to our privileges happens in one place in the host.
    /// </para>
    /// <para>
    /// <b>The timeout is milliseconds and has a floor.</b> ADR-007 §4.8 makes a
    /// per-connection <c>statement_timeout</c> mandatory and D-42 is the record of
    /// that control being removable by accident, in the permissive direction. A
    /// service may ask for less time than its source allows; the check stops a
    /// zero, which PostgreSQL reads as *no limit* and which would therefore turn
    /// this knob into the hole D-42 closed.
    /// </para>
    /// </remarks>
    private static Migration ServiceCapabilitiesV16 => Migration.Expand(
        new SchemaVersion(16),
        "A service carries a capability ceiling and a statement timeout it may lower (ADR-031).",

        """
        alter table service
          add column serves_features      boolean,
          add column serves_tiles         boolean,
          add column capability_ceiling    text[],
          add column statement_timeout_ms  integer
        """,

        """
        alter table service
          add constraint service_capability_ceiling_known check (
            capability_ceiling is null
            or capability_ceiling <@ array['Query','Create','Update','Delete','Extract']::text[]
          )
        """,

        // Positive and bounded. The upper bound is a day: a statement a service
        // permits to run longer than that is not a query anybody is waiting for,
        // and the number exists so a typo of an extra zero is refused rather than
        // stored.
        """
        alter table service
          add constraint service_statement_timeout_positive check (
            statement_timeout_ms is null
            or (statement_timeout_ms > 0 and statement_timeout_ms <= 86400000)
          )
        """);

    /// <summary>
    /// What a request may cost a service: rows, bytes in, bytes out, edits.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Q-113's other five knobs, and the reason they are one migration rather
    /// than five.</b> Every one of them bounds the cost of a single request, they
    /// are set on the same screen, and an operator who wants one usually wants the
    /// neighbouring one — splitting them would be five migrations to reach one
    /// coherent state.
    /// </para>
    /// <para>
    /// <b>Null is unset, as in migration 16, and that is what keeps it additive.</b>
    /// A null max record count means the server's own figure applies, which is what
    /// every service does today.
    /// </para>
    /// <para>
    /// <b>"Max features per layer" is deliberately not a sixth column.</b> The peer's
    /// screen offers it beside a max record count, and on a service whose layers are
    /// queried one at a time it is the same ceiling stated twice — two knobs over one
    /// fact, which ADR-031 §2b refused for sharing and refuses here for the same
    /// reason. If a per-layer ceiling is ever wanted it belongs on the layer row, not
    /// as a second service-level number that can disagree with this one.
    /// </para>
    /// <para>
    /// <b>Bytes are <c>bigint</c> and rows are <c>integer</c></b>, because a payload
    /// ceiling above two gigabytes is a legitimate thing to write and a row count
    /// above two billion is not.
    /// </para>
    /// </remarks>
    private static Migration ServiceCostCeilingsV17 => Migration.Expand(
        new SchemaVersion(17),
        "A service bounds what one request may cost it: rows, bytes in, bytes out, edits (Q-113).",

        """
        alter table service
          add column max_record_count          integer,
          add column default_record_count      integer,
          add column max_response_bytes        bigint,
          add column max_request_bytes         bigint,
          add column max_edits_per_transaction integer
        """,

        // Positive, and the default may not exceed the maximum — a service whose
        // default page is larger than its own ceiling is a configuration that
        // contradicts itself, and the database is where that cannot be stored
        // rather than where it is later detected.
        """
        alter table service
          add constraint service_record_counts_sane check (
            (max_record_count is null or max_record_count > 0)
            and (default_record_count is null or default_record_count > 0)
            and (
              max_record_count is null
              or default_record_count is null
              or default_record_count <= max_record_count
            )
          )
        """,

        """
        alter table service
          add constraint service_cost_ceilings_positive check (
            (max_response_bytes is null or max_response_bytes > 0)
            and (max_request_bytes is null or max_request_bytes > 0)
            and (max_edits_per_transaction is null or max_edits_per_transaction > 0)
          )
        """);

    /// <summary>
    /// Which column carries a layer's phenomenon time, when the schema cannot say.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[Q-129](../../../docs/open-questions.md), recorded the moment the derivation
    /// was chosen and paid before anybody animated the wrong column.</b> The time
    /// dimension was derived: exactly one <c>Date</c> column, or no dimension at all.
    /// A table with <c>created_at</c> and <c>observed_at</c> published nothing, which
    /// is honest and useless; a table with only <c>created_at</c> published a
    /// dimension over the wrong column, which is worse — an animation of when rows
    /// were inserted, indistinguishable from an animation of when things happened.
    /// </para>
    /// <para>
    /// <b>Null keeps the derivation, which is why this is additive.</b> Every layer
    /// that has a single date column goes on working with nothing set, and the
    /// declaration is only needed where the schema is ambiguous. The column is not
    /// validated here against the layer's fields: a registered table's schema can
    /// drift under us (A-023), so a constraint the database could enforce today is
    /// one it could not enforce tomorrow. The check belongs where the fields are
    /// read, and that is the admin endpoint and the dimension itself.
    /// </para>
    /// </remarks>
    private static Migration LayerTimeFieldV35 => Migration.Expand(
        new SchemaVersion(35),
        "Declare which column is a layer's time, when its schema has more than one (Q-129).",

        "alter table layer add column time_field text",

        // A column name, not a document. PostgreSQL's own identifier limit is 63
        // bytes and a value longer than that cannot name anything that exists.
        """
        alter table layer add constraint layer_time_field_is_a_name
          check (time_field is null or (length(time_field) between 1 and 63))
        """);

    /// <summary>
    /// A group is visible to its members or to the organisation. There is no third.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner decision 2026-08-25, closing [Q-119](../../../docs/open-questions.md).</b> The
    /// third value meant *discoverable by anybody, including an anonymous caller*, and
    /// there was nowhere for that to happen: `/admin/groups` refuses an anonymous caller,
    /// so `public` and `organization` were enforced identically while the console said
    /// otherwise. The question was where a public group gets discovered; the answer is
    /// that it does not, because there is no such thing here.
    /// </para>
    /// <para>
    /// <b>Nothing in any store holds it, and the update runs anyway.</b>
    /// `PostgresGroupDirectory` has refused `public` on write since the setting shipped —
    /// readable and unwritable, the same shape `request` still has — so this should
    /// demote nothing. It is written because *should* is a claim about every deployment
    /// that exists, including the ones nobody here has seen, and a constraint that fails
    /// on upgrade is a server that will not start.
    /// </para>
    /// <para>
    /// <b>Demoted to `organization` rather than to `members`.</b> A group somebody made
    /// discoverable is a group they wanted found; narrowing it to its own members would
    /// change what an operator chose, quietly. `organization` is what `public` was
    /// actually being enforced as, so this makes the stored value match the behaviour
    /// rather than changing the behaviour.
    /// </para>
    /// <para>
    /// <b>Expand rather than contract, deliberately.</b> It tightens a check constraint
    /// and drops no column and no data, so a reader from before this migration still
    /// works: it would accept a value the store can no longer contain, which costs
    /// nothing. Contract is for a change that makes an older reader wrong.
    /// </para>
    /// </remarks>
    private static Migration GroupVisibilityWithoutPublicV36 => Migration.Expand(
        new SchemaVersion(36),
        "A group is visible to members or to the organisation; 'public' is gone (Q-119).",

        "update sharing_group set visibility = 'organization' where visibility = 'public'",

        "alter table sharing_group drop constraint if exists sharing_group_visibility_known",

        """
        alter table sharing_group add constraint sharing_group_visibility_known
          check (visibility in ('members', 'organization'))
        """);

    /// <summary>
    /// Who may see a group's member list, and whether a member may leave it.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Owner decision 2026-08-25, from ArcGIS's own group settings.</b> Two of the three
    /// the owner named; the third — shared update — needed no column, because
    /// <c>item_update</c> had been stored since groups shipped and was honoured nowhere.
    /// </para>
    /// <para>
    /// <b>`member_list` is capped by the group, not independent of it.</b> The two values are
    /// *its members* and *its owner and managers*, and neither reaches outside the group — so
    /// this setting can only ever narrow what `visibility` already allows. An
    /// organisation-wide member list was considered and is not offered: a group visible to
    /// the organisation is discoverable by name, and *who is in it* is a different disclosure
    /// from *it exists*.
    /// </para>
    /// <para>
    /// <b>`members_may_leave` defaults to true, and the capability it governs is new.</b>
    /// Until this migration there was no way for a member to leave a group at all — removal
    /// was an owner's, a manager's or an administrator's act — so the flag would have been a
    /// setting on nothing. Shipping the checkbox without the door is exactly the shape
    /// [D-67](../../../docs/architecture-debt.md) records and the shape `item_update` had.
    /// True is the default because it is what every existing group's members could not do and
    /// now can, which is an addition rather than a change: an administrative group is a
    /// deliberate choice, and defaulting to *nobody may leave* would silently make every
    /// group one.
    /// </para>
    /// <para>
    /// <b>Expand: two columns with defaults, no data touched.</b> A reader from before this
    /// migration ignores both and behaves exactly as it did.
    /// </para>
    /// </remarks>
    /// <summary>
    /// The symbology column stops being bounded, by owner decision.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-054](../../../docs/adr/ADR-054-the-symbology-document-is-not-bounded.md), which
    /// withdraws ADR-033 §7's fifth condition.</b> That condition asked for the bound to live in
    /// a check constraint rather than in C#, and it was right about *where* — this migration is
    /// not saying the constraint was in the wrong place. It is saying there is no longer a bound
    /// for it to hold.
    /// </para>
    /// <para>
    /// <b>Expand, and unusually literally: it only widens what is accepted.</b> Every row that
    /// satisfied the constraint still satisfies its absence, and a reader from before this
    /// migration reads the same documents it always did — it can only now meet a longer one, and
    /// nothing in the reader ever measured them. There is no contract phase to follow because
    /// nothing was narrowed.
    /// </para>
    /// <para>
    /// <b>Going back is a data question rather than a schema one.</b> Re-adding the constraint
    /// on a database that has since stored a longer document fails, and it should: the way back
    /// is to shorten those documents first. The migration is not written here because a rollback
    /// that silently truncated somebody's classification would be worse than no rollback.
    /// </para>
    /// </remarks>
    /// <summary>
    /// The reference a service is served in, which need not be the one its tables are stored in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-057](../../../docs/adr/ADR-057-composing-and-publishing-a-service.md) §5c.</b>
    /// A service had no reference of its own: every face answered in whatever the layer's table
    /// happened to be, and an operator composing a service out of tables stored in three
    /// different systems had no way to say which one clients should get. The owner asked for
    /// exactly that while the Publish screen was being designed — *servisin projeksiyonu 3857
    /// ama aslında db&#39;deki tablonun projeksiyonu 4326 olabilir*.
    /// </para>
    /// <para>
    /// <b>Nullable, and null is not a default in disguise.</b> Null means *the layer&#39;s own*,
    /// which is what every existing service does today, so this migration changes the behaviour
    /// of nothing already published. A number means *serve in this, whatever the table says*,
    /// and the reprojection is the one the drawing and query paths already do — `outSrid` and
    /// `filterSrid` on the query, PostGIS doing the work per feature.
    /// </para>
    /// <para>
    /// <b>Positive if present, checked here rather than in the application.</b> An EPSG code of
    /// zero or a negative one is not a reference, and a column that can hold one is a column
    /// that will. The check names what it refuses.
    /// </para>
    /// <para>
    /// <b>Expand.</b> One nullable column with no backfill: there is nothing to backfill to,
    /// because the absence is the meaning.
    /// </para>
    /// </remarks>
    /// <summary>
    /// A table may be published into more than one service.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>By owner decision, 2026-09-06:</b> <i>"bir tablonun bir serviste kullanılması, başka
    /// bir serviste kullanılmasını engellemez. in use durumu saçma."</i> The Publish screen was
    /// greying out every table any service already served and refusing to compose with it —
    /// which is what <c>layer_table_unique</c> made it do, and the constraint is what is wrong.
    /// </para>
    /// <para>
    /// <b>It was never decided; it arrived with the table.</b> Migration 1 created
    /// <c>layer</c> with <c>unique (data_source_id, schema_name, table_name, geometry_column)</c>
    /// and said nothing about why — there is a paragraph above it about identity columns and
    /// geometry types and not one word about this. It has been read since as a product rule:
    /// [ADR-057](../../../docs/adr/ADR-057-composing-and-publishing-a-service.md) §5i answered
    /// <i>can the same feature class be published twice</i> by pointing at it, and the answer
    /// was the schema's accident rather than anybody's decision.
    /// </para>
    /// <para>
    /// <b>Scoped to the service rather than dropped.</b> The owner's sentence is about two
    /// services, so that is what this changes: <c>parsel</c> may be in the cadastre service and
    /// in the planning service at once. The same table twice inside <i>one</i> service is still
    /// refused, and that is a separate question — it is what a *the same layer with two filters*
    /// composition would need, and filters do not exist on a composition yet.
    /// </para>
    /// <para>
    /// <b>An expand, and it cannot fail on existing data.</b> Dropping a unique constraint never
    /// conflicts with rows that satisfied it, and every row that satisfied the global one
    /// satisfies the per-service one.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Per-column overrides on a layer: a display alias and a hidden flag.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-063](../../../docs/adr/ADR-063-a-field-list-may-differ-from-the-table.md),
    /// answering [Q-36](../../../docs/open-questions.md).</b> A layer may say two things
    /// about a column the table does not say: what to call it, and that it is not to be
    /// shown. It may not create a column and it may not change one's type, nullability or
    /// name on the wire.
    /// </para>
    /// <para>
    /// <b>A column rather than a table, and the reason is measured rather than stylistic.</b>
    /// §6 of that ADR allows either. A `layer_field_override` table would be read with one
    /// more aggregate subquery on the catalogue's hottest query, and
    /// [D-249](../../../docs/architecture-debt.md) established on 2026-09-10 that the
    /// platform store is this server's ceiling: every request already pays a grants lookup,
    /// and the answer to a ceiling is not another subquery. A `jsonb` column on a row the
    /// query already selects costs nothing to read.
    /// </para>
    /// <para>
    /// <b>And it is the machinery the rest of the data model attaches to.</b> ADR-013 §5a's
    /// domains and subtypes are the same shape of claim about a column — a per-column
    /// document, not a per-column table — so this carries them later rather than being
    /// joined by a second mechanism that disagrees with it.
    /// </para>
    /// <para>
    /// <b>What the database enforces and what it does not.</b> It enforces that the value is
    /// a JSON array, which is the one thing a reader cannot recover from: an object or a
    /// scalar here would make every read throw rather than return an empty list. Everything
    /// else — that an entry names a column, that an alias is not blank, that the identity and
    /// geometry columns are not hidden — is refused where the override is set, because
    /// ADR-063 condition 2 asks for exactly that: <em>a check at query time is a check
    /// somebody can reach a state without passing</em>.
    /// </para>
    /// <para>
    /// <b>Default `[]` and not null</b>, so that every layer written before this migration
    /// reads as *no overrides* rather than as a null a caller has to remember to handle. The
    /// list being empty is the common case and the read path returns the table's own fields
    /// unchanged for it.
    /// </para>
    /// </remarks>
    private static Migration AFieldListMayCarryOverridesV42 => Migration.Expand(
        new SchemaVersion(42),
        "A layer may carry a display alias and a hidden flag per column.",

        """
        alter table layer add column if not exists field_overrides jsonb not null default '[]'::jsonb
        """,

        """
        alter table layer drop constraint if exists layer_field_overrides_is_a_list
        """,

        """
        alter table layer add constraint layer_field_overrides_is_a_list
            check (jsonb_typeof(field_overrides) = 'array')
        """);

    /// <summary>
    /// A change to what a principal is granted is announced, so a server can hold the answer.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[D-249](../../../docs/architecture-debt.md), by owner decision 2026-09-11:</b> the
    /// anonymous caller's grants are held in memory, and the server hears at once when they
    /// change — offered a thirty-second hold, no hold, or a hold with a notification, the owner
    /// chose the third. Every anonymous request read them from this store, and that one round trip
    /// was measured at 2.6× to 3.9× of the pipeline's ceiling.
    /// </para>
    /// <para>
    /// <b>What can change them is three tables, and each announces itself.</b> A principal's roles
    /// (<c>principal_role</c>), its user type (<c>principal.user_type</c>) and its groups
    /// (<c>sharing_group_member</c>, which <c>GrantsOfAsync</c> reads). None of the three is
    /// reachable for the anonymous principal through the API — role and user-type edits take users
    /// only, and D-260 closed the group door the same day — so what this carries in practice is
    /// an operator's hand-written SQL, which is exactly the change a cache would otherwise miss.
    /// </para>
    /// <para>
    /// <b>The payload names the schema and the principal</b>, because a notification channel is
    /// database-wide and several stores can share one database: a server ignores what is not its
    /// own. <c>TG_TABLE_SCHEMA</c> rather than <c>current_schema()</c>, because an operator's
    /// session editing <c>gisserver.principal_role</c> by its qualified name has some other search
    /// path, and the announcement has to name the table that changed rather than the session that
    /// changed it.
    /// </para>
    /// <para>
    /// <b>An expand</b>: a build that does not listen is not affected by a notification nobody
    /// hears, and a trigger adds one call to writes that happen a few times a day.
    /// </para>
    /// </remarks>
    private static Migration GrantChangesAreAnnouncedV44 => Migration.Expand(
        new SchemaVersion(44),
        "A change to a principal's roles, user type or groups is announced to listening servers.",

        """
        create or replace function graticula_grants_changed() returns trigger
        language plpgsql as $$
        declare
            who uuid;
        begin
            if TG_OP = 'DELETE' then
                if TG_TABLE_NAME = 'principal' then who := old.id; else who := old.principal_id; end if;
            else
                if TG_TABLE_NAME = 'principal' then who := new.id; else who := new.principal_id; end if;
            end if;

            perform pg_notify('graticula_grants', TG_TABLE_SCHEMA || ':' || who::text);
            return null;
        end
        $$
        """,

        "drop trigger if exists principal_role_announces on principal_role",

        """
        create trigger principal_role_announces
            after insert or update or delete on principal_role
            for each row execute function graticula_grants_changed()
        """,

        "drop trigger if exists principal_user_type_announces on principal",

        """
        create trigger principal_user_type_announces
            after update of user_type on principal
            for each row execute function graticula_grants_changed()
        """,

        "drop trigger if exists group_member_announces on sharing_group_member",

        """
        create trigger group_member_announces
            after insert or update or delete on sharing_group_member
            for each row execute function graticula_grants_changed()
        """);

    /// <summary>
    /// A claimed job holds a lease, so a worker that dies does not hold its job for ever.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[D-243](../../../docs/architecture-debt.md), and ADR-011 §3.4's lease, written in 2026-08
    /// and unbuilt.</b> A job claimed by a worker that then died stayed <c>running</c> for ever:
    /// the claim selects <c>queued</c> rows only, the claimant is named by machine and process id
    /// so a restarted host cannot recognise its predecessor's rows, and no screen could clear one.
    /// <c>lease_until</c> is renewed by the worker while it works; a row whose lease has lapsed is
    /// reclaimed by whichever worker next idles.
    /// </para>
    /// <para>
    /// <b><c>attempts</c>, because a reclaim that re-queues can loop.</b> A job whose work kills
    /// its process would be claimed, lost and re-queued for as long as anybody restarts the
    /// server. A harmless kind is re-queued once; the second loss fails it with the reason.
    /// </para>
    /// <para>
    /// <b>An expand.</b> A build that does not know the columns claims without setting a lease,
    /// and the sweep gives such a row an hour from its start before treating it as lost — long
    /// enough for an older build's live import, which takes seconds, to finish unharmed.
    /// </para>
    /// </remarks>
    /// <summary>
    /// A data source may be a folder of GeoParquet files, read in place by DuckDB.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[ADR-066](../../../docs/adr/ADR-066-geoparquet-layers-read-by-duckdb.md).</b> Migration 1
    /// wrote <c>check (kind in ('postgis'))</c> on the day there was one kind, and that constraint
    /// is what stood between the catalogue and a second. The column was there from the start —
    /// migration 1's own comment said a kind would be needed — so this widens a list rather than
    /// adding a concept.
    /// </para>
    /// <para>
    /// <b>The secret is the folder's path</b>, sealed the way a connection string is. A path is not
    /// a credential, and sealing it anyway keeps one code path for every kind: a reader that forgot
    /// to unseal would fail on both rather than on one.
    /// </para>
    /// <para>
    /// <b>An expand, with one consequence for a rollback that is stated rather than hidden.</b> A
    /// build older than this reads a <c>geoparquet</c> row as a PostgreSQL connection string and
    /// its layers fail at their first query with a parse error, while every PostGIS layer beside
    /// them keeps working. Rolling back means unpublishing those layers first, or accepting that
    /// they answer 500 until the newer build returns.
    /// </para>
    /// </remarks>
    /// <summary>
    /// Registered apps, authorization codes and refresh tokens — ADR-076.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>Expand: three new tables and nothing else touched.</b> A build before this one never reads
    /// them, so a rollback leaves OAuth unusable and every other sign-in as it was; the rows wait.
    /// </para>
    /// <para>
    /// <b>Hashes, as the session table keeps them.</b> A code and a refresh token are bearer
    /// secrets; the catalogue holds their SHA-256 and a copy of it signs nobody in.
    /// </para>
    /// <para>
    /// <b>Field Maps is registered here</b>, under the client id and redirects Esri's own published
    /// script gives it (<c>Esri/field-maps-scripts</c>), because an Enterprise portal ships it that
    /// way and the owner asked for the field apps. <c>on conflict do nothing</c>, so a deployment
    /// that registered it by hand first keeps its own row.
    /// </para>
    /// </remarks>
    private static Migration OAuthV51 => Migration.Expand(
        new SchemaVersion(51),
        "Registered apps, authorization codes and refresh tokens for OAuth (ADR-076).",

        """
        create table if not exists oauth_app (
            client_id     text        not null primary key,
            title         text        not null,
            redirect_uris text[]      not null,
            builtin       boolean     not null default false,
            created_by    uuid        null references principal (id) on delete set null,
            created_at    timestamptz not null default now(),
            constraint oauth_app_client_id_shape check (client_id ~ '^[A-Za-z0-9._-]{1,128}$'),
            constraint oauth_app_has_redirects check (cardinality(redirect_uris) > 0)
        )
        """,

        """
        create table if not exists oauth_code (
            code_hash        bytea       not null primary key,
            client_id        text        not null references oauth_app (client_id) on delete cascade,
            principal_id     uuid        not null references principal (id) on delete cascade,
            redirect_uri     text        not null,
            challenge        text        null,
            challenge_method text        null,
            expires_at       timestamptz not null,
            used_at          timestamptz null,
            constraint oauth_code_method_known check (challenge_method is null or challenge_method in ('S256', 'plain'))
        )
        """,

        """
        create table if not exists oauth_refresh (
            token_hash     bytea       not null primary key,
            client_id      text        not null references oauth_app (client_id) on delete cascade,
            principal_id   uuid        not null references principal (id) on delete cascade,
            from_code_hash bytea       null,
            created_at     timestamptz not null default now(),
            expires_at     timestamptz not null,
            revoked_at     timestamptz null
        )
        """,

        "create index if not exists oauth_refresh_code_idx on oauth_refresh (from_code_hash)",

        """
        insert into oauth_app (client_id, title, redirect_uris, builtin)
        values ('fieldmaps', 'ArcGIS Field Maps',
                array['urn:ietf:wg:oauth:2.0:oob', 'arcgis-fieldmaps://auth/', 'arcgis-fieldmaps-beta://auth/'],
                true)
        on conflict (client_id) do nothing
        """);

    /// <summary>
    /// A session records what it may be used for — ADR-015 §4 mitigation 3, Q-154.
    /// </summary>
    /// <remarks>
    /// <b>Expand.</b> One nullable column; null is every surface, which every existing session is and
    /// stays. <b>A rollback to a build before this one ignores the column</b> and lets an ArcGIS token
    /// open <c>/admin</c> again — the restriction is lost, not the session.
    /// </remarks>
    private static Migration ASessionMayBeScopedV50 => Migration.Expand(
        new SchemaVersion(50),
        "A session may be scoped to the ArcGIS surfaces (ADR-015 §4, Q-154).",

        "alter table session add column if not exists scope text",

        "alter table session drop constraint if exists session_scope_known",

        """
        alter table session add constraint session_scope_known
            check (scope is null or scope = 'arcgis')
        """);

    /// <summary>
    /// A session records what its token is bound to — ADR-015 §4 mitigation 3, D-268.
    /// </summary>
    /// <remarks>
    /// <b>Expand.</b> One nullable column; null is an unbound token, which every existing session is and
    /// stays. <b>A rollback to a build before this one ignores the column</b> and honours a bound token
    /// from anywhere — the restriction is lost, not the session, and that is stated here rather than
    /// discovered.
    /// </remarks>
    private static Migration ATokenMayBeBoundV49 => Migration.Expand(
        new SchemaVersion(49),
        "A session may be bound to a caller address or a referer (ADR-015 §4, D-268).",

        "alter table session add column if not exists bound_to text",

        "alter table session drop constraint if exists session_binding_known",

        """
        alter table session add constraint session_binding_known
            check (bound_to is null or bound_to like 'ip:%' or bound_to like 'referer:%')
        """);

    /// <summary>
    /// A layer carries the scales it draws at — ADR-070.
    /// </summary>
    /// <remarks>
    /// <b>Expand.</b> Two nullable columns; null is <em>nobody has said</em>, which every existing
    /// layer is, and draws at every scale exactly as it did. ArcGIS's numbers: a scale denominator at
    /// 96 dpi, zero for no limit on that side, and the zoomed-in limit smaller than the zoomed-out one.
    /// </remarks>
    private static Migration ALayerHasAVisibleScaleRangeV48 => Migration.Expand(
        new SchemaVersion(48),
        "A layer may declare the scales it draws at (ADR-070).",

        "alter table layer add column if not exists min_scale double precision",
        "alter table layer add column if not exists max_scale double precision",

        "alter table layer drop constraint if exists layer_scale_range_holds",

        """
        alter table layer add constraint layer_scale_range_holds
            check ((min_scale is null or (min_scale >= 0 and min_scale <= 1e10))
               and (max_scale is null or (max_scale >= 0 and max_scale <= 1e10))
               and (coalesce(min_scale, 0) = 0 or coalesce(max_scale, 0) = 0 or max_scale < min_scale))
        """);

    /// <summary>
    /// Remote GeoParquet, a DuckDB database file and MotherDuck become kinds a source may be — ADR-067.
    /// </summary>
    /// <remarks>
    /// <b>All three at once, although only the first is registered by this build.</b> The constraint
    /// is what the catalogue will hold, and registration is what refuses a kind it does not serve yet;
    /// writing the three together means the two that follow need no migration of their own, and a
    /// store migrated by this build is not one migration behind a build that serves them.
    /// <b>Expand.</b> A constraint widened; every existing row satisfies it.
    /// </remarks>
    private static Migration DuckDbSourcesBeyondAFolderV47 => Migration.Expand(
        new SchemaVersion(47),
        "A data source may be remote GeoParquet, a DuckDB database file or MotherDuck (ADR-067).",

        "alter table data_source drop constraint if exists data_source_kind_known",

        """
        alter table data_source add constraint data_source_kind_known
            check (kind in ('postgis', 'geoparquet', 'geoparquet-remote', 'duckdb', 'motherduck'))
        """);

    private static Migration AFolderOfGeoParquetFilesIsASourceV46 => Migration.Expand(
        new SchemaVersion(46),
        "A data source may be a folder of GeoParquet files (ADR-066).",

        "alter table data_source drop constraint if exists data_source_kind_known",

        """
        alter table data_source add constraint data_source_kind_known
            check (kind in ('postgis', 'geoparquet'))
        """);

    private static Migration AClaimedJobHoldsALeaseV45 => Migration.Expand(
        new SchemaVersion(45),
        "A claimed job holds a lease, so a worker that dies does not hold its job for ever (D-243).",

        "alter table job add column if not exists lease_until timestamptz",
        "alter table job add column if not exists attempts int not null default 0",

        // The sweep reads running rows by lease, and there should be few of them at any time.
        "create index if not exists job_running_lease on job (lease_until) where status = 'running'");

    /// <summary>
    /// The layer's four dead columns are dropped — the first contract in this history.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>[D-33](../../../docs/architecture-debt.md), by owner decision 2026-09-11:</b>
    /// <i>"Silinsin."</i> Migration 11 moved sharing, status and ownership onto the service and
    /// left <c>layer.sharing</c>, <c>layer.status</c> and <c>layer.owner_principal_id</c>
    /// carrying whatever they held that day. <c>layer.is_hosted</c> is the fourth and the
    /// oldest: written <c>false</c> by every insert, read by nothing since the data source took
    /// over the question, and the column whose drift once disabled every vector tile service
    /// without an error. Keeping them was a defence of one SQL string and a test; dropping them
    /// makes a stale read a failure instead of a wrong answer.
    /// </para>
    /// <para>
    /// <b>A contract, so it closes the rollback window, and it closes it at 34 rather than
    /// 43.</b> The oldest build that reads or writes none of the four is the one that shipped
    /// migration 34 — <c>b450e2c</c>, 2026-08-24, which stopped the last writer by giving
    /// <c>is_hosted</c> a default; reads had been <c>l.</c>-qualified and checked since the same
    /// day. A build older than that still names <c>is_hosted</c> in its insert and would fail
    /// after this, so it is refused at startup rather than at its first publish. Raising the
    /// reader to 43 would refuse builds that work, which is the mistake
    /// <see cref="Migration.RaisesMinimumReaderTo"/> is documented against. Every tagged
    /// release is newer than 34 — <c>v0.1.0</c> was built for 37 — so no release is refused.
    /// </para>
    /// <para>
    /// <b>The index goes first, by name</b>, although dropping its column would take it: a
    /// statement that says what it removes is easier to audit than a cascade that implies it.
    /// </para>
    /// </remarks>
    private static Migration TheLayersDeadColumnsGoV43 => Migration.Contract(
        new SchemaVersion(43),
        raisesMinimumReaderTo: new SchemaVersion(34),
        "The layer's dead sharing, status, owner and is_hosted columns are dropped (D-33).",

        "drop index if exists layer_sharing_idx",
        "alter table layer drop column if exists sharing",
        "alter table layer drop column if exists status",
        "alter table layer drop column if exists owner_principal_id",
        "alter table layer drop column if exists is_hosted")
        .Cautioning(
            "Discards what four layer columns held when migration 11 moved sharing, status and "
            + "ownership to the service. Nothing has read them since, so no layer changes who "
            + "can see it or whether it runs. A server built before schema 34 can no longer "
            + "start against this store.");

    /// <summary>
    /// A service may name its reference by writing it out, not only by code.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <b>By owner decision, 2026-09-06:</b> <i>"epsg güzel ama wkt de kabul etmemiz lazım."</i>
    /// Migration 39 gave a service an EPSG code to be served in; a national grid a customer uses
    /// or a local system may have no code at all, and the definition is then the only way to name
    /// it.
    /// </para>
    /// <para>
    /// <b>A second column rather than a wider first one.</b> <c>srid</c> is an integer that
    /// eight faces read and compare; making it text so it could hold either would make every one
    /// of those reads a parse. The two are exclusive by constraint, so nothing downstream has to
    /// decide which wins.
    /// </para>
    /// <para>
    /// <b>Nothing is written into any <c>spatial_ref_sys</c>.</b> The cheap route is to insert
    /// the definition under a spare code and keep using integers — and it writes into the
    /// database a registered source points at, which belongs to somebody else and which this
    /// product does not touch. Measured the same day on PostGIS 3.4.3:
    /// <c>ST_Transform(geom, '&lt;wkt&gt;')</c> agrees with <c>ST_Transform(geom, 5254)</c> to
    /// the last digit and needs no row.
    /// </para>
    /// </remarks>
    private static Migration AReferenceMayBeWrittenOutV41 => Migration.Expand(
        new SchemaVersion(41),
        "A service's reference may be a written definition as well as an EPSG code.",

        "alter table service add column if not exists srid_wkt text",

        // <b>One or the other, never both.</b> A row carrying a code and a definition has two
        // answers and no rule for which governs, and the reader that guesses is right about half
        // the time and silent about it.
        """
        alter table service drop constraint if exists service_reference_is_one_thing
        """,

        """
        alter table service add constraint service_reference_is_one_thing
            check (srid is null or srid_wkt is null)
        """,

        // <b>Blank is not a definition.</b> An empty string would satisfy the check above and
        // then reach PROJ, which answers with a failure about a projection nobody chose.
        """
        alter table service drop constraint if exists service_reference_not_blank
        """,

        """
        alter table service add constraint service_reference_not_blank
            check (srid_wkt is null or length(btrim(srid_wkt)) > 0)
        """);

    private static Migration OneTableMayBeInManyServicesV40 => Migration.Expand(
        new SchemaVersion(40),
        "A table may be published into more than one service; the constraint is per service.",

        "alter table layer drop constraint if exists layer_table_unique",

        // <b>An index rather than a table constraint, so a later decision can drop it without a
        // second migration guessing at its name.</b> The name is kept so a refusal still says
        // something a reader can search for — `PublishCompositionAsync` matches on this stem.
        """
        create unique index if not exists layer_table_unique_in_service
            on layer (service_id, data_source_id, schema_name, table_name, geometry_column)
        """);

    private static Migration AServiceNamesItsReferenceV39 => Migration.Expand(
        new SchemaVersion(39),
        "A service names the reference it is served in; null keeps the layer's own.",

        "alter table service add column if not exists srid integer",

        """
        alter table service drop constraint if exists service_srid_is_a_reference
        """,

        """
        alter table service add constraint service_srid_is_a_reference
          check (srid is null or srid > 0)
        """);

    private static Migration SymbologyIsNoLongerBoundedV38 => Migration.Expand(
        new SchemaVersion(38),
        "The symbology document has no length bound; ADR-054 withdraws it.",

        """
        alter table layer drop constraint if exists layer_symbology_is_bounded
        """);

    private static Migration GroupMemberListAndLeavingV37 => Migration.Expand(
        new SchemaVersion(37),
        "Who may see a group's members, and whether a member may leave it.",

        """
        alter table sharing_group
          add column if not exists member_list text not null default 'members'
        """,

        """
        alter table sharing_group drop constraint if exists sharing_group_member_list_known
        """,

        """
        alter table sharing_group add constraint sharing_group_member_list_known
          check (member_list in ('members', 'managers'))
        """,

        """
        alter table sharing_group
          add column if not exists members_may_leave boolean not null default true
        """);
}
