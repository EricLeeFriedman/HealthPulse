import assert from "node:assert/strict";
import { createHash } from "node:crypto";
import { DatabaseSync } from "node:sqlite";
import { beforeEach, test } from "node:test";
import worker, { LogServer, allowedRedirect } from "../src/worker.js";

const KEY = "abcd-efgh-jkmn-pqrs-tuvw";
const ORIGIN = "https://log.example.workers.dev";
const RELAY = "https://oauth-redirect.googleusercontent.com/r/user_bound_custom-mcp-123-log_example";
const VERIFIER = "v".repeat(50);
const CHALLENGE = createHash("sha256").update(VERIFIER).digest("base64url");

let db, server, clock;

/** Stands in for the Durable Object's SQLite storage. */
function start(key = KEY) {
  const sql = {
    exec(query, ...values) {
      const statement = db.prepare(query);
      const rows = statement.columns().length ? statement.all(...values) : (statement.run(...values), []);
      return { toArray: () => rows };
    },
  };
  server = new LogServer({ storage: { sql } }, { LOG_KEY: key });
  server.now = () => clock;
}

beforeEach(() => {
  db = new DatabaseSync(":memory:");
  clock = Date.parse("2026-12-25T18:00:00Z");
  start();
});

const send = (path, init) => {
  const env = { LOG: { idFromName: (name) => name, get: () => server } };
  return worker.fetch(new Request(ORIGIN + path, init), env);
};
const form = (path, fields) => send(path, { method: "POST", body: new URLSearchParams(fields) });
const request = { response_type: "code", client_id: "c1", redirect_uri: RELAY, code_challenge: CHALLENGE, code_challenge_method: "S256", state: "s&1" };

async function getCode(fields = request) {
  const html = await (await form("/authorize", { ...fields, key: KEY })).text();
  const url = /content="0;url=([^"]+)"/.exec(html)[1].replaceAll("&amp;", "&");
  return new URL(url);
}
const exchange = (code, extra = {}) =>
  form("/token", { grant_type: "authorization_code", code, redirect_uri: RELAY, client_id: "c1", code_verifier: VERIFIER, ...extra });
const connect = async () => (await exchange((await getCode()).searchParams.get("code"))).json();
const rpc = (token, method, params, id = 1) =>
  send("/mcp", { method: "POST", headers: { Authorization: `Bearer ${token}` }, body: JSON.stringify({ jsonrpc: "2.0", id, method, params }) });
const call = async (token, name, args) => (await (await rpc(token, "tools/call", { name, arguments: args })).json()).result;
const log = (token, items) => call(token, "log_food_and_drinks", { items });
const ALL = "?kinds=food,water,caffeine,alcohol,caffeine_alcohol,drink,preventatives,jublia";
const app = (path = "/entries", init = {}, key = KEY) => send(path, { ...init, headers: { Authorization: `Bearer ${key}` } });
const waiting = async (query = ALL) => (await (await app(`/entries${query}`)).json()).entries;

test("Gemini connects, logs a meal in one call, and the app collects it once", async () => {
  const { access_token: token } = await connect();
  const init = await (await rpc(token, "initialize", { protocolVersion: "2025-06-18" })).json();
  assert.equal(init.result.protocolVersion, "2025-06-18");
  assert.equal((await send("/mcp", { method: "POST", headers: { Authorization: `Bearer ${token}` }, body: '{"jsonrpc":"2.0","method":"notifications/initialized"}' })).status, 202);
  const tools = await (await rpc(token, "tools/list")).json();
  assert.deepEqual(tools.result.tools.map((t) => t.name), ["log_food_and_drinks", "log_preventatives", "log_jublia"]);

  const result = await log(token, [
    { type: "food", name: " egg ", count: 2, time: "8:05" },
    { type: "drink", name: "americano", has_caffeine: true, has_alcohol: false },
    { type: "water", water_ounces: "16", date: "2026-12-24" },
  ]);
  assert.ok(!result.isError);
  assert.match(result.content[0].text, /2 × egg at 08:05; americano \(caffeine\); 16 oz of water on 2026-12-24/);

  const entries = await waiting();
  assert.deepEqual(entries.map(({ id, ...rest }) => rest), [
    { kind: "food", text: "egg", amount: 2, date: null, time: "08:05", loggedAt: "2026-12-25T18:00:00.000Z" },
    { kind: "caffeine", text: "americano", amount: 1, date: null, time: null, loggedAt: "2026-12-25T18:00:00.000Z" },
    { kind: "water", text: null, amount: 16, date: "2026-12-24", time: null, loggedAt: "2026-12-25T18:00:00.000Z" },
  ]);
  await app("/entries/collected", { method: "POST", body: JSON.stringify({ ids: entries.slice(0, 2).map((e) => e.id) }) });
  assert.deepEqual((await waiting()).map((e) => e.kind), ["water"]);
});

