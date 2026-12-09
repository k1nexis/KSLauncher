CREATE TABLE IF NOT EXISTS friend_profiles (
  friend_id TEXT PRIMARY KEY,
  username TEXT NOT NULL,
  account_system TEXT NOT NULL,
  is_online INTEGER NOT NULL DEFAULT 0,
  is_playing INTEGER NOT NULL DEFAULT 0,
  server_name TEXT,
  server_ip TEXT,
  server_port INTEGER NOT NULL DEFAULT 25565,
  game_version TEXT,
  loader TEXT,
  mods_json TEXT,
  modpack_json TEXT,
  is_local_server INTEGER NOT NULL DEFAULT 0,
  last_seen_at INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS friend_profiles_username_idx ON friend_profiles(username COLLATE NOCASE);

CREATE TABLE IF NOT EXISTS friend_invites (
  id TEXT PRIMARY KEY,
  to_friend_id TEXT NOT NULL,
  from_friend_id TEXT NOT NULL,
  from_username TEXT NOT NULL,
  from_account_system TEXT NOT NULL,
  invite_json TEXT NOT NULL,
  created_at INTEGER NOT NULL,
  expires_at INTEGER NOT NULL
);
CREATE INDEX IF NOT EXISTS friend_invites_target ON friend_invites(to_friend_id, created_at);
