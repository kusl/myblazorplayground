CREATE TABLE bridge_channel (
    id uuid PRIMARY KEY,
    app text NOT NULL CHECK (app ~ '^[a-z0-9]([a-z0-9-]{0,38}[a-z0-9])?$'),
    name text NOT NULL CHECK (name ~ '^[a-z0-9]([a-z0-9-]{0,38}[a-z0-9])?$'),
    description text NOT NULL,
    epoch uuid NOT NULL DEFAULT gen_random_uuid(),
    enabled boolean NOT NULL DEFAULT true,
    max_record_bytes integer NOT NULL CHECK (max_record_bytes > 0),
    capacity_bytes bigint NOT NULL CHECK (capacity_bytes > max_record_bytes),
    last_seq bigint NOT NULL DEFAULT 0,
    record_count bigint NOT NULL DEFAULT 0,
    used_bytes bigint NOT NULL DEFAULT 0,
    created_at timestamptz NOT NULL DEFAULT now(),
    UNIQUE (app, name)
);

CREATE TABLE bridge_record (
    channel_id uuid NOT NULL REFERENCES bridge_channel (id) ON DELETE CASCADE,
    seq bigint NOT NULL,
    id bytea NOT NULL CHECK (octet_length(id) = 32),
    size integer NOT NULL,
    data bytea NOT NULL,
    received_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (channel_id, seq),
    UNIQUE (channel_id, id)
);

CREATE TABLE bridge_removal (
    channel_id uuid NOT NULL REFERENCES bridge_channel (id) ON DELETE CASCADE,
    id bytea NOT NULL CHECK (octet_length(id) = 32),
    removed_by uuid NULL REFERENCES person (id) ON DELETE SET NULL,
    removed_at timestamptz NOT NULL DEFAULT now(),
    PRIMARY KEY (channel_id, id)
);

INSERT INTO bridge_channel (id, app, name, description, max_record_bytes, capacity_bytes) VALUES
    (gen_random_uuid(), 'mesh-notes', 'records', 'Signed Mesh Notes envelopes: notes, weather annotations, link previews and preview removals.', 131072, 268435456),
    (gen_random_uuid(), 'mesh-notes', 'previews', 'Link preview thumbnails, WebP, named by their SHA-256.', 262144, 268435456);
