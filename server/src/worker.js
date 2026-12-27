// HealthPulse log server. Gemini sends entries to it over MCP; the app collects them and they are then deleted here.
//
// Who can do what, all resting on one private key (the LOG_KEY secret):
//   Gemini   gets a token by OAuth after the owner types the key on /authorize. It can only add entries.
//   The app  sends the key itself to /entries. It can read waiting entries and remove collected ones.
// Tokens are stored only as hashes mixed with the key, so changing LOG_KEY cuts off everything at once.

import { FIRST_KINDS, TOOLS, EntryError, describe, parseCall } from "./entries.js";
import { approvePage, continuePage, messagePage, setupPage } from "./pages.js";

const MIN_KEY_LENGTH = 16;
const MAX_BODY = 64 * 1024;
const MINUTE = 60_000;
const DAY = 24 * 60 * MINUTE;
const CODE_LIFE = 5 * MINUTE;
const ACCESS_LIFE = DAY;
/** The app looks in every night, so a longer silence means it can't. */
const APP_SILENCE = 2 * DAY;
const REFRESH_LIFE = 365 * DAY;
const PROTOCOLS = ["2025-11-25", "2025-06-18", "2025-03-26"];
const SCOPE = "log";

export default {
  fetch(request, env) {
    // One object holds everything, so writes and reads are always in step.
    return env.LOG.get(env.LOG.idFromName("log")).fetch(request);
  },
};

const encoder = new TextEncoder();

async function sha256(text) {
  return new Uint8Array(await crypto.subtle.digest("SHA-256", encoder.encode(text)));
}
const hex = (bytes) => [...bytes].map((b) => b.toString(16).padStart(2, "0")).join("");
const base64url = (bytes) =>
  btoa(String.fromCharCode(...bytes)).replaceAll("+", "-").replaceAll("/", "_").replaceAll("=", "");
const randomToken = () => base64url(crypto.getRandomValues(new Uint8Array(32)));

/** Compares hashes, so timing says nothing about the key. */
async function same(a, b) {
  const [x, y] = [await sha256(a), await sha256(b)];
  let difference = 0;
  for (let i = 0; i < x.length; i++) difference |= x[i] ^ y[i];
  return difference === 0;
}

/** Easy to type on a phone: 24 letters and digits without look-alikes, about 118 bits. */
function suggestKey() {
  const alphabet = "abcdefghjkmnpqrstuvwxyz23456789";
  let key = "";
  while (key.replaceAll("-", "").length < 24) {
    const [byte] = crypto.getRandomValues(new Uint8Array(1));
    if (byte >= alphabet.length * 8) continue; // keeps every letter equally likely
    if (key.length % 5 === 4) key += "-";
    key += alphabet[byte % alphabet.length];
  }
  return key;
}

/** Only Google's sign-in relay may receive a code. Gemini also registers test and sandbox twins, which are left out. */
export function allowedRedirect(uri) {
  try {
    const url = new URL(uri);
    return (
      url.protocol === "https:" && url.host === "oauth-redirect.googleusercontent.com" &&
      !url.username && !url.password && !url.hash && /^\/[ra]\/.+/.test(url.pathname)
    );
  } catch {
    return false;
  }
}

const json = (body, status = 200, headers = {}) =>
  new Response(JSON.stringify(body), {
    status,
    headers: { "Content-Type": "application/json", "Cache-Control": "no-store", ...headers },
  });
const oauthError = (error, description, status = 400) => json({ error, error_description: description }, status);
const bearer = (request) => /^Bearer\s+(\S+)\s*$/i.exec(request.headers.get("Authorization") ?? "")?.[1] ?? "";

class TooLarge extends Error {}

async function readText(request) {
  if (Number(request.headers.get("Content-Length")) > MAX_BODY) throw new TooLarge();
  const text = await request.text();
  if (text.length > MAX_BODY) throw new TooLarge();
  return text;
}
const readForm = async (request) => new URLSearchParams(await readText(request));
async function readJson(request) {
  const text = await readText(request);
  try {
    return JSON.parse(text);
  } catch {
    return undefined;
  }
}

export class LogServer {
  constructor(ctx, env) {
    this.sql = ctx.storage.sql;
    // A pasted key can bring a stray space or line break along.
    this.key = (env.LOG_KEY ?? "").trim();
    this.now = () => Date.now();
    this.sql.exec(`CREATE TABLE IF NOT EXISTS entries (
      id TEXT PRIMARY KEY, kind TEXT NOT NULL, text TEXT, amount INTEGER NOT NULL,
      date TEXT, time TEXT, logged_at INTEGER NOT NULL)`);
    this.sql.exec(`CREATE TABLE IF NOT EXISTS grants (
      hash TEXT PRIMARY KEY, kind TEXT NOT NULL, family TEXT NOT NULL, expires INTEGER NOT NULL, data TEXT)`);
    this.sql.exec("CREATE TABLE IF NOT EXISTS app (id INTEGER PRIMARY KEY, seen INTEGER NOT NULL)");
  }

