CREATE TABLE action_model_step (
    action_id UUID NOT NULL REFERENCES campaign_action(id) ON DELETE CASCADE,
    step INTEGER NOT NULL CHECK (step >= 0),
    response TEXT NOT NULL,
    PRIMARY KEY (action_id, step)
);