test("one bad entry saves nothing and says which", async () => {
  const { access_token: token } = await connect();
  for (const bad of [
    {}, null, { type: "snack", name: "egg" }, { type: "food", name: "  " }, { type: "food", name: "x".repeat(501) },
    { type: "food", name: "egg", count: 0 }, { type: "food", name: "egg", date: "2026-02-30" }, { type: "water" },
    { type: "water", water_ounces: 401 }, { type: "water", water_ounces: "lots" }, { type: "drink", name: "latte" },
    { type: "drink", name: "latte", has_caffeine: true }, { type: "drink", has_caffeine: true, has_alcohol: false },
    { type: "drink", name: "latte", has_caffeine: true, has_alcohol: false, count: 21 },
    { type: "drink", name: "latte", has_caffeine: true, has_alcohol: false, time: "25:00" },
  ]) {
    const result = await log(token, [{ type: "food", name: "toast" }, bad]);
    assert.ok(result.isError, JSON.stringify(bad));
    assert.match(result.content[0].text, /Nothing was saved. Item 2/);
  }
  assert.ok((await log(token, [])).isError);
  assert.equal((await waiting()).length, 0);
});

test("drinks sort themselves into caffeine, alcohol, both or neither", async () => {
  const { access_token: token } = await connect();
  const drink = (name, has_caffeine, has_alcohol) => ({ type: "drink", name, has_caffeine, has_alcohol });
  await log(token, [drink("latte", true, false), drink("beer", "false", "true"), drink("espresso martini", true, true), drink("decaf", false, false)]);
  assert.deepEqual((await waiting()).map((e) => [e.kind, e.text]),
    [["caffeine", "latte"], ["alcohol", "beer"], ["caffeine_alcohol", "espresso martini"], ["drink", "decaf"]]);
});

test("preventatives and Jublia are one short call each", async () => {
  const { access_token: token } = await connect();
  assert.match((await call(token, "log_preventatives")).content[0].text, /all 4 preventatives taken/);
  assert.match((await call(token, "log_preventatives", { taken: ["magnesium", "coq10"], date: "2026-12-24" })).content[0].text, /CoQ10, magnesium taken on 2026-12-24/);
  assert.match((await call(token, "log_jublia", {})).content[0].text, /Jublia applied/);
  assert.ok((await call(token, "log_preventatives", { taken: ["iron"] })).isError);
  assert.ok((await call(token, "log_jublia", { date: "yesterday" })).isError);
  assert.deepEqual((await waiting()).map((e) => [e.kind, e.text, e.date]), [
    ["preventatives", "riboflavin,b_complex,coq10,magnesium", null], ["preventatives", "coq10,magnesium", "2026-12-24"], ["jublia", null, null],
  ]);
});

test("the first version's action still works, and its app isn't handed kinds it would drop", async () => {
  const { access_token: token } = await connect();
  const old = await call(token, "log_entries", { entries: [{ food: "egg" }, { caffeine_cups: 1, time: "09:00" }, { water_ounces: 8 }] });
  assert.match(old.content[0].text, /egg; 1 caffeinated drink at 09:00; 8 oz of water/);
  assert.ok((await call(token, "log_entries", { entries: [{ food: "egg", water_ounces: 8 }] })).isError);
  await call(token, "log_jublia", {});
  assert.deepEqual((await waiting("")).map((e) => e.kind), ["food", "caffeine", "water"]);
  assert.deepEqual((await waiting("?kinds=jublia")).map((e) => e.kind), ["jublia"]);
});

