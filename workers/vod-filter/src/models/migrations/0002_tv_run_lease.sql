-- Renewable cross-process lease for the complete TV destination run.  The
-- previous permanent lease table is retained as historical schema only.
CREATE TABLE IF NOT EXISTS tv_run_leases (
    lease_key TEXT PRIMARY KEY,
    owner TEXT NOT NULL,
    token TEXT NOT NULL UNIQUE,
    acquired_at TEXT NOT NULL,
    heartbeat_at TEXT NOT NULL,
    expires_at TEXT NOT NULL,
    CHECK (lease_key = 'tv_destination_sync'),
    CHECK (length(owner) > 0),
    CHECK (length(token) > 0)
);

-- Bind each normal run row to the exact lease that created it.  This lets a
-- process that loses the lease close only its own abandoned run without
-- authorizing any further destination or audit state changes.
CREATE TABLE IF NOT EXISTS tv_sync_run_claims (
    run_id INTEGER PRIMARY KEY,
    owner TEXT NOT NULL,
    token TEXT NOT NULL,
    terminal_reason TEXT,
    FOREIGN KEY (run_id) REFERENCES tv_sync_runs(id),
    CHECK (length(owner) > 0),
    CHECK (length(token) > 0),
    CHECK (terminal_reason IS NULL OR terminal_reason = 'lease_lost')
);
