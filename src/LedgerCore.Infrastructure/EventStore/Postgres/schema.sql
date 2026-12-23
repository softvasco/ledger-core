create table if not exists events (
    position bigint generated always as identity primary key,
    stream_category text not null,
    stream_id uuid not null,
    version bigint not null check (version > 0),
    event_type text not null,
    data jsonb not null,
    recorded_at timestamptz not null default now(),
    constraint events_stream_version_key unique (stream_category, stream_id, version)
);

create table if not exists snapshots (
    stream_category text not null,
    stream_id uuid not null,
    version bigint not null check (version > 0),
    data jsonb not null,
    taken_at timestamptz not null default now(),
    primary key (stream_category, stream_id)
);

create table if not exists idempotency_keys (
    key text primary key,
    fingerprint bytea not null,
    claimed_at timestamptz not null,
    status_code int,
    content_type text,
    location text,
    body bytea
);

-- outbox-kit's table, here so messages commit in the same transaction as the events
create table if not exists outbox_messages (
    id uuid primary key,
    type varchar(256) not null,
    payload text not null,
    created_at timestamptz not null,
    ordering_key varchar(256),
    trace_parent varchar(55),
    claimed_until timestamptz,
    dispatched_at timestamptz,
    attempts int not null default 0,
    dead_lettered_at timestamptz,
    last_error text
);

-- the relay reads pending rows in this order, and checks each for an older one with the same key
create index if not exists outbox_messages_pending on outbox_messages (created_at, id)
    where dispatched_at is null and dead_lettered_at is null;
create index if not exists outbox_messages_pending_key on outbox_messages (ordering_key, created_at, id)
    where dispatched_at is null and dead_lettered_at is null;

-- the retention services delete by these, every hour, from tables that only grow otherwise
create index if not exists outbox_messages_dispatched_at on outbox_messages (dispatched_at) where dispatched_at is not null;

-- the activity consumer's tables; a real subscriber would keep them in a database of its own
create table if not exists inbox_messages (
    message_id varchar(256) not null,
    consumer varchar(256) not null,
    handled_at timestamptz not null,
    primary key (message_id, consumer)
);

create index if not exists inbox_messages_handled_at on inbox_messages (handled_at);

create table if not exists account_activity (
    account_id uuid not null,
    message_id varchar(256) not null,
    kind varchar(20) not null,
    amount numeric(19, 4),
    currency char(3) not null,
    occurred_at timestamptz not null,
    primary key (account_id, message_id)
);
