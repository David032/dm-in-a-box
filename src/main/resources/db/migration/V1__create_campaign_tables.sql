CREATE TABLE campaign (
    id UUID PRIMARY KEY,
    campaign_slot INTEGER NOT NULL DEFAULT 1 UNIQUE CHECK (campaign_slot = 1),
    name VARCHAR(100) NOT NULL,
    facts TEXT NOT NULL DEFAULT '{}',
    encounter_state VARCHAR(20) NOT NULL DEFAULT 'NOT_STARTED'
        CHECK (encounter_state IN ('NOT_STARTED', 'IN_PROGRESS', 'COMPLETED')),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE TABLE character_sheet (
    campaign_id UUID PRIMARY KEY REFERENCES campaign(id) ON DELETE CASCADE,
    name VARCHAR(100) NOT NULL,
    species VARCHAR(80) NOT NULL,
    class_name VARCHAR(80) NOT NULL,
    level INTEGER NOT NULL CHECK (level BETWEEN 1 AND 20),
    hit_points INTEGER NOT NULL CHECK (hit_points >= 0),
    max_hit_points INTEGER NOT NULL CHECK (max_hit_points >= 1),
    inventory TEXT NOT NULL DEFAULT '[]',
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    CHECK (hit_points <= max_hit_points)
);

CREATE TABLE campaign_action (
    id UUID PRIMARY KEY,
    campaign_id UUID NOT NULL REFERENCES campaign(id) ON DELETE CASCADE,
    sequence BIGINT NOT NULL,
    idempotency_key VARCHAR(100) NOT NULL,
    kind VARCHAR(20) NOT NULL CHECK (kind IN ('PLAYER', 'CORRECTION')),
    input TEXT NOT NULL,
    payload TEXT,
    status VARCHAR(20) NOT NULL CHECK (status IN ('PENDING', 'PROCESSING', 'COMPLETED', 'FAILED')),
    failure_message VARCHAR(500),
    attempts INTEGER NOT NULL DEFAULT 0,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    UNIQUE (campaign_id, sequence),
    UNIQUE (campaign_id, idempotency_key)
);

CREATE INDEX campaign_action_pending_order
    ON campaign_action (campaign_id, sequence) WHERE status = 'PENDING';

CREATE TABLE campaign_post (
    id UUID PRIMARY KEY,
    action_id UUID NOT NULL UNIQUE REFERENCES campaign_action(id) ON DELETE CASCADE,
    campaign_id UUID NOT NULL REFERENCES campaign(id) ON DELETE CASCADE,
    sequence BIGINT NOT NULL,
    author VARCHAR(20) NOT NULL CHECK (author IN ('PLAYER', 'DM')),
    content TEXT NOT NULL,
    response TEXT,
    status VARCHAR(20) NOT NULL CHECK (status IN ('PENDING', 'PROCESSING', 'COMPLETED', 'FAILED')),
    failure_message VARCHAR(500),
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    updated_at TIMESTAMPTZ NOT NULL DEFAULT now()
);

CREATE INDEX campaign_post_timeline ON campaign_post (campaign_id, sequence);

CREATE TABLE action_journal (
    action_id UUID NOT NULL REFERENCES campaign_action(id) ON DELETE CASCADE,
    tool_key VARCHAR(100) NOT NULL,
    tool_type VARCHAR(40) NOT NULL,
    request TEXT NOT NULL,
    result TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now(),
    PRIMARY KEY (action_id, tool_key)
);

CREATE TABLE character_correction (
    id UUID PRIMARY KEY,
    action_id UUID NOT NULL UNIQUE REFERENCES campaign_action(id) ON DELETE CASCADE,
    campaign_id UUID NOT NULL REFERENCES campaign(id) ON DELETE CASCADE,
    field_name VARCHAR(40) NOT NULL,
    old_value TEXT NOT NULL,
    new_value TEXT NOT NULL,
    created_at TIMESTAMPTZ NOT NULL DEFAULT now()
);