  async fetch(request) {
    try {
      return await this.route(request);
    } catch (error) {
      if (error instanceof TooLarge) return json({ error: "too_large" }, 413);
      console.error("Request failed", error?.stack ?? String(error));
      return json({ error: "server_error" }, 500);
    }
  }

  async route(request) {
    const url = new URL(request.url);
    const path = url.pathname.replace(/\/+$/, "") || "/";
    const get = request.method === "GET" || request.method === "HEAD";
    const post = request.method === "POST";
    const ready = this.key.length >= MIN_KEY_LENGTH;

    if (path === "/" && get)
      return ready
        ? messagePage("HealthPulse log server", "Running, and locked with your key.")
        : setupPage(suggestKey(), this.key.length > 0);
    if (!ready) return json({ error: "not_set_up", error_description: "Set the LOG_KEY secret first." }, 503);

    if (get && /^\/\.well-known\/oauth-protected-resource(\/mcp)?$/.test(path))
      return json({
        resource: `${url.origin}/mcp`,
        authorization_servers: [url.origin],
        scopes_supported: [SCOPE],
        bearer_methods_supported: ["header"],
      });
    if (get && /^\/\.well-known\/(oauth-authorization-server|openid-configuration)(\/mcp)?$/.test(path))
      return json({
        issuer: url.origin,
        authorization_endpoint: `${url.origin}/authorize`,
        token_endpoint: `${url.origin}/token`,
        registration_endpoint: `${url.origin}/register`,
        revocation_endpoint: `${url.origin}/revoke`,
        response_types_supported: ["code"],
        grant_types_supported: ["authorization_code", "refresh_token"],
        code_challenge_methods_supported: ["S256"],
        token_endpoint_auth_methods_supported: ["none", "client_secret_post", "client_secret_basic"],
        scopes_supported: [SCOPE],
      });

    if (path === "/register" && post) return this.register(request);
    if (path === "/authorize" && get) return this.showApproval(url.searchParams);
    if (path === "/authorize" && post) return this.approve(await readForm(request));
    if (path === "/token" && post) return this.token(await readForm(request));
    if (path === "/revoke" && post) return this.revoke(await readForm(request));
    if (path === "/mcp") return this.mcp(request, url);
    if (path === "/entries" && get) return this.listEntries(request);
    if (path === "/entries/collected" && post) return this.removeEntries(request);
    return json({ error: "not_found" }, 404);
  }

  // ---- OAuth -------------------------------------------------------------------------------------------------

  /**
   * Registration stores nothing: anyone can call it, and a client id proves nothing here. What protects the log is
   * the key typed on /authorize, the fixed redirect host and PKCE.
   */
  async register(request) {
    const body = await readJson(request);
    const asked = Array.isArray(body?.redirect_uris) ? body.redirect_uris : [];
    const redirects = asked.filter((uri) => typeof uri === "string" && allowedRedirect(uri));
    if (redirects.length === 0) {
      console.warn("Registration refused for hosts", asked.map(hostOf).join(", "));
      return oauthError("invalid_redirect_uri", "Only Gemini can connect to this server.");
    }
    const method = body.token_endpoint_auth_method ?? "client_secret_basic";
    const client = {
      client_id: randomToken(),
      client_id_issued_at: Math.floor(this.now() / 1000),
      redirect_uris: redirects,
      grant_types: ["authorization_code", "refresh_token"],
      response_types: ["code"],
      token_endpoint_auth_method: method,
      scope: SCOPE,
    };
    if (typeof body.client_name === "string") client.client_name = body.client_name;
    // Clients that expect a secret get one, though it isn't relied on (see above).
    if (method !== "none") Object.assign(client, { client_secret: randomToken(), client_secret_expires_at: 0 });
    return json(client, 201);
  }

  /** The parts of an authorization request that matter, or a page saying what's wrong with it. */
  checkAuthorization(params) {
    const fields = {};
    for (const name of ["response_type", "client_id", "redirect_uri", "code_challenge", "code_challenge_method", "state"])
      fields[name] = params.get(name) ?? "";
    let problem = "";
    if (!allowedRedirect(fields.redirect_uri)) {
      console.warn("Authorization refused for host", hostOf(fields.redirect_uri));
      problem = `This request would send access to "${hostOf(fields.redirect_uri)}", which isn't Gemini.`;
    } else if (fields.response_type !== "code") problem = "The request must use response_type=code.";
    else if (!fields.client_id) problem = "The request has no client id.";
    else if (fields.code_challenge_method !== "S256" || !/^[\w-]{43}$/.test(fields.code_challenge))
      problem = "The request is missing its PKCE (S256) challenge.";
    return problem ? { refusal: messagePage("Can't connect", problem, 400) } : { fields };
  }

