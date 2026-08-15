"""SQLite persistence isolated from the established movie schema."""

from __future__ import annotations

import sqlite3
from contextlib import contextmanager
from dataclasses import dataclass
from datetime import datetime, timedelta, timezone
from pathlib import Path
from typing import Callable, Iterator


class TvRunLeaseUnavailable(RuntimeError):
    """Raised when another live TV destination run owns the SQLite lease."""


@dataclass(frozen=True)
class TvRunLease:
    owner: str
    token: str
    expires_at: datetime


class TvStateStore:
    """Persist TV workflow run, ownership, action audit, and singleton lease state."""

    lease_duration = timedelta(minutes=20)

    def __init__(
        self,
        database_path: str | Path = "data/vod-filter.db",
        *,
        clock: Callable[[], datetime] | None = None,
    ) -> None:
        self.database_path = Path(database_path)
        self.clock = clock or (lambda: datetime.now(timezone.utc))
        self.database_path.parent.mkdir(parents=True, exist_ok=True)
        migration_dir = Path(__file__).parent.parent / "models" / "migrations"
        with self.connection() as connection:
            for migration in sorted(migration_dir.glob("[0-9][0-9][0-9][0-9]_*.sql")):
                connection.executescript(migration.read_text(encoding="utf-8"))

    @contextmanager
    def connection(self) -> Iterator[sqlite3.Connection]:
        connection = sqlite3.connect(self.database_path, timeout=5.0)
        connection.row_factory = sqlite3.Row
        connection.execute("PRAGMA busy_timeout=5000")
        try:
            yield connection
            connection.commit()
        except Exception:
            connection.rollback()
            raise
        finally:
            connection.close()

    def start_run(self, generation_id: str, lease: TvRunLease) -> int:
        with self.connection() as connection:
            connection.execute("BEGIN IMMEDIATE")
            self._require_live_lease(connection, lease)
            cursor = connection.execute(
                "INSERT INTO tv_sync_runs (generation_id) VALUES (?)", (generation_id,)
            )
            run_id = int(cursor.lastrowid)
            connection.execute(
                "INSERT INTO tv_sync_run_claims (run_id, owner, token) VALUES (?, ?, ?)",
                (run_id, lease.owner, lease.token),
            )
            return run_id

    def finish_run(self, run_id: int, status: str, lease: TvRunLease) -> None:
        if status not in {"completed", "failed"}:
            raise ValueError("TV run status must be completed or failed")
        with self.connection() as connection:
            connection.execute("BEGIN IMMEDIATE")
            self._require_live_lease(connection, lease)
            finished = connection.execute(
                "UPDATE tv_sync_runs SET status = ?, finished_at = CURRENT_TIMESTAMP "
                "WHERE id = ? AND status = 'running' AND EXISTS "
                "(SELECT 1 FROM tv_sync_run_claims WHERE run_id = ? AND owner = ? AND token = ?)",
                (status, run_id, run_id, lease.owner, lease.token),
            )
            if finished.rowcount != 1:
                raise TvRunLeaseUnavailable("TV run lease was lost")

    def mark_run_lease_lost(self, run_id: int, lease: TvRunLease) -> bool:
        """Close only the run cryptographically associated with a lost lease."""
        if not isinstance(lease, TvRunLease):
            raise ValueError("TV run lease is invalid")
        with self.connection() as connection:
            connection.execute("BEGIN IMMEDIATE")
            marked = connection.execute(
                "UPDATE tv_sync_runs SET status = 'failed', finished_at = CURRENT_TIMESTAMP "
                "WHERE id = ? AND status = 'running' AND EXISTS "
                "(SELECT 1 FROM tv_sync_run_claims WHERE run_id = ? AND owner = ? AND token = ?)",
                (run_id, run_id, lease.owner, lease.token),
            )
            if marked.rowcount == 1:
                connection.execute(
                    "UPDATE tv_sync_run_claims SET terminal_reason = 'lease_lost' "
                    "WHERE run_id = ? AND owner = ? AND token = ?",
                    (run_id, lease.owner, lease.token),
                )
        return marked.rowcount == 1

    def get_runs(self) -> tuple[tuple[int, str, str], ...]:
        with self.connection() as connection:
            rows = connection.execute(
                "SELECT id, generation_id, status FROM tv_sync_runs ORDER BY id"
            ).fetchall()
        return tuple((int(row["id"]), str(row["generation_id"]), str(row["status"])) for row in rows)

    def record_ownership(self, destination: str, tvdb_id: int, origin: str) -> None:
        if destination not in {"sonarr", "plex_watchlist"}:
            raise ValueError("TV destination is invalid")
        if not isinstance(tvdb_id, int) or isinstance(tvdb_id, bool) or tvdb_id <= 0:
            raise ValueError("TVDB ID must be positive")
        if origin not in {"worker", "manual"}:
            raise ValueError("TV ownership origin must be worker or manual")
        with self.connection() as connection:
            connection.execute(
                """
                INSERT INTO tv_destination_ownership (destination, tvdb_id, origin)
                VALUES (?, ?, ?)
                ON CONFLICT(destination, tvdb_id) DO UPDATE SET origin = excluded.origin,
                    recorded_at = CURRENT_TIMESTAMP
                """,
                (destination, tvdb_id, origin),
            )

    def get_ownership(self) -> tuple[dict[str, object], ...]:
        with self.connection() as connection:
            rows = connection.execute(
                "SELECT destination, tvdb_id, origin FROM tv_destination_ownership "
                "ORDER BY destination, tvdb_id"
            ).fetchall()
        return tuple(dict(row) for row in rows)

    def remove_ownership(self, destination: str, tvdb_id: int) -> None:
        """Clear stale ownership immediately after a successful exact removal."""
        if destination not in {"sonarr", "plex_watchlist"}:
            raise ValueError("TV destination is invalid")
        if not isinstance(tvdb_id, int) or isinstance(tvdb_id, bool) or tvdb_id <= 0:
            raise ValueError("TVDB ID must be positive")
        with self.connection() as connection:
            connection.execute(
                "DELETE FROM tv_destination_ownership WHERE destination = ? AND tvdb_id = ?",
                (destination, tvdb_id),
            )

    def record_action(self, action_id: str, action: str, status: str) -> None:
        if status not in {"planned", "completed", "failed", "skipped"}:
            raise ValueError("TV action status is invalid")
        with self.connection() as connection:
            connection.execute(
                """
                INSERT INTO tv_destination_actions (action_id, action, status)
                VALUES (?, ?, ?)
                ON CONFLICT(action_id) DO UPDATE SET action = excluded.action,
                    status = excluded.status, recorded_at = CURRENT_TIMESTAMP
                """,
                (action_id, action, status),
            )

    def record_action_effect(
        self,
        lease: TvRunLease,
        action_id: str,
        action: str,
        status: str,
        *,
        ownership: tuple[str, int, str] | None = None,
        remove_ownership: tuple[str, int] | None = None,
    ) -> None:
        """Atomically persist one audit row and its destination-state effect."""
        if status not in {"completed", "failed"}:
            raise ValueError("TV action status is invalid")
        if ownership is not None:
            self._validate_ownership(*ownership)
        if remove_ownership is not None:
            self._validate_destination_identity(*remove_ownership)
        if ownership is not None and remove_ownership is not None:
            raise ValueError("TV action effect cannot add and remove ownership")
        with self.connection() as connection:
            connection.execute("BEGIN IMMEDIATE")
            self._require_live_lease(connection, lease)
            if ownership is not None:
                destination, tvdb_id, origin = ownership
                connection.execute(
                    """
                    INSERT INTO tv_destination_ownership (destination, tvdb_id, origin)
                    VALUES (?, ?, ?)
                    ON CONFLICT(destination, tvdb_id) DO UPDATE SET origin = excluded.origin,
                        recorded_at = CURRENT_TIMESTAMP
                    """,
                    (destination, tvdb_id, origin),
                )
            elif remove_ownership is not None:
                destination, tvdb_id = remove_ownership
                connection.execute(
                    "DELETE FROM tv_destination_ownership "
                    "WHERE destination = ? AND tvdb_id = ?",
                    (destination, tvdb_id),
                )
            connection.execute(
                """
                INSERT INTO tv_destination_actions (action_id, action, status)
                VALUES (?, ?, ?)
                ON CONFLICT(action_id) DO UPDATE SET action = excluded.action,
                    status = excluded.status, recorded_at = CURRENT_TIMESTAMP
                """,
                (action_id, action, status),
            )

    def get_actions(self) -> tuple[dict[str, str], ...]:
        with self.connection() as connection:
            rows = connection.execute(
                "SELECT action_id, action, status FROM tv_destination_actions ORDER BY action_id"
            ).fetchall()
        return tuple(dict(row) for row in rows)  # type: ignore[return-value]

    def acquire_lease(self, owner: str, token: str) -> TvRunLease:
        owner = self._lease_value(owner, "owner")
        token = self._lease_value(token, "token")
        now = self._now()
        expires_at = now + self.lease_duration
        with self.connection() as connection:
            connection.execute("BEGIN IMMEDIATE")
            current = connection.execute(
                "SELECT owner, token, expires_at FROM tv_run_leases "
                "WHERE lease_key = 'tv_destination_sync'"
            ).fetchone()
            if current is None:
                connection.execute(
                    "INSERT INTO tv_run_leases "
                    "(lease_key, owner, token, acquired_at, heartbeat_at, expires_at) "
                    "VALUES ('tv_destination_sync', ?, ?, ?, ?, ?)",
                    (
                        owner,
                        token,
                        self._timestamp(now),
                        self._timestamp(now),
                        self._timestamp(expires_at),
                    ),
                )
            else:
                current_expiry = self._parse_timestamp(current["expires_at"])
                if current_expiry > now:
                    raise TvRunLeaseUnavailable("TV run lease is unavailable")
                updated = connection.execute(
                    "UPDATE tv_run_leases SET owner = ?, token = ?, acquired_at = ?, "
                    "heartbeat_at = ?, expires_at = ? "
                    "WHERE lease_key = 'tv_destination_sync' AND owner = ? "
                    "AND token = ? AND expires_at = ?",
                    (
                        owner,
                        token,
                        self._timestamp(now),
                        self._timestamp(now),
                        self._timestamp(expires_at),
                        current["owner"],
                        current["token"],
                        current["expires_at"],
                    ),
                )
                if updated.rowcount != 1:
                    raise TvRunLeaseUnavailable("TV run lease is unavailable")
                connection.execute(
                    "UPDATE tv_sync_run_claims SET terminal_reason = 'lease_lost' "
                    "WHERE owner = ? AND token = ? AND terminal_reason IS NULL AND EXISTS "
                    "(SELECT 1 FROM tv_sync_runs WHERE "
                    "tv_sync_runs.id = tv_sync_run_claims.run_id AND status = 'running')",
                    (current["owner"], current["token"]),
                )
                connection.execute(
                    "UPDATE tv_sync_runs SET status = 'failed', "
                    "finished_at = CURRENT_TIMESTAMP WHERE status = 'running' AND EXISTS "
                    "(SELECT 1 FROM tv_sync_run_claims WHERE "
                    "tv_sync_run_claims.run_id = tv_sync_runs.id AND owner = ? AND token = ?)",
                    (current["owner"], current["token"]),
                )
        return TvRunLease(owner, token, expires_at)

    def renew_lease(self, lease: TvRunLease) -> TvRunLease:
        if not isinstance(lease, TvRunLease):
            raise ValueError("TV run lease is invalid")
        now = self._now()
        expires_at = now + self.lease_duration
        with self.connection() as connection:
            connection.execute("BEGIN IMMEDIATE")
            renewed = connection.execute(
                "UPDATE tv_run_leases SET heartbeat_at = ?, expires_at = ? "
                "WHERE lease_key = 'tv_destination_sync' AND owner = ? AND token = ? "
                "AND expires_at > ?",
                (
                    self._timestamp(now),
                    self._timestamp(expires_at),
                    lease.owner,
                    lease.token,
                    self._timestamp(now),
                ),
            )
            if renewed.rowcount != 1:
                raise TvRunLeaseUnavailable("TV run lease was lost")
        return TvRunLease(lease.owner, lease.token, expires_at)

    def release_lease(self, lease: TvRunLease) -> bool:
        if not isinstance(lease, TvRunLease):
            raise ValueError("TV run lease is invalid")
        with self.connection() as connection:
            released = connection.execute(
                "DELETE FROM tv_run_leases WHERE lease_key = 'tv_destination_sync' "
                "AND owner = ? AND token = ?",
                (lease.owner, lease.token),
            )
        return released.rowcount == 1

    def _require_live_lease(
        self,
        connection: sqlite3.Connection,
        lease: TvRunLease,
    ) -> None:
        if not isinstance(lease, TvRunLease):
            raise ValueError("TV run lease is invalid")
        current = connection.execute(
            "SELECT 1 FROM tv_run_leases WHERE lease_key = 'tv_destination_sync' "
            "AND owner = ? AND token = ? AND expires_at > ?",
            (lease.owner, lease.token, self._timestamp(self._now())),
        ).fetchone()
        if current is None:
            raise TvRunLeaseUnavailable("TV run lease was lost")

    @staticmethod
    def _validate_destination_identity(destination: str, tvdb_id: int) -> None:
        if destination not in {"sonarr", "plex_watchlist"}:
            raise ValueError("TV destination is invalid")
        if not isinstance(tvdb_id, int) or isinstance(tvdb_id, bool) or tvdb_id <= 0:
            raise ValueError("TVDB ID must be positive")

    @classmethod
    def _validate_ownership(cls, destination: str, tvdb_id: int, origin: str) -> None:
        cls._validate_destination_identity(destination, tvdb_id)
        if origin not in {"worker", "manual"}:
            raise ValueError("TV ownership origin must be worker or manual")

    def _now(self) -> datetime:
        value = self.clock()
        if not isinstance(value, datetime) or value.tzinfo is None or value.utcoffset() is None:
            raise ValueError("TV lease clock must return a timezone-aware datetime")
        return value.astimezone(timezone.utc)

    @staticmethod
    def _timestamp(value: datetime) -> str:
        return value.astimezone(timezone.utc).isoformat(timespec="microseconds")

    @staticmethod
    def _parse_timestamp(value: object) -> datetime:
        if not isinstance(value, str):
            raise TvRunLeaseUnavailable("TV run lease is malformed")
        try:
            parsed = datetime.fromisoformat(value)
        except ValueError as error:
            raise TvRunLeaseUnavailable("TV run lease is malformed") from error
        if parsed.tzinfo is None or parsed.utcoffset() is None:
            raise TvRunLeaseUnavailable("TV run lease is malformed")
        return parsed.astimezone(timezone.utc)

    @staticmethod
    def _lease_value(value: object, name: str) -> str:
        if not isinstance(value, str) or not value.strip():
            raise ValueError(f"TV lease {name} is required")
        return value.strip()
