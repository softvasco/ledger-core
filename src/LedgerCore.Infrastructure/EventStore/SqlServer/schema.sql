if object_id(N'dbo.events', N'U') is null
create table dbo.events (
    position bigint identity(1, 1) not null constraint events_pk primary key,
    stream_category nvarchar(100) not null,
    stream_id uniqueidentifier not null,
    version bigint not null constraint events_version_positive check (version > 0),
    event_type nvarchar(200) not null,
    data nvarchar(max) not null constraint events_data_is_json check (isjson(data) = 1),
    recorded_at datetimeoffset not null constraint events_recorded_at_default default sysdatetimeoffset(),
    constraint events_stream_version_key unique (stream_category, stream_id, version)
);

if object_id(N'dbo.snapshots', N'U') is null
create table dbo.snapshots (
    stream_category nvarchar(100) not null,
    stream_id uniqueidentifier not null,
    version bigint not null constraint snapshots_version_positive check (version > 0),
    data nvarchar(max) not null constraint snapshots_data_is_json check (isjson(data) = 1),
    taken_at datetimeoffset not null constraint snapshots_taken_at_default default sysdatetimeoffset(),
    constraint snapshots_pk primary key (stream_category, stream_id)
);

if object_id(N'dbo.idempotency_keys', N'U') is null
create table dbo.idempotency_keys (
    idempotency_key nvarchar(255) not null constraint idempotency_keys_pk primary key,
    fingerprint varbinary(64) not null,
    claimed_at datetimeoffset not null,
    status_code int null,
    content_type nvarchar(200) null,
    location nvarchar(2000) null,
    body varbinary(max) null
);

-- outbox-kit's table, here so messages commit in the same transaction as the events
if object_id(N'dbo.outbox_messages', N'U') is null
create table dbo.outbox_messages (
    id uniqueidentifier not null constraint outbox_messages_pk primary key,
    type nvarchar(256) not null,
    payload nvarchar(max) not null,
    created_at datetimeoffset not null,
    ordering_key nvarchar(256) null,
    trace_parent varchar(55) null,
    claimed_until datetimeoffset null,
    dispatched_at datetimeoffset null,
    attempts int not null constraint outbox_messages_attempts_default default 0,
    dead_lettered_at datetimeoffset null,
    last_error nvarchar(max) null
);

-- the relay reads pending rows in this order, and checks each for an older one with the same key
if not exists (select 1 from sys.indexes where name = N'outbox_messages_pending' and object_id = object_id(N'dbo.outbox_messages'))
create index outbox_messages_pending on dbo.outbox_messages (created_at, id)
    where dispatched_at is null and dead_lettered_at is null;

-- the included columns save a table lookup per row, just to read nulls the filter already promises
if not exists (select 1 from sys.indexes where name = N'outbox_messages_pending_key' and object_id = object_id(N'dbo.outbox_messages'))
create index outbox_messages_pending_key on dbo.outbox_messages (ordering_key, created_at, id)
    include (dispatched_at, dead_lettered_at)
    where dispatched_at is null and dead_lettered_at is null;

-- the retention services delete by these, every hour, from tables that only grow otherwise
if not exists (select 1 from sys.indexes where name = N'outbox_messages_dispatched_at' and object_id = object_id(N'dbo.outbox_messages'))
create index outbox_messages_dispatched_at on dbo.outbox_messages (dispatched_at) where dispatched_at is not null;

-- the activity consumer's tables; a real subscriber would keep them in a database of its own
if object_id(N'dbo.inbox_messages', N'U') is null
create table dbo.inbox_messages (
    message_id nvarchar(256) not null,
    consumer nvarchar(256) not null,
    handled_at datetimeoffset not null,
    constraint inbox_messages_pk primary key (message_id, consumer)
);

if not exists (select 1 from sys.indexes where name = N'inbox_messages_handled_at' and object_id = object_id(N'dbo.inbox_messages'))
create index inbox_messages_handled_at on dbo.inbox_messages (handled_at);

if object_id(N'dbo.account_activity', N'U') is null
create table dbo.account_activity (
    account_id uniqueidentifier not null,
    message_id nvarchar(256) not null,
    kind nvarchar(20) not null,
    amount decimal(19, 4) null,
    currency char(3) not null,
    occurred_at datetimeoffset not null,
    constraint account_activity_pk primary key (account_id, message_id)
);
