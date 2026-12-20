CREATE TABLE IF NOT EXISTS pulse_control (
  singleton boolean PRIMARY KEY DEFAULT true CHECK (singleton),
  revision bigint NOT NULL DEFAULT 1 CHECK (revision > 0),
  state jsonb NOT NULL,
  saved_at timestamptz NOT NULL DEFAULT now()
);
CREATE TABLE IF NOT EXISTS pulse_retention (
  project text PRIMARY KEY,
  cutoff_ms bigint NOT NULL,
  cleaned_ms bigint NOT NULL DEFAULT 0
);