  showApproval(params) {
    const { refusal, fields } = this.checkAuthorization(params);
    return refusal ?? approvePage(fields);
  }

  async approve(form) {
    const { refusal, fields } = this.checkAuthorization(form);
    if (refusal) return refusal;
    if (!(await same((form.get("key") ?? "").trim(), this.key))) return approvePage(fields, "That key isn't right. Try again.");
    const code = randomToken();
    await this.saveGrant(code, "code", crypto.randomUUID(), CODE_LIFE, {
      client: fields.client_id, redirect: fields.redirect_uri, challenge: fields.code_challenge,
    });
    const back = new URL(fields.redirect_uri);
    back.searchParams.set("code", code);
    if (fields.state) back.searchParams.set("state", fields.state);
    return continuePage(back.href);
  }

  async token(form) {
    this.sql.exec("DELETE FROM grants WHERE expires <= ?", this.now());
    const type = form.get("grant_type");
    if (type === "authorization_code") {
      const grant = await this.findGrant(form.get("code"), "code");
      if (!grant) return oauthError("invalid_grant", "The code is wrong, used or expired.");
      this.sql.exec("DELETE FROM grants WHERE hash = ?", grant.hash);
      const { client, redirect, challenge } = JSON.parse(grant.data);
      const verifier = form.get("code_verifier") ?? "";
      if (base64url(await sha256(verifier)) !== challenge) return oauthError("invalid_grant", "The PKCE check failed.");
      if (form.get("redirect_uri") !== redirect) return oauthError("invalid_grant", "redirect_uri doesn't match.");
      if (form.has("client_id") && form.get("client_id") !== client) return oauthError("invalid_grant", "client_id doesn't match.");
      const refresh = randomToken();
      await this.saveGrant(refresh, "refresh", grant.family, REFRESH_LIFE);
      return this.issueAccess(grant.family, refresh);
    }
    if (type === "refresh_token") {
      const refresh = form.get("refresh_token");
      const grant = await this.findGrant(refresh, "refresh");
      if (!grant) return oauthError("invalid_grant", "The refresh token is wrong or expired.");
      // Google asks for the same refresh token back with its life extended, not a new one.
      this.sql.exec("UPDATE grants SET expires = ? WHERE hash = ?", this.now() + REFRESH_LIFE, grant.hash);
      return this.issueAccess(grant.family, refresh);
    }
    return oauthError("unsupported_grant_type", "Use authorization_code or refresh_token.");
  }

  async issueAccess(family, refresh) {
    const access = randomToken();
    await this.saveGrant(access, "access", family, ACCESS_LIFE);
    return json({ access_token: access, token_type: "Bearer", expires_in: ACCESS_LIFE / 1000, refresh_token: refresh, scope: SCOPE });
  }

  /** Unlinking ends the whole connection, whichever of its tokens is sent. */
  async revoke(form) {
    const grant = await this.findGrant(form.get("token"));
    if (grant) this.sql.exec("DELETE FROM grants WHERE family = ?", grant.family);
    return json({});
  }

  hashToken = async (token) => hex(await sha256(`${this.key}:${token}`));

  async saveGrant(token, kind, family, life, data = null) {
    this.sql.exec("INSERT INTO grants (hash, kind, family, expires, data) VALUES (?, ?, ?, ?, ?)",
      await this.hashToken(token), kind, family, this.now() + life, data && JSON.stringify(data));
  }

  async findGrant(token, kind = null) {
    if (!token) return undefined;
    const [grant] = this.sql.exec("SELECT * FROM grants WHERE hash = ? AND expires > ?",
      await this.hashToken(token), this.now()).toArray();
    return grant && (kind === null || grant.kind === kind) ? grant : undefined;
  }

  // ---- MCP (Streamable HTTP, stateless) ----------------------------------------------------------------------

