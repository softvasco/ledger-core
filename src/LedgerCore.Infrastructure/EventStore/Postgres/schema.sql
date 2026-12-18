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
