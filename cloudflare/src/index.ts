interface Env {
  DB: D1Database;
  ASSETS?: R2Bucket;
  RELEASES?: R2Bucket;
  TOKEN_SECRET: string;
  ALLOWED_ORIGIN: string;
  TOKEN_ISSUER: string;
  LAUNCHER_RELEASE_KEY: string;
  ADMIN_PASSWORD?: string;
  ELY_CLIENT_ID?: string;
  ELY_CLIENT_SECRET?: string;
  ELY_REDIRECT_URI?: string;
  DISCORD_PUBLIC_KEY?: string;
  GROQ_API_KEY?: string;
  GEMINI_API_KEY?: string;
  OPENROUTER_API_KEY?: string;
}
type Claims = { sub: string; sid: string; iss: string; iat: number; exp: number; role?: string };
const json = (data: unknown, status = 200) => new Response(JSON.stringify(data), { status, headers: { 'content-type':'application/json; charset=utf-8', 'cache-control':'no-store' } });
const b64url = (bytes: Uint8Array) => btoa(String.fromCharCode(...bytes)).replace(/=/g,'').replace(/\+/g,'-').replace(/\//g,'_');
const fromB64url = (text: string) => Uint8Array.from(atob(text.replace(/-/g,'+').replace(/_/g,'/') + '='.repeat((4-text.length%4)%4)), c=>c.charCodeAt(0));
const enc = new TextEncoder();
const randomId = () => crypto.randomUUID();
const randomSecret = (size=32) => { const bytes=crypto.getRandomValues(new Uint8Array(size)); return b64url(bytes); };

function validLoopbackCallback(value: string) {
  try { const u=new URL(value); return u.protocol==='http:' && (u.hostname==='127.0.0.1'||u.hostname==='localhost') && !!u.port && u.pathname==='/ely/callback' && !u.username && !u.password && !u.hash; } catch { return false; }
}

async function cleanupExpired(env: Env) {
  try {
    const now = Date.now();
    await env.DB.prepare('DELETE FROM ely_oauth_states WHERE expires_at < ?').bind(now).run();
    await env.DB.prepare('DELETE FROM ely_oauth_tickets WHERE expires_at < ?').bind(now).run();
    await env.DB.prepare('DELETE FROM sessions WHERE expires_at < ?').bind(now).run();
    await env.DB.prepare('DELETE FROM admin_sessions WHERE expires_at < ?').bind(now).run();
    await env.DB.prepare('DELETE FROM admin_rate_limits WHERE locked_until < ? AND window_start < ?').bind(now, now - 15 * 60_000).run();
    await env.DB.prepare('DELETE FROM friend_invites WHERE expires_at < ?').bind(now).run();
  } catch {}
}

let friendsTablesReady = false;
async function ensureFriendsTables(env: Env) {
  if (friendsTablesReady) return;
  await env.DB.prepare(`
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
    )
  `).run();
  await env.DB.prepare('CREATE INDEX IF NOT EXISTS friend_profiles_username_idx ON friend_profiles(username COLLATE NOCASE)').run();
  await env.DB.prepare(`
    CREATE TABLE IF NOT EXISTS friend_invites (
      id TEXT PRIMARY KEY,
      to_friend_id TEXT NOT NULL,
      from_friend_id TEXT NOT NULL,
      from_username TEXT NOT NULL,
      from_account_system TEXT NOT NULL,
      invite_json TEXT NOT NULL,
      created_at INTEGER NOT NULL,
      expires_at INTEGER NOT NULL
    )
  `).run();
  await env.DB.prepare('CREATE INDEX IF NOT EXISTS friend_invites_target ON friend_invites(to_friend_id, created_at)').run();
  await env.DB.prepare(`
    CREATE TABLE IF NOT EXISTS friend_requests (
      id TEXT PRIMARY KEY,
      from_friend_id TEXT NOT NULL,
      to_friend_id TEXT NOT NULL,
      status TEXT NOT NULL DEFAULT 'pending',
      created_at INTEGER NOT NULL,
      UNIQUE(from_friend_id, to_friend_id)
    )
  `).run();
  await env.DB.prepare('CREATE INDEX IF NOT EXISTS friend_requests_to_idx ON friend_requests(to_friend_id, status)').run();
  await env.DB.prepare('CREATE INDEX IF NOT EXISTS friend_requests_from_idx ON friend_requests(from_friend_id, status)').run();
  await env.DB.prepare(`
    CREATE TABLE IF NOT EXISTS friendships (
      owner_id TEXT NOT NULL,
      friend_id TEXT NOT NULL,
      created_at INTEGER NOT NULL,
      PRIMARY KEY (owner_id, friend_id)
    )
  `).run();
  await env.DB.prepare('CREATE INDEX IF NOT EXISTS friendships_owner_idx ON friendships(owner_id, created_at)').run();
  friendsTablesReady = true;
}

type FriendRequestJoinRow = {
  req_id: string;
  fid: string;
  created_at: number;
  username: string | null;
  account_system: string | null;
  is_online: number | null;
  last_seen_at: number | null;
};

type FriendshipJoinRow = FriendProfileRow & { fid: string };

async function fetchFriendLists(env: Env, myId: string, now: number) {
  const fRows = await env.DB.prepare(`
    SELECT f.friend_id AS fid, p.friend_id, p.username, p.account_system, p.is_online, p.is_playing,
           p.server_name, p.server_ip, p.server_port, p.game_version, p.loader,
           p.mods_json, p.modpack_json, p.is_local_server, p.last_seen_at
    FROM friendships f
    LEFT JOIN friend_profiles p ON p.friend_id = f.friend_id
    WHERE f.owner_id = ?
    ORDER BY f.created_at DESC
    LIMIT 200
  `).bind(myId).all<FriendshipJoinRow>();

  const friends = (fRows.results || []).map(r => {
    if (!r.friend_id) {
      return {
        friendId: r.fid,
        username: `Игрок ${r.fid.slice(3)}`,
        accountSystem: 'Offline',
        lastSeenAt: 0,
        presence: { isOnline: false, isPlaying: false, serverName: null, serverIp: null, serverPort: 25565, gameVersion: null, loader: 'vanilla', mods: [], modpack: null, isLocalHostedServer: false }
      };
    }
    return mapFriendRow(r, now);
  });

  const inRows = await env.DB.prepare(`
    SELECT r.id AS req_id, r.from_friend_id AS fid, r.created_at,
           p.username, p.account_system, p.is_online, p.last_seen_at
    FROM friend_requests r
    LEFT JOIN friend_profiles p ON p.friend_id = r.from_friend_id
    WHERE r.to_friend_id = ? AND r.status = 'pending'
    ORDER BY r.created_at DESC
    LIMIT 100
  `).bind(myId).all<FriendRequestJoinRow>();

  const outRows = await env.DB.prepare(`
    SELECT r.id AS req_id, r.to_friend_id AS fid, r.created_at,
           p.username, p.account_system, p.is_online, p.last_seen_at
    FROM friend_requests r
    LEFT JOIN friend_profiles p ON p.friend_id = r.to_friend_id
    WHERE r.from_friend_id = ? AND r.status = 'pending'
    ORDER BY r.created_at DESC
    LIMIT 100
  `).bind(myId).all<FriendRequestJoinRow>();

  const mapReq = (r: FriendRequestJoinRow) => {
    const isOnline = r.is_online === 1 && r.last_seen_at != null && (now - r.last_seen_at) <= FRIEND_ONLINE_TTL_MS;
    return {
      requestId: r.req_id,
      friendId: r.fid,
      username: r.username || `Игрок ${r.fid.slice(3)}`,
      accountSystem: r.account_system || 'Offline',
      isOnline,
      createdAt: r.created_at
    };
  };

  return {
    friends,
    incomingRequests: (inRows.results || []).map(mapReq),
    outgoingRequests: (outRows.results || []).map(mapReq)
  };
}

const FRIEND_ONLINE_TTL_MS = 45_000;
function normalizeFriendId(raw: unknown): string | null {
  if (typeof raw !== 'string') return null;
  const trimmed = raw.trim().toUpperCase();
  if (/^KS-\d{8}$/.test(trimmed)) return trimmed;
  if (/^\d{8}$/.test(trimmed)) return `KS-${trimmed}`;
  return null;
}

type FriendProfileRow = {
  friend_id: string;
  username: string;
  account_system: string;
  is_online: number;
  is_playing: number;
  server_name: string | null;
  server_ip: string | null;
  server_port: number;
  game_version: string | null;
  loader: string | null;
  mods_json: string | null;
  modpack_json: string | null;
  is_local_server: number;
  last_seen_at: number;
};

function mapFriendRow(row: FriendProfileRow, now: number) {
  const online = row.is_online === 1 && (now - row.last_seen_at) <= FRIEND_ONLINE_TTL_MS;
  let mods: unknown[] = [];
  let modpack: unknown = null;
  if (online && row.mods_json) {
    try { const parsed = JSON.parse(row.mods_json); if (Array.isArray(parsed)) mods = parsed; } catch {}
  }
  if (online && row.modpack_json) {
    try { modpack = JSON.parse(row.modpack_json); } catch {}
  }
  return {
    friendId: row.friend_id,
    username: row.username,
    accountSystem: row.account_system,
    lastSeenAt: row.last_seen_at,
    presence: {
      isOnline: online,
      isPlaying: online && row.is_playing === 1,
      serverName: online ? row.server_name : null,
      serverIp: online ? row.server_ip : null,
      serverPort: row.server_port || 25565,
      gameVersion: online ? row.game_version : null,
      loader: online ? (row.loader || 'vanilla') : 'vanilla',
      mods,
      modpack,
      isLocalHostedServer: online && row.is_local_server === 1
    }
  };
}

function timingSafeEqualBytes(a: Uint8Array, b: Uint8Array): boolean {
  if (a.length !== b.length) return false;
  let diff = 0;
  for (let i = 0; i < a.length; i++) diff |= a[i] ^ b[i];
  return diff === 0;
}

async function ensureAdminTables(env: Env) {
  await env.DB.prepare(`
    CREATE TABLE IF NOT EXISTS admin_sessions (
      id TEXT PRIMARY KEY,
      ip_hash TEXT NOT NULL,
      expires_at INTEGER NOT NULL,
      created_at INTEGER NOT NULL
    )
  `).run();
  await env.DB.prepare(`
    CREATE TABLE IF NOT EXISTS admin_rate_limits (
      ip_hash TEXT PRIMARY KEY,
      failures INTEGER NOT NULL,
      window_start INTEGER NOT NULL,
      locked_until INTEGER NOT NULL
    )
  `).run();
  await env.DB.prepare(`
    CREATE TABLE IF NOT EXISTS admin_credentials (
      id TEXT PRIMARY KEY,
      salt TEXT NOT NULL,
      hash TEXT NOT NULL,
      updated_at INTEGER NOT NULL
    )
  `).run();
}

async function hashClientIp(request: Request, env: Env): Promise<string> {
  const ip = request.headers.get('cf-connecting-ip') || request.headers.get('x-forwarded-for')?.split(',')[0]?.trim() || 'unknown';
  const key = await crypto.subtle.importKey('raw', enc.encode(env.TOKEN_SECRET), { name: 'HMAC', hash: 'SHA-256' }, false, ['sign']);
  const sig = new Uint8Array(await crypto.subtle.sign('HMAC', key, enc.encode(ip)));
  return b64url(sig);
}

async function checkAdminRateLimit(ipHash: string, env: Env): Promise<{ allowed: boolean; retryAfterSeconds?: number }> {
  const now = Date.now();
  const row = await env.DB.prepare('SELECT failures, window_start, locked_until FROM admin_rate_limits WHERE ip_hash = ?')
    .bind(ipHash)
    .first<{ failures: number; window_start: number; locked_until: number }>();
  if (!row) return { allowed: true };
  if (row.locked_until > now) {
    return { allowed: false, retryAfterSeconds: Math.max(1, Math.ceil((row.locked_until - now) / 1000)) };
  }
  return { allowed: true };
}

async function recordAdminFailure(ipHash: string, env: Env): Promise<{ locked: boolean; attemptsLeft: number; retryAfterSeconds?: number }> {
  const now = Date.now();
  const windowMs = 15 * 60_000;
  const maxFailures = 5;
  const row = await env.DB.prepare('SELECT failures, window_start, locked_until FROM admin_rate_limits WHERE ip_hash = ?')
    .bind(ipHash)
    .first<{ failures: number; window_start: number; locked_until: number }>();

  let failures = 1;
  let windowStart = now;
  if (row && (now - row.window_start) < windowMs && row.locked_until <= now) {
    failures = row.failures + 1;
    windowStart = row.window_start;
  }

  const lockedUntil = failures >= maxFailures ? now + windowMs : 0;
  await env.DB.prepare(`
    INSERT INTO admin_rate_limits (ip_hash, failures, window_start, locked_until)
    VALUES (?, ?, ?, ?)
    ON CONFLICT(ip_hash) DO UPDATE SET failures = excluded.failures, window_start = excluded.window_start, locked_until = excluded.locked_until
  `).bind(ipHash, failures, windowStart, lockedUntil).run();

  return {
    locked: lockedUntil > now,
    attemptsLeft: Math.max(0, maxFailures - failures),
    retryAfterSeconds: lockedUntil > now ? Math.ceil(windowMs / 1000) : undefined
  };
}

async function verifyAdminPassword(candidate: string, env: Env): Promise<boolean> {
  if (!candidate || candidate.length > 256) return false;
  const cred = await env.DB.prepare('SELECT salt, hash FROM admin_credentials WHERE id = ?')
    .bind('primary')
    .first<{ salt: string; hash: string }>();

  if (cred) {
    const computed = await hashPassword(candidate, fromB64url(cred.salt));
    return timingSafeEqualBytes(computed, fromB64url(cred.hash));
  }

  if (!env.ADMIN_PASSWORD) return false;
  const a = new Uint8Array(await crypto.subtle.digest('SHA-256', enc.encode(candidate)));
  const b = new Uint8Array(await crypto.subtle.digest('SHA-256', enc.encode(env.ADMIN_PASSWORD)));
  return timingSafeEqualBytes(a, b);
}

async function authenticateAdmin(request: Request, env: Env): Promise<Claims | null> {
  const token = request.headers.get('authorization')?.replace(/^Bearer\s+/i, '');
  if (!token) return null;
  const claims = await verifyToken(token, env);
  if (!claims || claims.role !== 'admin' || claims.sub !== 'admin') return null;
  await ensureAdminTables(env);
  const session = await env.DB.prepare('SELECT id FROM admin_sessions WHERE id = ? AND expires_at > ?')
    .bind(claims.sid, Date.now())
    .first<{ id: string }>();
  return session ? claims : null;
}

async function issueAdminSession(ipHash: string, env: Env) {
  const nowSec = Math.floor(Date.now() / 1000);
  const sid = randomId();
  const expSec = nowSec + 60 * 60 * 12; // 12 часов
  await env.DB.prepare('INSERT INTO admin_sessions (id, ip_hash, expires_at, created_at) VALUES (?, ?, ?, ?)')
    .bind(sid, ipHash, expSec * 1000, nowSec * 1000)
    .run();
  const accessToken = await signToken({ sub: 'admin', role: 'admin', sid, iss: env.TOKEN_ISSUER, iat: nowSec, exp: expSec }, env.TOKEN_SECRET);
  return { accessToken, expiresAt: expSec };
}

function validatePngGeometry(bytes: Uint8Array, kind: 'skin' | 'cape'): string | null {
  if (bytes.length < 24) return 'Файл повреждён или слишком мал';
  const sig = [137, 80, 78, 71, 13, 10, 26, 10];
  for (let i = 0; i < 8; i++) {
    if (bytes[i] !== sig[i]) return 'Файл не является изображением PNG';
  }
  const view = new DataView(bytes.buffer, bytes.byteOffset, bytes.byteLength);
  const width = view.getUint32(16);
  const height = view.getUint32(20);

  if (kind === 'skin') {
    const isValid = (width === 64 && height === 64) || (width === 64 && height === 32) || (width === 128 && height === 128);
    if (!isValid) return `Некорректное разрешение скина (${width}x${height}). Ожидается 64x64 или 64x32.`;
  } else if (kind === 'cape') {
    const isValid = (width === 64 && height === 32) || (width === 22 && height === 17) || (width === 128 && height === 64);
    if (!isValid) return `Некорректное разрешение плаща (${width}x${height}). Ожидается 64x32.`;
  }
  return null;
}

async function encryptTicket(value: unknown, secret: string) {
  const keyBytes=await crypto.subtle.digest('SHA-256',enc.encode(secret));
  const key=await crypto.subtle.importKey('raw',keyBytes,{name:'AES-GCM'},false,['encrypt']);
  const iv=crypto.getRandomValues(new Uint8Array(12));
  const cipher=await crypto.subtle.encrypt({name:'AES-GCM',iv},key,enc.encode(JSON.stringify(value)));
  return {iv:b64url(iv),cipher:b64url(new Uint8Array(cipher))};
}
async function decryptTicket(cipher: string, iv: string, secret: string) {
  const keyBytes=await crypto.subtle.digest('SHA-256',enc.encode(secret));
  const key=await crypto.subtle.importKey('raw',keyBytes,{name:'AES-GCM'},false,['decrypt']);
  const plain=await crypto.subtle.decrypt({name:'AES-GCM',iv:fromB64url(iv)},key,fromB64url(cipher));
  return JSON.parse(new TextDecoder().decode(plain)) as {accessToken:string;username:string;uuid:string;expiresAt:number};
}
function localRedirect(uri: string, values: Record<string,string>) { const target=new URL(uri); for(const [k,v] of Object.entries(values)) target.searchParams.set(k,v); return Response.redirect(target.toString(),302); }

async function signToken(claims: Claims, secret: string) {
  const head = b64url(enc.encode(JSON.stringify({ alg:'HS256', typ:'JWT' })));
  const body = b64url(enc.encode(JSON.stringify(claims)));
  const key = await crypto.subtle.importKey('raw',enc.encode(secret),{name:'HMAC',hash:'SHA-256'},false,['sign']);
  const sig = new Uint8Array(await crypto.subtle.sign('HMAC',key,enc.encode(`${head}.${body}`)));
  return `${head}.${body}.${b64url(sig)}`;
}
async function verifyToken(token: string, env: Env): Promise<Claims|null> {
  const [head,body,sig] = token.split('.'); if (!head || !body || !sig) return null;
  try {
    const key = await crypto.subtle.importKey('raw',enc.encode(env.TOKEN_SECRET),{name:'HMAC',hash:'SHA-256'},false,['verify']);
    const ok = await crypto.subtle.verify('HMAC',key,fromB64url(sig),enc.encode(`${head}.${body}`));
    const claims = JSON.parse(new TextDecoder().decode(fromB64url(body))) as Claims;
    return ok && claims.iss===env.TOKEN_ISSUER && claims.exp>Date.now()/1000 ? claims : null;
  } catch { return null; }
}
async function hashPassword(password: string, salt: Uint8Array) {
  const key = await crypto.subtle.importKey('raw',enc.encode(password),'PBKDF2',false,['deriveBits']);
  return new Uint8Array(await crypto.subtle.deriveBits({name:'PBKDF2',salt,iterations:100_000,hash:'SHA-256'},key,256));
}
async function authenticate(request: Request, env: Env) {
  const token = request.headers.get('authorization')?.replace(/^Bearer\s+/i,''); if (!token) return null;
  const claims = await verifyToken(token,env); if (!claims) return null;
  const session = await env.DB.prepare('SELECT user_id FROM sessions WHERE id=? AND expires_at>?').bind(claims.sid,Date.now()).first<{user_id:string}>();
  return session?.user_id===claims.sub ? claims : null;
}
async function issueSession(userId: string, env: Env) {
  const now = Math.floor(Date.now()/1000), sid = randomId(), exp = now + 60*60*24*30;
  await env.DB.prepare('INSERT INTO sessions(id,user_id,expires_at,created_at) VALUES(?,?,?,?)').bind(sid,userId,exp*1000,now*1000).run();
  const accessToken = await signToken({sub:userId,sid,iss:env.TOKEN_ISSUER,iat:now,exp},env.TOKEN_SECRET);
  return { accessToken, expiresAt:exp };
}
function validateIdentity(email: unknown, username: unknown, password: unknown) {
  if (typeof email!=='string' || !/^[^\s@]+@[^\s@]+\.[^\s@]+$/.test(email) || email.length>254) return 'Некорректный email';
  if (typeof username!=='string' || !/^[A-Za-z0-9_]{3,16}$/.test(username)) return 'Ник: 3–16 символов A–Z, 0–9 или _';
  if (typeof password!=='string' || password.length<8 || password.length>128) return 'Пароль должен содержать не менее 8 символов';
  return null;
}

export default {
  async fetch(request: Request, env: Env, ctx: ExecutionContext): Promise<Response> {
    const url = new URL(request.url), origin = request.headers.get('origin');
    const allowedOrigins = new Set([
      env.ALLOWED_ORIGIN,
      'https://kslauncher.com',
      'https://www.kslauncher.com',
      'https://kslauncher.pages.dev',
      'https://k1nexis.github.io'
    ].filter(Boolean));
    let isAllowedOrigin = !!(origin && allowedOrigins.has(origin));
    if (origin && !isAllowedOrigin) {
      try {
        const parsedOrigin = new URL(origin);
        // Allow HTTPS preview URLs issued by this Pages project, while keeping
        // unrelated origins outside the API's browser access list.
        isAllowedOrigin = parsedOrigin.protocol === 'https:' &&
          parsedOrigin.hostname.endsWith('.kslauncher.pages.dev');
      } catch { /* invalid Origin header remains disallowed */ }
    }
    const headers = {
      'access-control-allow-origin': isAllowedOrigin && origin ? origin : (env.ALLOWED_ORIGIN || 'https://kslauncher.pages.dev'),
      'access-control-allow-methods': 'GET,POST,PUT,DELETE,OPTIONS',
      'access-control-allow-headers': 'content-type,authorization',
      'x-content-type-options': 'nosniff',
      'x-frame-options': 'DENY',
      'vary': 'Origin'
    };
    if (request.method==='OPTIONS') return new Response(null,{status:204,headers});

    // Auto-clean expired records in background
    ctx.waitUntil(cleanupExpired(env));

    const route = async (): Promise<Response> => {
      if (url.pathname==='/v1/health' && request.method==='GET') return json({ok:true});
      if (url.pathname==='/v1/ely/start' && request.method==='GET') {
        if(!env.ELY_CLIENT_ID || !env.ELY_REDIRECT_URI) return json({error:'Вход Ely.by ещё не настроен в Worker'},503);
        const returnUri=url.searchParams.get('return_uri')||'';
        if(!validLoopbackCallback(returnUri)) return json({error:'Некорректный локальный адрес возврата'},400);
        const state=randomSecret(32), expires=Date.now()+10*60_000;
        await env.DB.prepare('INSERT INTO ely_oauth_states(state,return_uri,expires_at) VALUES(?,?,?)').bind(state,returnUri,expires).run();
        const authorize=new URL('https://account.ely.by/oauth2/v1');
        authorize.searchParams.set('client_id',env.ELY_CLIENT_ID); authorize.searchParams.set('redirect_uri',env.ELY_REDIRECT_URI);
        authorize.searchParams.set('response_type','code'); authorize.searchParams.set('scope','account_info minecraft_server_session'); authorize.searchParams.set('state',state);
        const prompt = url.searchParams.get('prompt') || 'select_account';
        authorize.searchParams.set('prompt', prompt);
        return json({authorizationUrl:authorize.toString(),state});
      }
      if (url.pathname==='/v1/ely/callback' && request.method==='GET') {
        const state=url.searchParams.get('state')||'';
        const row=await env.DB.prepare('SELECT return_uri FROM ely_oauth_states WHERE state=? AND expires_at>?').bind(state,Date.now()).first<{return_uri:string}>();
        if(!row || !validLoopbackCallback(row.return_uri)) return json({error:'Сеанс входа истёк. Повторите вход в лаунчере.'},400);
        await env.DB.prepare('DELETE FROM ely_oauth_states WHERE state=?').bind(state).run();
        if(url.searchParams.has('error')) return localRedirect(row.return_uri,{error:'ely_cancelled',state});
        const code=url.searchParams.get('code'); if(!code || !env.ELY_CLIENT_ID || !env.ELY_CLIENT_SECRET || !env.ELY_REDIRECT_URI) return localRedirect(row.return_uri,{error:'ely_failed',state});
        try {
          const form=new URLSearchParams({client_id:env.ELY_CLIENT_ID,client_secret:env.ELY_CLIENT_SECRET,redirect_uri:env.ELY_REDIRECT_URI,grant_type:'authorization_code',code});
          const tokenResponse=await fetch('https://account.ely.by/api/oauth2/v1/token',{method:'POST',headers:{'content-type':'application/x-www-form-urlencoded'},body:form});
          if(!tokenResponse.ok) return localRedirect(row.return_uri,{error:'ely_failed',state});
          const token=await tokenResponse.json() as {access_token?:string;expires_in?:number}; if(!token.access_token) return localRedirect(row.return_uri,{error:'ely_failed',state});
          const infoResponse=await fetch('https://account.ely.by/api/account/v1/info',{headers:{authorization:`Bearer ${token.access_token}`}});
          if(!infoResponse.ok) return localRedirect(row.return_uri,{error:'ely_failed',state});
          const info=await infoResponse.json() as {id?:string;uuid?:string;username?:string;preferredLanguage?:string};
          const username=info.username; const uuid=info.uuid||info.id;
          if(!username || !uuid) return localRedirect(row.return_uri,{error:'ely_failed',state});
          const ticket=randomSecret(32), expiresAt=Date.now()+Math.max(60,Math.min(token.expires_in||3600,86400))*1000;
          const encrypted=await encryptTicket({accessToken:token.access_token,username,uuid,expiresAt},env.TOKEN_SECRET);
          await env.DB.prepare('INSERT INTO ely_oauth_tickets(ticket,payload_ciphertext,payload_iv,expires_at) VALUES(?,?,?,?)').bind(ticket,encrypted.cipher,encrypted.iv,Date.now()+5*60_000).run();
          return localRedirect(row.return_uri,{ticket,state});
        } catch { return localRedirect(row.return_uri,{error:'ely_failed',state}); }
      }
      if (url.pathname==='/v1/ely/exchange' && request.method==='POST') {
        const body=await request.json() as {ticket?:unknown}; if(typeof body.ticket!=='string' || body.ticket.length>128) return json({error:'Некорректный билет входа'},400);
        const row=await env.DB.prepare('SELECT payload_ciphertext,payload_iv FROM ely_oauth_tickets WHERE ticket=? AND expires_at>?').bind(body.ticket,Date.now()).first<{payload_ciphertext:string;payload_iv:string}>();
        if(!row) return json({error:'Билет входа истёк или уже использован'},401);
        await env.DB.prepare('DELETE FROM ely_oauth_tickets WHERE ticket=?').bind(body.ticket).run();
        try { return json(await decryptTicket(row.payload_ciphertext,row.payload_iv,env.TOKEN_SECRET)); }
        catch { return json({error:'Не удалось проверить билет Ely.by'},401); }
      }
      if (url.pathname==='/v1/download' && request.method==='GET') {
        const object=await env.RELEASES?.get(env.LAUNCHER_RELEASE_KEY);
        if(!object) return json({error:'Релиз лаунчера ещё не загружен'},404);
        return new Response(object.body,{headers:{'content-type':'application/octet-stream','content-length':String(object.size),'content-disposition':'attachment; filename="KSLauncher.exe"','cache-control':'public, max-age=300','x-content-type-options':'nosniff'}});
      }
      if (url.pathname==='/v1/auth/register' && request.method==='POST') {
        const body = await request.json() as {email?:unknown;username?:unknown;password?:unknown};
        const error = validateIdentity(body.email,body.username,body.password); if(error) return json({error},400);
        const email = (body.email as string).toLowerCase(), username=body.username as string, salt=crypto.getRandomValues(new Uint8Array(16)), userId=randomId();
        const digest=await hashPassword(body.password as string,salt);
        try { await env.DB.prepare('INSERT INTO users(id,email,username,password_salt,password_hash,created_at) VALUES(?,?,?,?,?,?)').bind(userId,email,username,b64url(salt),b64url(digest),Date.now()).run(); }
        catch { return json({error:'Email или ник уже занят'},409); }
        return json({account:{id:userId,username,uuid:userId.replaceAll('-','')},...(await issueSession(userId,env))},201);
      }
      if (url.pathname==='/v1/auth/login' && request.method==='POST') {
        const body=await request.json() as {email?:string;password?:string};
        if (!body.email || typeof body.password!=='string') return json({error:'Укажите email и пароль'},400);
        const user=await env.DB.prepare('SELECT id,email,username,password_salt,password_hash FROM users WHERE email=?').bind(body.email.toLowerCase()).first<{id:string;email:string;username:string;password_salt:string;password_hash:string}>();
        if(!user) return json({error:'Неверные учётные данные'},401);
        const computed=await hashPassword(body.password,fromB64url(user.password_salt));
        const a=fromB64url(b64url(computed)), b=fromB64url(user.password_hash);
        if(a.length!==b.length) return json({error:'Неверные учётные данные'},401);
        let difference=0; for(let i=0;i<a.length;i++) difference|=a[i]^b[i];
        if(difference!==0) return json({error:'Неверные учётные данные'},401);
        return json({account:{id:user.id,username:user.username,uuid:user.id.replaceAll('-','')},...(await issueSession(user.id,env))});
      }
      if (url.pathname==='/v1/auth/logout' && request.method==='POST') {
        const claims=await authenticate(request,env); if(!claims) return json({error:'Требуется авторизация'},401);
        await env.DB.prepare('DELETE FROM sessions WHERE id=?').bind(claims.sid).run(); return json({ok:true});
      }
      if (url.pathname==='/v1/me' && request.method==='GET') {
        const claims=await authenticate(request,env); if(!claims) return json({error:'Требуется авторизация'},401);
        const user=await env.DB.prepare('SELECT id,username,created_at FROM users WHERE id=?').bind(claims.sub).first<{id:string;username:string;created_at:number}>();
        const items=await env.DB.prepare('SELECT kind,object_key,created_at FROM cosmetics WHERE user_id=?').bind(claims.sub).all<{kind:string;object_key:string;created_at:number}>();
        return json({account:user,cosmetics:items.results.map(x=>({kind:x.kind,url:`/v1/cosmetics/${x.kind}/${claims.sub}`,createdAt:x.created_at}))});
      }
      const upload=url.pathname.match(/^\/v1\/cosmetics\/(skin|cape)$/);
      if(upload && request.method==='PUT') {
        const claims=await authenticate(request,env); if(!claims) return json({error:'Требуется авторизация'},401);
        const type=request.headers.get('content-type')||'', size=Number(request.headers.get('content-length')||0);
        if(type!=='image/png' || size<1 || size>4*1024*1024) return json({error:'Ожидается PNG до 4 МБ'},400);
        const bytes=new Uint8Array(await request.arrayBuffer());
        if(bytes.byteLength>4*1024*1024) return json({error:'Файл больше 4 МБ'},413);

        const kind=upload[1] as 'skin' | 'cape';
        const geoError = validatePngGeometry(bytes, kind);
        if (geoError) return json({error: geoError}, 400);

        let key = `users/${claims.sub}/${kind}.png`;
        if (env.ASSETS) {
          await env.ASSETS.put(key,bytes,{httpMetadata:{contentType:'image/png',cacheControl:'public, max-age=300'}});
        } else {
          let binary = '';
          const len = bytes.byteLength;
          for (let i = 0; i < len; i++) {
            binary += String.fromCharCode(bytes[i]);
          }
          key = `data:image/png;base64,${btoa(binary)}`;
        }
        await env.DB.prepare('INSERT INTO cosmetics(id,user_id,kind,object_key,content_type,created_at) VALUES(?,?,?,?,?,?) ON CONFLICT(user_id,kind) DO UPDATE SET object_key=excluded.object_key,created_at=excluded.created_at').bind(randomId(),claims.sub,kind,key,'image/png',Date.now()).run();
        return json({kind,url:`/v1/cosmetics/${kind}/${claims.sub}`},201);
      }
      const publicCosmetic=url.pathname.match(/^\/v1\/cosmetics\/by-username\/([A-Za-z0-9_]{3,32})\/(skin|cape)$/);
      if (publicCosmetic && request.method==='GET') {
        const username=publicCosmetic[1], kind=publicCosmetic[2];
        const user=await env.DB.prepare('SELECT id FROM users WHERE username = ? COLLATE NOCASE').bind(username).first<{id:string}>();
        if (!user) return json({error:'Не найдено'},404);
        const row=await env.DB.prepare('SELECT object_key FROM cosmetics WHERE user_id=? AND kind=?').bind(user.id,kind).first<{object_key:string}>();
        if (!row) return json({error:'Не найдено'},404);
        if (row.object_key.startsWith('data:image/png;base64,')) {
          const binary=atob(row.object_key.slice('data:image/png;base64,'.length));
          const bytes=new Uint8Array(binary.length);
          for(let i=0;i<binary.length;i++) bytes[i]=binary.charCodeAt(i);
          return new Response(bytes,{headers:{'content-type':'image/png','cache-control':'public, max-age=300','x-content-type-options':'nosniff'}});
        }
        if (!env.ASSETS) return json({error:'Косметика временно недоступна без R2'},503);
        const object=await env.ASSETS.get(row.object_key);
        if (!object) return json({error:'Не найдено'},404);
        return new Response(object.body,{headers:{'content-type':'image/png','cache-control':'public, max-age=300','x-content-type-options':'nosniff'}});
      }
      const asset=url.pathname.match(/^\/v1\/cosmetics\/(skin|cape)\/([\w-]+)$/);
      if(asset && request.method==='GET') {
        const kind=asset[1], owner=asset[2];
        const row=await env.DB.prepare('SELECT object_key FROM cosmetics WHERE user_id=? AND kind=?').bind(owner,kind).first<{object_key:string}>();
        if(!row) return json({error:'Не найдено'},404);
        if (row.object_key.startsWith('data:image/png;base64,')) {
          const b64 = row.object_key.slice('data:image/png;base64,'.length);
          const binary = atob(b64);
          const bytes = new Uint8Array(binary.length);
          for (let i = 0; i < binary.length; i++) {
            bytes[i] = binary.charCodeAt(i);
          }
          return new Response(bytes, {headers:{'content-type':'image/png','cache-control':'public, max-age=300','x-content-type-options':'nosniff'}});
        }
        if(!env.ASSETS) return json({error:'Косметика временно недоступна без R2'},503);
        const object=await env.ASSETS.get(row.object_key); if(!object) return json({error:'Не найдено'},404);
        return new Response(object.body,{headers:{'content-type':'image/png','cache-control':'public, max-age=300','x-content-type-options':'nosniff'}});
      }
      // --- ЗАЩИЩЁННАЯ АДМИН-АВТОРИЗАЦИЯ ---
      if (url.pathname === '/v1/admin/login' && request.method === 'POST') {
        await ensureAdminTables(env);
        const ipHash = await hashClientIp(request, env);
        const limit = await checkAdminRateLimit(ipHash, env);
        if (!limit.allowed) {
          return json({
            error: `Слишком много неудачных попыток. Блокировка на ${Math.ceil((limit.retryAfterSeconds || 60) / 60)} мин.`,
            retryAfterSeconds: limit.retryAfterSeconds
          }, 429);
        }

        let body: { password?: unknown };
        try {
          body = await request.json() as { password?: unknown };
        } catch {
          return json({ error: 'Некорректный JSON-запрос' }, 400);
        }

        if (typeof body.password !== 'string' || body.password.length === 0 || body.password.length > 256) {
          return json({ error: 'Укажите пароль администратора' }, 400);
        }

        if (!env.ADMIN_PASSWORD) {
          const hasStoredCred = await env.DB.prepare('SELECT id FROM admin_credentials WHERE id = ?').bind('primary').first();
          if (!hasStoredCred) return json({ error: 'ADMIN_PASSWORD ещё не настроен на сервере' }, 503);
        }

        const ok = await verifyAdminPassword(body.password, env);
        if (!ok) {
          const fail = await recordAdminFailure(ipHash, env);
          if (fail.locked) {
            return json({
              error: 'Превышен лимит попыток входа. Доступ заблокирован на 15 минут.',
              retryAfterSeconds: fail.retryAfterSeconds
            }, 429);
          }
          return json({
            error: `Неверный пароль администратора (осталось попыток: ${fail.attemptsLeft})`,
            attemptsLeft: fail.attemptsLeft
          }, 401);
        }

        await env.DB.prepare('DELETE FROM admin_rate_limits WHERE ip_hash = ?').bind(ipHash).run();
        const session = await issueAdminSession(ipHash, env);
        return json({ ok: true, ...session });
      }

      if (url.pathname === '/v1/admin/me' && request.method === 'GET') {
        const admin = await authenticateAdmin(request, env);
        if (!admin) return json({ error: 'Требуется авторизация администратора' }, 401);
        return json({ ok: true, expiresAt: admin.exp });
      }

      if (url.pathname === '/v1/admin/logout' && request.method === 'POST') {
        const admin = await authenticateAdmin(request, env);
        if (!admin) return json({ error: 'Требуется авторизация администратора' }, 401);
        await env.DB.prepare('DELETE FROM admin_sessions WHERE id = ?').bind(admin.sid).run();
        return json({ ok: true });
      }

      if (url.pathname === '/v1/admin/password' && request.method === 'POST') {
        const admin = await authenticateAdmin(request, env);
        if (!admin) return json({ error: 'Требуется авторизация администратора' }, 401);

        const body = await request.json() as { currentPassword?: unknown; newPassword?: unknown };
        if (typeof body.currentPassword !== 'string' || typeof body.newPassword !== 'string') {
          return json({ error: 'Укажите текущий и новый пароль' }, 400);
        }
        if (body.newPassword.length < 10 || body.newPassword.length > 128) {
          return json({ error: 'Новый пароль должен быть от 10 до 128 символов' }, 400);
        }
        if (!(await verifyAdminPassword(body.currentPassword, env))) {
          return json({ error: 'Текущий пароль указан неверно' }, 401);
        }

        const salt = crypto.getRandomValues(new Uint8Array(16));
        const digest = await hashPassword(body.newPassword, salt);
        await env.DB.prepare(`
          INSERT INTO admin_credentials (id, salt, hash, updated_at)
          VALUES ('primary', ?, ?, ?)
          ON CONFLICT(id) DO UPDATE SET salt = excluded.salt, hash = excluded.hash, updated_at = excluded.updated_at
        `).bind(b64url(salt), b64url(digest), Date.now()).run();

        // Инвалидируем все остальные сессии администратора
        await env.DB.prepare('DELETE FROM admin_sessions WHERE id != ?').bind(admin.sid).run();
        return json({ ok: true });
      }

      // --- РЕАЛЬНАЯ АНАЛИТИКА (TELEMETRY) ---
      if (url.pathname === '/v1/telemetry/event' && request.method === 'POST') {
        try {
          const body = await request.json<any>();
          const eventType = String(body.event_type || 'launch').slice(0, 32);
          const sessionId = String(body.session_id || randomId()).slice(0, 64);
          const version = body.version ? String(body.version).slice(0, 32) : null;
          const loader = body.loader ? String(body.loader).slice(0, 32) : null;
          const os = body.os ? String(body.os).slice(0, 64) : 'Windows';
          const now = Date.now();

          await env.DB.prepare(`
            CREATE TABLE IF NOT EXISTS telemetry_events (
              id TEXT PRIMARY KEY,
              event_type TEXT NOT NULL,
              session_id TEXT NOT NULL,
              version TEXT,
              loader TEXT,
              os TEXT,
              created_at INTEGER NOT NULL
            )
          `).run();

          await env.DB.prepare(`
            INSERT INTO telemetry_events (id, event_type, session_id, version, loader, os, created_at)
            VALUES (?, ?, ?, ?, ?, ?, ?)
          `).bind(randomId(), eventType, sessionId, version, loader, os, now).run();

          return json({ ok: true, timestamp: now });
        } catch (e: any) {
          return json({ error: e.message }, 500);
        }
      }

      if (url.pathname === '/v1/telemetry/stats' && request.method === 'GET') {
        const admin = await authenticateAdmin(request, env);
        if (!admin) return json({ error: 'Доступ запрещён: требуется токен администратора' }, 401);
        try {
          await env.DB.prepare(`
            CREATE TABLE IF NOT EXISTS telemetry_events (
              id TEXT PRIMARY KEY,
              event_type TEXT NOT NULL,
              session_id TEXT NOT NULL,
              version TEXT,
              loader TEXT,
              os TEXT,
              created_at INTEGER NOT NULL
            )
          `).run();

          const now = Date.now();
          const dayAgo = now - 24 * 3600 * 1000;
          const weekAgo = now - 7 * 24 * 3600 * 1000;

          const totalRow = await env.DB.prepare('SELECT COUNT(*) as count FROM telemetry_events').first<{ count: number }>();
          const totalEvents = totalRow?.count || 0;

          const uniqueRow = await env.DB.prepare('SELECT COUNT(DISTINCT session_id) as count FROM telemetry_events').first<{ count: number }>();
          const uniqueUsers = uniqueRow?.count || 0;

          const activeTodayRow = await env.DB.prepare('SELECT COUNT(DISTINCT session_id) as count FROM telemetry_events WHERE created_at >= ?').bind(dayAgo).first<{ count: number }>();
          const activeToday = activeTodayRow?.count || 0;

          const activeWeekRow = await env.DB.prepare('SELECT COUNT(DISTINCT session_id) as count FROM telemetry_events WHERE created_at >= ?').bind(weekAgo).first<{ count: number }>();
          const activeWeek = activeWeekRow?.count || 0;

          const versionRows = await env.DB.prepare(`
            SELECT version, COUNT(*) as count 
            FROM telemetry_events 
            WHERE event_type = 'game_start' AND version IS NOT NULL 
            GROUP BY version 
            ORDER BY count DESC 
            LIMIT 5
          `).all<{ version: string; count: number }>();

          const loaderRows = await env.DB.prepare(`
            SELECT loader, COUNT(*) as count 
            FROM telemetry_events 
            WHERE event_type = 'game_start' AND loader IS NOT NULL 
            GROUP BY loader 
            ORDER BY count DESC 
            LIMIT 5
          `).all<{ loader: string; count: number }>();

          const recentRows = await env.DB.prepare(`
            SELECT event_type, version, loader, os, created_at 
            FROM telemetry_events 
            ORDER BY created_at DESC 
            LIMIT 15
          `).all<{ event_type: string; version: string; loader: string; os: string; created_at: number }>();

          return json({
            totalEvents,
            uniqueUsers,
            activeToday,
            activeWeek,
            versions: versionRows.results || [],
            loaders: loaderRows.results || [],
            recentEvents: recentRows.results || []
          });
        } catch (e: any) {
          return json({ error: e.message }, 500);
        }
      }

      if (url.pathname === '/v1/telemetry/reset' && request.method === 'POST') {
        const admin = await authenticateAdmin(request, env);
        if (!admin) return json({ error: 'Доступ запрещён: требуется токен администратора' }, 401);
        try {
          await env.DB.prepare('DELETE FROM telemetry_events').run();
          return json({ success: true, message: 'История аналитики очищена' });
        } catch (e: any) {
          return json({ error: e.message }, 500);
        }
      }

      // --- КОНТЕНТ ЛАУНЧЕРА И МОНИТОРИНГ СЕРВЕРОВ ---
      if (url.pathname === '/v1/content/home' && request.method === 'GET') {
        try {
          await env.DB.prepare(`
            CREATE TABLE IF NOT EXISTS app_content (
              key TEXT PRIMARY KEY,
              value TEXT NOT NULL,
              updated_at INTEGER NOT NULL
            )
          `).run();

          const row = await env.DB.prepare('SELECT value FROM app_content WHERE key = ?').bind('home_data').first<{ value: string }>();
          if (row && row.value) {
            return json(JSON.parse(row.value));
          }
          return json({
            featuredServer: {
              name: "KS Network · Выживание",
              ip: "play.kslauncher.ru",
              desc: "Официальный сервер KS Network. Версия 1.20.4+"
            },
            news: [
              {
                id: "news-1",
                title: "Глобальный вайп и старт нового сезона!",
                badge: "🔥 НОВОСТЬ ДНЯ",
                desc: "Новая генерация мира, ускоренная прогрузка чанков, автозагрузка модов и обновлённые клановые войны.",
                tags: ["🚀 Все ядра CPU активны", "⚡ Без лагов при создании мира"],
                date: "24 Ноября 2026",
                isFeatured: true
              }
            ]
          });
        } catch (e: any) {
          return json({ error: e.message }, 500);
        }
      }

      if (url.pathname === '/v1/content/home' && request.method === 'POST') {
        const admin = await authenticateAdmin(request, env);
        if (!admin) return json({ error: 'Доступ запрещён: требуется токен администратора' }, 401);
        try {
          const body = await request.json<any>();
          if (!body || typeof body !== 'object' || Array.isArray(body)) {
            return json({ error: 'Некорректное тело запроса' }, 400);
          }
          if (body.news !== undefined && (!Array.isArray(body.news) || body.news.length > 50)) {
            return json({ error: 'Некорректный список новостей' }, 400);
          }
          const now = Date.now();
          await env.DB.prepare(`
            CREATE TABLE IF NOT EXISTS app_content (
              key TEXT PRIMARY KEY,
              value TEXT NOT NULL,
              updated_at INTEGER NOT NULL
            )
          `).run();

          await env.DB.prepare(`
            INSERT INTO app_content (key, value, updated_at)
            VALUES ('home_data', ?, ?)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value, updated_at = excluded.updated_at
          `).bind(JSON.stringify(body), now).run();

          return json({ success: true, updated_at: now });
        } catch (e: any) {
          return json({ error: e.message }, 500);
        }
      }

const KS_SUPPORT_PROMPT = `Ты — официальный AI-помощник поддержки KS Launcher (лаунчер Minecraft для Windows). Отвечай кратко, дружелюбно и по делу на русском языке (до 1500 символов).
База знаний KS Launcher:
1. Загрузчики: Vanilla, Fabric, Forge, NeoForge, Quilt. Vanilla всегда запускает чистый Minecraft без модов.
2. Краши и ошибки модов: нажать «Починить сборку» на главной или в Библиотеке; проверить Java в Настройках (1.17-1.20.4 -> Java 17; 1.20.5+ -> Java 21; 1.16.5 и ниже -> Java 8).
3. Скины: KS System (PNG 64x64/64x32 во вкладке Аккаунты), Microsoft, Ely.by.
4. KS Friends (вкладка «Друзья»): ID формата KS-XXXXXXXX, коды приглашений KSINV:..., любые аккаунты могут играть вместе.
5. Локальные серверы (вкладка «Серверы»): Vanilla, Paper, Fabric; ОЗУ 2-8 ГБ, живая консоль, авто-проброс порта UPnP (или вручную порт 25565 TCP / Radmin VPN).
6. FPS: пауза фоновых эффектов лаунчера в игре, High-приоритет, многопоточная прогрузка чанков. Рекомендуется 4-6 ГБ ОЗУ.
7. Сайты: https://kslauncher.pages.dev/ и зеркало https://k1nexis.github.io/KSLauncher/.`;

function hexToBytes(hex: string): Uint8Array {
  const clean = hex.trim();
  const bytes = new Uint8Array(clean.length / 2);
  for (let i = 0; i < bytes.length; i++) bytes[i] = parseInt(clean.slice(i * 2, i * 2 + 2), 16);
  return bytes;
}

async function verifyDiscordSignature(publicKeyHex: string, signatureHex: string, timestamp: string, rawBody: string): Promise<boolean> {
  try {
    const key = await crypto.subtle.importKey('raw', hexToBytes(publicKeyHex.trim()), { name: 'Ed25519' }, false, ['verify']);
    return await crypto.subtle.verify('Ed25519', key, hexToBytes(signatureHex.trim()), enc.encode(timestamp + rawBody));
  } catch {
    return false;
  }
}

async function askKsSupportAi(env: Env, question: string): Promise<string> {
  if (env.GROQ_API_KEY) {
    try {
      const r = await fetch('https://api.groq.com/openai/v1/chat/completions', {
        method: 'POST',
        headers: { authorization: `Bearer ${env.GROQ_API_KEY}`, 'content-type': 'application/json' },
        body: JSON.stringify({ model: 'llama-3.3-70b-versatile', messages: [{ role: 'system', content: KS_SUPPORT_PROMPT }, { role: 'user', content: question }], max_tokens: 600, temperature: 0.4 })
      });
      if (r.ok) { const d: any = await r.json(); const txt = d?.choices?.[0]?.message?.content; if (txt) return txt.slice(0, 1900); }
    } catch {}
  }
  if (env.OPENROUTER_API_KEY) {
    try {
      const r = await fetch('https://openrouter.ai/api/v1/chat/completions', {
        method: 'POST',
        headers: { authorization: `Bearer ${env.OPENROUTER_API_KEY}`, 'content-type': 'application/json' },
        body: JSON.stringify({ model: 'meta-llama/llama-3.3-70b-instruct:free', messages: [{ role: 'system', content: KS_SUPPORT_PROMPT }, { role: 'user', content: question }] })
      });
      if (r.ok) { const d: any = await r.json(); const txt = d?.choices?.[0]?.message?.content; if (txt) return txt.slice(0, 1900); }
    } catch {}
  }
  if (env.GEMINI_API_KEY) {
    try {
      const r = await fetch(`https://generativelanguage.googleapis.com/v1beta/models/gemini-2.5-flash:generateContent?key=${env.GEMINI_API_KEY}`, {
        method: 'POST',
        headers: { 'content-type': 'application/json' },
        body: JSON.stringify({ system_instruction: { parts: [{ text: KS_SUPPORT_PROMPT }] }, contents: [{ parts: [{ text: question }] }] })
      });
      if (r.ok) { const d: any = await r.json(); const txt = d?.candidates?.[0]?.content?.parts?.[0]?.text; if (txt) return txt.slice(0, 1900); }
    } catch {}
  }
  return 'Опишите проблему подробнее (версия Minecraft, загрузчик, ошибка) или нажмите «Починить сборку» в лаунчере. Если не поможет — позовите @Модератор.';
}

      if (url.pathname === '/v1/discord' && request.method === 'POST') {
        if (!env.DISCORD_PUBLIC_KEY) return json({ error: 'DISCORD_PUBLIC_KEY не настроен' }, 500);
        const sig = request.headers.get('x-signature-ed25519') || '';
        const ts = request.headers.get('x-signature-timestamp') || '';
        const rawBody = await request.text();
        if (!sig || !ts || !(await verifyDiscordSignature(env.DISCORD_PUBLIC_KEY, sig, ts, rawBody))) {
          return new Response('Invalid request signature', { status: 401 });
        }
        const interaction = JSON.parse(rawBody);
        if (interaction.type === 1) return json({ type: 1 });
        if (interaction.type === 2) {
          const question = String(interaction.data?.options?.[0]?.value || 'Как пользоваться KS Launcher?').slice(0, 1000);
          ctx.waitUntil((async () => {
            const answer = await askKsSupportAi(env, question);
            await fetch(`https://discord.com/api/v10/webhooks/${interaction.application_id}/${interaction.token}/messages/@original`, {
              method: 'PATCH',
              headers: {
                'content-type': 'application/json',
                'user-agent': 'KSLauncherBot (https://kslauncher.pages.dev, 1.0)'
              },
              body: JSON.stringify({ content: `**Вопрос:** ${question}\n\n${answer}`.slice(0, 1950) })
            });
          })());
          return json({ type: 5 });
        }
        return json({ error: 'Unsupported interaction type' }, 400);
      }

      if (url.pathname === '/v1/friends/sync' && request.method === 'POST') {
        await ensureFriendsTables(env);
        const body = await request.json().catch(() => ({})) as {
          friendId?: unknown;
          username?: unknown;
          accountSystem?: unknown;
          presence?: {
            isOnline?: boolean;
            isPlaying?: boolean;
            serverName?: string | null;
            serverIp?: string | null;
            serverPort?: number;
            gameVersion?: string | null;
            loader?: string | null;
            mods?: unknown[];
            modpack?: unknown;
            isLocalHostedServer?: boolean;
          };
          friendIds?: unknown;
        };

        const myId = normalizeFriendId(body.friendId);
        if (!myId) return json({ error: 'Некорректный Friend ID' }, 400);

        const now = Date.now();
        const username = typeof body.username === 'string' && body.username.trim()
          ? body.username.trim().slice(0, 32)
          : `Игрок ${myId.slice(3)}`;
        const accountSystem = typeof body.accountSystem === 'string' && body.accountSystem.trim()
          ? body.accountSystem.trim().slice(0, 24)
          : 'Offline';
        const p = body.presence || {};
        const isOnline = p.isOnline === false ? 0 : 1;
        const isPlaying = isOnline && p.isPlaying ? 1 : 0;
        const serverName = typeof p.serverName === 'string' && p.serverName.trim() ? p.serverName.trim().slice(0, 80) : null;
        const serverIp = typeof p.serverIp === 'string' && p.serverIp.trim() ? p.serverIp.trim().slice(0, 128) : null;
        const serverPort = typeof p.serverPort === 'number' && p.serverPort >= 1 && p.serverPort <= 65535 ? Math.floor(p.serverPort) : 25565;
        const gameVersion = typeof p.gameVersion === 'string' && p.gameVersion.trim() ? p.gameVersion.trim().slice(0, 32) : null;
        const loader = typeof p.loader === 'string' && p.loader.trim() ? p.loader.trim().slice(0, 24) : 'vanilla';
        const modsJson = Array.isArray(p.mods) && p.mods.length > 0 ? JSON.stringify(p.mods.slice(0, 200)).slice(0, 32_000) : null;
        const modpackJson = p.modpack && typeof p.modpack === 'object' ? JSON.stringify(p.modpack).slice(0, 4096) : null;
        const isLocalServer = p.isLocalHostedServer ? 1 : 0;

        await env.DB.prepare(`
          INSERT INTO friend_profiles (
            friend_id, username, account_system, is_online, is_playing,
            server_name, server_ip, server_port, game_version, loader,
            mods_json, modpack_json, is_local_server, last_seen_at
          ) VALUES (?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?, ?)
          ON CONFLICT(friend_id) DO UPDATE SET
            username = excluded.username,
            account_system = excluded.account_system,
            is_online = excluded.is_online,
            is_playing = excluded.is_playing,
            server_name = excluded.server_name,
            server_ip = excluded.server_ip,
            server_port = excluded.server_port,
            game_version = excluded.game_version,
            loader = excluded.loader,
            mods_json = excluded.mods_json,
            modpack_json = excluded.modpack_json,
            is_local_server = excluded.is_local_server,
            last_seen_at = excluded.last_seen_at
        `).bind(
          myId, username, accountSystem, isOnline, isPlaying,
          serverName, serverIp, serverPort, gameVersion, loader,
          modsJson, modpackJson, isLocalServer, now
        ).run();

        const { friends, incomingRequests, outgoingRequests } = await fetchFriendLists(env, myId, now);

        const invitesRes = await env.DB.prepare(
          'SELECT id, invite_json FROM friend_invites WHERE to_friend_id = ? AND expires_at > ? ORDER BY created_at DESC LIMIT 20'
        ).bind(myId, now).all<{ id: string; invite_json: string }>();
        const inviteRows = invitesRes.results || [];
        const invites: unknown[] = [];
        if (inviteRows.length > 0) {
          for (const row of inviteRows) {
            try { invites.push(JSON.parse(row.invite_json)); } catch {}
          }
          const invPlaceholders = inviteRows.map(() => '?').join(',');
          await env.DB.prepare(`DELETE FROM friend_invites WHERE id IN (${invPlaceholders})`).bind(...inviteRows.map(r => r.id)).run();
        }

        return json({ ok: true, serverTime: now, friends, incomingRequests, outgoingRequests, invites });
      }

      if (url.pathname === '/v1/friends/request' && request.method === 'POST') {
        await ensureFriendsTables(env);
        const body = await request.json().catch(() => ({})) as { fromFriendId?: unknown; targetFriendId?: unknown };
        const fromId = normalizeFriendId(body.fromFriendId);
        const toId = normalizeFriendId(body.targetFriendId);
        if (!fromId || !toId) return json({ error: 'Некорректный Friend ID' }, 400);
        if (fromId === toId) return json({ error: 'Нельзя добавить собственный KS Friend ID в друзья.' }, 400);

        const now = Date.now();
        const profiles = await env.DB.prepare(
          'SELECT friend_id FROM friend_profiles WHERE friend_id IN (?, ?)'
        ).bind(fromId, toId).all<{ friend_id: string }>();
        if ((profiles.results || []).length !== 2)
          return json({ error: 'Один из игроков ещё не подключился к KS Friends.' }, 404);
        const existingFriend = await env.DB.prepare(
          'SELECT 1 FROM friendships WHERE owner_id = ? AND friend_id = ?'
        ).bind(fromId, toId).first();
        if (existingFriend) {
          return json({ error: 'Этот игрок уже находится у вас в друзьях.' }, 409);
        }

        const reverseReq = await env.DB.prepare(
          "SELECT id FROM friend_requests WHERE from_friend_id = ? AND to_friend_id = ? AND status = 'pending'"
        ).bind(toId, fromId).first<{ id: string }>();

        if (reverseReq) {
          await env.DB.prepare('DELETE FROM friend_requests WHERE (from_friend_id = ? AND to_friend_id = ?) OR (from_friend_id = ? AND to_friend_id = ?)')
            .bind(fromId, toId, toId, fromId).run();
          await env.DB.prepare('INSERT OR IGNORE INTO friendships (owner_id, friend_id, created_at) VALUES (?, ?, ?), (?, ?, ?)')
            .bind(fromId, toId, now, toId, fromId, now).run();
          const lists = await fetchFriendLists(env, fromId, now);
          return json({ ok: true, status: 'accepted', ...lists });
        }

        const existingReq = await env.DB.prepare(
          "SELECT id FROM friend_requests WHERE from_friend_id = ? AND to_friend_id = ? AND status = 'pending'"
        ).bind(fromId, toId).first<{ id: string }>();
        if (existingReq) {
          return json({ error: 'Вы уже отправили запрос этому игроку.' }, 409);
        }

        await env.DB.prepare(
          "INSERT INTO friend_requests (id, from_friend_id, to_friend_id, status, created_at) VALUES (?, ?, ?, 'pending', ?)"
        ).bind(randomId().slice(0, 12), fromId, toId, now).run();
        const lists = await fetchFriendLists(env, fromId, now);
        return json({ ok: true, status: 'sent', ...lists });
      }

      if (url.pathname === '/v1/friends/requests/respond' && request.method === 'POST') {
        await ensureFriendsTables(env);
        const body = await request.json().catch(() => ({})) as { myFriendId?: unknown; fromFriendId?: unknown; action?: unknown };
        const myId = normalizeFriendId(body.myFriendId);
        const fromId = normalizeFriendId(body.fromFriendId);
        const action = body.action === 'accept' ? 'accept' : (body.action === 'decline' ? 'decline' : null);
        if (!myId || !fromId || !action) return json({ error: 'Некорректные параметры запроса' }, 400);

        const now = Date.now();
        const pending = await env.DB.prepare(
          "SELECT id FROM friend_requests WHERE from_friend_id = ? AND to_friend_id = ? AND status = 'pending'"
        ).bind(fromId, myId).first<{ id: string }>();
        if (!pending) return json({ error: 'Входящий запрос уже обработан или не существует.' }, 404);
        await env.DB.prepare('DELETE FROM friend_requests WHERE id = ?').bind(pending.id).run();

        if (action === 'accept') {
          await env.DB.prepare('INSERT OR IGNORE INTO friendships (owner_id, friend_id, created_at) VALUES (?, ?, ?), (?, ?, ?)')
            .bind(myId, fromId, now, fromId, myId, now).run();
        }

        const lists = await fetchFriendLists(env, myId, now);
        return json({ ok: true, action, ...lists });
      }

      if (url.pathname === '/v1/friends/requests/cancel' && request.method === 'POST') {
        await ensureFriendsTables(env);
        const body = await request.json().catch(() => ({})) as { myFriendId?: unknown; toFriendId?: unknown };
        const myId = normalizeFriendId(body.myFriendId);
        const toId = normalizeFriendId(body.toFriendId);
        if (!myId || !toId) return json({ error: 'Некорректные параметры запроса' }, 400);

        await env.DB.prepare('DELETE FROM friend_requests WHERE from_friend_id = ? AND to_friend_id = ?').bind(myId, toId).run();
        const lists = await fetchFriendLists(env, myId, Date.now());
        return json({ ok: true, ...lists });
      }

      if (url.pathname === '/v1/friends/remove' && request.method === 'POST') {
        await ensureFriendsTables(env);
        const body = await request.json().catch(() => ({})) as { myFriendId?: unknown; targetFriendId?: unknown };
        const myId = normalizeFriendId(body.myFriendId);
        const targetId = normalizeFriendId(body.targetFriendId);
        if (!myId || !targetId) return json({ error: 'Некорректные параметры запроса' }, 400);

        await env.DB.prepare('DELETE FROM friendships WHERE (owner_id = ? AND friend_id = ?) OR (owner_id = ? AND friend_id = ?)')
          .bind(myId, targetId, targetId, myId).run();
        const lists = await fetchFriendLists(env, myId, Date.now());
        return json({ ok: true, ...lists });
      }

      if (url.pathname === '/v1/friends/lookup' && request.method === 'GET') {
        await ensureFriendsTables(env);
        const q = (url.searchParams.get('q') || '').trim();
        if (!q) return json({ error: 'Укажите ник или KS-ID' }, 400);
        const now = Date.now();
        const byId = normalizeFriendId(q);
        if (byId) {
          const row = await env.DB.prepare(
            'SELECT friend_id, username, account_system, is_online, is_playing, server_name, server_ip, server_port, game_version, loader, mods_json, modpack_json, is_local_server, last_seen_at FROM friend_profiles WHERE friend_id = ?'
          ).bind(byId).first<FriendProfileRow>();
          return json({ matches: row ? [mapFriendRow(row, now)] : [] });
        }
        const rows = await env.DB.prepare(
          'SELECT friend_id, username, account_system, is_online, is_playing, server_name, server_ip, server_port, game_version, loader, mods_json, modpack_json, is_local_server, last_seen_at FROM friend_profiles WHERE username = ? COLLATE NOCASE ORDER BY is_online DESC, last_seen_at DESC LIMIT 5'
        ).bind(q.slice(0, 32)).all<FriendProfileRow>();
        return json({ matches: (rows.results || []).map(r => mapFriendRow(r, now)) });
      }

      if (url.pathname === '/v1/friends/invite' && request.method === 'POST') {
        await ensureFriendsTables(env);
        const body = await request.json().catch(() => ({})) as { toFriendId?: unknown; invite?: any };
        const toId = normalizeFriendId(body.toFriendId);
        const invite = body.invite;
        const fromId = normalizeFriendId(invite?.FromFriendId ?? invite?.fromFriendId);
        if (!toId || !fromId || !invite || typeof invite !== 'object') {
          return json({ error: 'Некорректные данные приглашения' }, 400);
        }
        const friendship = await env.DB.prepare(
          'SELECT 1 FROM friendships WHERE owner_id = ? AND friend_id = ?'
        ).bind(fromId, toId).first();
        if (!friendship) return json({ error: 'Приглашать можно только подтверждённых друзей.' }, 403);
        const id = typeof invite.Id === 'string' && invite.Id ? invite.Id.slice(0, 32) : randomId().slice(0, 12);
        const fromUsername = String(invite.FromUsername ?? invite.fromUsername ?? 'Player').slice(0, 32);
        const fromSystem = String(invite.FromAccountSystem ?? invite.fromAccountSystem ?? 'Offline').slice(0, 24);
        const now = Date.now();
        await env.DB.prepare(
          'INSERT INTO friend_invites (id, to_friend_id, from_friend_id, from_username, from_account_system, invite_json, created_at, expires_at) VALUES (?, ?, ?, ?, ?, ?, ?, ?)'
        ).bind(id, toId, fromId, fromUsername, fromSystem, JSON.stringify(invite).slice(0, 32_000), now, now + 10 * 60_000).run();
        return json({ ok: true, id });
      }

      if (url.pathname === '/v1/friends/offline' && request.method === 'POST') {
        await ensureFriendsTables(env);
        const body = await request.json().catch(() => ({})) as { friendId?: unknown };
        const myId = normalizeFriendId(body.friendId);
        if (!myId) return json({ error: 'Некорректный Friend ID' }, 400);
        await env.DB.prepare('UPDATE friend_profiles SET is_online = 0, is_playing = 0 WHERE friend_id = ?').bind(myId).run();
        return json({ ok: true });
      }

      return json({error:'Маршрут не найден'},404);
    };
    try {
      const response=await route(); const merged=new Headers(response.headers); for(const [k,v] of Object.entries(headers)) merged.set(k,v);
      return new Response(response.body,{status:response.status,headers:merged});
    } catch (err: any) {
      return json({error: err?.message || 'Внутренняя ошибка сервера'}, 500);
    }
  },
  async scheduled(controller: ScheduledController, env: Env, ctx: ExecutionContext): Promise<void> {
    ctx.waitUntil(cleanupExpired(env));
  }
} satisfies ExportedHandler<Env>;