test("Gemini is told when no phone is picking entries up", async () => {
  const { access_token: token } = await connect();
  const said = async () => (await call(token, "log_jublia", {})).content[0].text;
  await app("/entries", {}, "wrong-key-wrong-key");
  assert.match(await said(), /no phone is connected/);
  await waiting();
  assert.match(await said(), /next time it's opened/);
  clock += 3 * 86_400_000;
  // Gemini's own access lasts a day, so connect again.
  const later = (await connect()).access_token;
  assert.match((await call(later, "log_jublia", {})).content[0].text, /hasn't picked up entries for 3 days/);
});

test("nothing works without the key or a token", async () => {
  for (const method of ["HEAD", "GET", "POST"]) {
    const response = await send("/mcp", { method });
    assert.equal(response.status, 401);
    assert.match(response.headers.get("WWW-Authenticate"), /resource_metadata="https:\/\/log\.example\.workers\.dev\/\.well-known\/oauth-protected-resource\/mcp"/);
  }
  assert.equal((await rpc("made-up", "tools/list")).status, 401);
  assert.equal((await rpc(KEY, "tools/list")).status, 401);
  assert.equal((await send("/entries")).status, 401);
  assert.equal((await app("/entries", {}, "wrong-key-wrong-key")).status, 401);
  assert.equal((await app("/entries/collected", { method: "POST", body: '{"ids":[]}' }, "nope")).status, 401);
  // Gemini's tokens can add entries but not read them.
  const { access_token, refresh_token } = await connect();
  assert.equal((await app("/entries", {}, access_token)).status, 401);
  assert.equal((await rpc(refresh_token, "tools/list")).status, 401);
});

test("the approval page needs the key and escapes what it echoes", async () => {
  const wrong = await form("/authorize", { ...request, key: "wrong" });
  assert.equal(wrong.status, 403);
  assert.doesNotMatch(await wrong.text(), /code=/);

  const shown = await send(`/authorize?${new URLSearchParams({ ...request, state: '"><script>x</script>' })}`);
  const html = await shown.text();
  assert.equal(shown.status, 200);
  assert.doesNotMatch(html, /<script>/);
  assert.doesNotMatch(shown.headers.get("Content-Security-Policy"), /form-action/);
  assert.equal(shown.headers.get("X-Frame-Options"), "DENY");
  const back = await getCode();
  assert.equal(back.searchParams.get("state"), "s&1");
  assert.ok(back.href.startsWith(RELAY));
});

test("codes only go to Google's relay", async () => {
  assert.ok(allowedRedirect(RELAY));
  for (const uri of [
    "https://evil.example/r/x", "http://oauth-redirect.googleusercontent.com/r/x", "https://oauth-redirect.googleusercontent.com/",
    "https://oauth-redirect.googleusercontent.com.evil.example/r/x", "https://oauth-redirect.googleusercontent.com@evil.example/r/x",
    "https://script.googleusercontent.com/r/x", "javascript:alert(1)", "",
  ]) {
    assert.ok(!allowedRedirect(uri), uri);
    assert.equal((await form("/authorize", { ...request, redirect_uri: uri, key: KEY })).status, 400, uri);
  }
});

test("registration accepts Gemini's six callbacks and keeps the real ones", async () => {
  const redirect_uris = ["", "-test", "-sandbox"].flatMap((kind) =>
    ["r", "a"].map((path) => `https://oauth-redirect${kind}.googleusercontent.com/${path}/user_bound_custom-mcp-1`));
  const register = (body) => send("/register", { method: "POST", body: JSON.stringify(body) });
  const response = await register({ client_name: "Gemini", redirect_uris });
  assert.equal(response.status, 201);
  const client = await response.json();
  assert.deepEqual(client.redirect_uris, redirect_uris.slice(0, 2));
  assert.ok(client.client_id && client.client_secret);
  assert.equal((await (await register({ redirect_uris, token_endpoint_auth_method: "none" })).json()).client_secret, undefined);
  assert.equal((await register({ redirect_uris: ["https://evil.example/cb"] })).status, 400);
  assert.equal((await send("/register", { method: "POST", body: "nonsense" })).status, 400);
});

test("discovery answers at every address Gemini may try", async () => {
  for (const path of ["oauth-authorization-server", "openid-configuration", "oauth-authorization-server/mcp"]) {
    const meta = await (await send(`/.well-known/${path}`)).json();
    assert.equal(meta.registration_endpoint, `${ORIGIN}/register`);
    assert.deepEqual(meta.response_types_supported, ["code"]);
    assert.deepEqual(meta.code_challenge_methods_supported, ["S256"]);
  }
  const resource = await (await send("/.well-known/oauth-protected-resource/mcp")).json();
  assert.equal(resource.resource, `${ORIGIN}/mcp`);
});

test("a code works once, soon, and only for whoever asked for it", async () => {
  const fresh = async () => (await getCode()).searchParams.get("code");
  const code = await fresh();
  assert.equal((await exchange(code)).status, 200);
  assert.equal((await exchange(code)).status, 400);
  assert.equal((await exchange(await fresh(), { code_verifier: "w".repeat(50) })).status, 400);
  assert.equal((await exchange(await fresh(), { redirect_uri: `${RELAY}x` })).status, 400);
  assert.equal((await exchange(await fresh(), { client_id: "other" })).status, 400);
  const late = await fresh();
  clock += 6 * 60_000;
  assert.equal((await exchange(late)).status, 400);
  assert.equal((await form("/authorize", { ...request, code_challenge: "", key: KEY })).status, 400);
});

test("the connection renews itself, and ends on unlink or a new key", async () => {
  const first = await connect();
  clock += 25 * 60 * 60_000;
  assert.equal((await rpc(first.access_token, "ping")).status, 401);
  const renew = () => form("/token", { grant_type: "refresh_token", refresh_token: first.refresh_token });
  const second = await (await renew()).json();
  assert.equal(second.refresh_token, first.refresh_token);
  assert.equal((await rpc(second.access_token, "ping")).status, 200);

  start("another-key-another-key");
  assert.equal((await rpc(second.access_token, "ping")).status, 401);
  assert.equal((await renew()).status, 400);

  start();
  assert.equal((await form("/revoke", { token: second.access_token })).status, 200);
  assert.equal((await rpc(second.access_token, "ping")).status, 401);
  assert.equal((await renew()).status, 400);
});

test("without a proper key the server only offers one", async () => {
  for (const key of [undefined, "short"]) {
    server = new LogServer({ storage: { sql: server.sql } }, { LOG_KEY: key });
    const html = await (await send("/")).text();
    assert.match(html, key ? /shorter than 16/ : /can't see a/);
    assert.match(html, /<code>[a-z2-9]{4}(-[a-z2-9]{4}){5}<\/code>/);
    assert.equal((await app("/entries", {}, key ?? "")).status, 503);
    assert.equal((await send("/mcp", { method: "POST" })).status, 503);
  }
  start(` ${KEY}\n`);
  assert.doesNotMatch(await (await send("/")).text(), new RegExp(KEY));
  assert.equal((await app()).status, 200);
});

test("protocol errors are answered, not thrown", async () => {
  const { access_token: token } = await connect();
  assert.equal((await (await rpc(token, "nope")).json()).error.code, -32601);
  assert.equal((await (await rpc(token, "tools/call", { name: "nope" })).json()).error.code, -32602);
  const raw = (body) => send("/mcp", { method: "POST", headers: { Authorization: `Bearer ${token}` }, body });
  assert.equal((await raw("{")).status, 400);
  assert.equal((await raw("[]")).status, 400);
  assert.equal((await raw(`"${"x".repeat(70_000)}"`)).status, 413);
  assert.equal((await app("/mcp", {}, token)).status, 405);
  assert.equal((await send("/nowhere")).status, 404);
});