  async mcp(request, url) {
    if (!(await this.findGrant(bearer(request), "access")))
      return json({ error: "invalid_token" }, 401, {
        "WWW-Authenticate": `Bearer resource_metadata="${url.origin}/.well-known/oauth-protected-resource/mcp", scope="${SCOPE}"`,
      });
    // No event stream to offer; the spec's answer for that is 405.
    if (request.method !== "POST") return json({ error: "method_not_allowed" }, 405, { Allow: "POST" });

    const message = await readJson(request);
    const reply = (body, status) => json({ jsonrpc: "2.0", id: message?.id ?? null, ...body }, status);
    if (message === undefined) return reply({ error: { code: -32700, message: "Not valid JSON." } }, 400);
    if (!message || Array.isArray(message) || message.jsonrpc !== "2.0")
      return reply({ error: { code: -32600, message: "Send one JSON-RPC 2.0 message." } }, 400);
    // Notifications and responses need no answer.
    if (message.id === undefined || message.method === undefined) return new Response(null, { status: 202 });

    switch (message.method) {
      case "initialize": {
        const wanted = message.params?.protocolVersion;
        return reply({
          result: {
            protocolVersion: PROTOCOLS.includes(wanted) ? wanted : PROTOCOLS[0],
            capabilities: { tools: {} },
            serverInfo: { name: "healthpulse", title: "Health Pulse", version: "2.0.0" },
            instructions:
              "Logs to the user's own HealthPulse app (said \"Health Pulse\"): food and drinks, water, their four daily " +
              "preventatives, and Jublia.",
          },
        });
      }
      case "ping":
        return reply({ result: {} });
      case "tools/list":
        return reply({ result: { tools: TOOLS } });
      case "tools/call": {
        const result = this.log(message.params?.name, message.params?.arguments);
        return reply(result ? { result } : { error: { code: -32602, message: "Unknown tool." } });
      }
      default:
        return reply({ error: { code: -32601, message: "Method not found." } });
    }
  }

  log(name, args) {
    let rows;
    try {
      rows = parseCall(name, args);
    } catch (error) {
      if (!(error instanceof EntryError)) throw error;
      return { isError: true, content: [{ type: "text", text: `Nothing was saved. ${error.message}` }] };
    }
    if (!rows) return null;
    const now = this.now();
    // No await between these, so the object commits them together.
    for (const row of rows)
      this.sql.exec("INSERT INTO entries (id, kind, text, amount, date, time, logged_at) VALUES (?, ?, ?, ?, ?, ?, ?)",
        crypto.randomUUID(), row.kind, row.text, row.amount, row.date, row.time, now);
    return {
      content: [{ type: "text", text: `Saved to HealthPulse: ${rows.map(describe).join("; ")}. ${this.whenItShows(now)}` }],
    };
  }

  /** Says plainly when no phone is picking entries up, since the user would otherwise only see nothing arrive. */
  whenItShows(now) {
    const [app] = this.sql.exec("SELECT seen FROM app WHERE id = 1").toArray();
    if (!app)
      return "IMPORTANT, tell the user: it won't show in the app yet, because no phone is connected to the log server. " +
        "They can connect it in HealthPulse on the Health tab, under Gemini logging. Saved entries wait until then.";
    if (now - app.seen > APP_SILENCE)
      return "IMPORTANT, tell the user: the app hasn't picked up entries for " +
        `${Math.floor((now - app.seen) / DAY)} days. They should open HealthPulse and check Gemini logging on the Health tab.`;
    return "It shows in the app next time it's opened.";
  }

  // ---- The app -----------------------------------------------------------------------------------------------

  async refuseApp(request) {
    return (await same(bearer(request), this.key)) ? null : json({ error: "wrong_key" }, 401);
  }

  async listEntries(request) {
    const refusal = await this.refuseApp(request);
    if (refusal) return refusal;
    this.sql.exec("INSERT INTO app (id, seen) VALUES (1, ?) ON CONFLICT (id) DO UPDATE SET seen = excluded.seen", this.now());
    // An app that doesn't say what it understands is the first version; it would drop the newer kinds.
    const asked = new URL(request.url).searchParams.get("kinds");
    const kinds = asked ? asked.split(",").slice(0, 50) : FIRST_KINDS;
    const rows = this.sql.exec(
      `SELECT * FROM entries WHERE kind IN (${kinds.map(() => "?").join(",")}) ORDER BY logged_at, rowid LIMIT 200`, ...kinds).toArray();
    return json({
      entries: rows.map((row) => ({
        id: row.id, kind: row.kind, text: row.text, amount: row.amount, date: row.date, time: row.time,
        loggedAt: new Date(row.logged_at).toISOString(),
      })),
    });
  }

  /** The app has these safely saved, so they leave the server. */
  async removeEntries(request) {
    const refusal = await this.refuseApp(request);
    if (refusal) return refusal;
    const ids = (await readJson(request))?.ids;
    if (!Array.isArray(ids) || ids.some((id) => typeof id !== "string")) return json({ error: "ids_required" }, 400);
    for (const id of ids) this.sql.exec("DELETE FROM entries WHERE id = ?", id);
    return json({ removed: ids.length });
  }
}

function hostOf(uri) {
  try {
    return new URL(uri).host || "unknown";
  } catch {
    return "unknown";
  }
}
