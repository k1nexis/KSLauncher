CREATE TABLE IF NOT EXISTS friend_requests (
  id TEXT PRIMARY KEY,
  from_friend_id TEXT NOT NULL,
  to_friend_id TEXT NOT NULL,
  status TEXT NOT NULL DEFAULT 'pending',
  created_at INTEGER NOT NULL,
  UNIQUE(from_friend_id, to_friend_id)
);
CREATE INDEX IF NOT EXISTS friend_requests_to_idx ON friend_requests(to_friend_id, status);
CREATE INDEX IF NOT EXISTS friend_requests_from_idx ON friend_requests(from_friend_id, status);

CREATE TABLE IF NOT EXISTS friendships (
  owner_id TEXT NOT NULL,
  friend_id TEXT NOT NULL,
  created_at INTEGER NOT NULL,
  PRIMARY KEY (owner_id, friend_id)
);
CREATE INDEX IF NOT EXISTS friendships_owner_idx ON friendships(owner_id, created_at);
