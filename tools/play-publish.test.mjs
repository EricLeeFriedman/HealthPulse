import { test } from 'node:test';
import assert from 'node:assert/strict';
import { createServer } from 'node:http';
import { publishOrDraft } from './play-publish.mjs';

// A stand-in for Play. `commitError` is what it answers when a completed release is committed.
async function withPlay(commitError, run) {
  const seen = [];
  let status;
  const server = createServer(async (req, res) => {
    const chunks = [];
    for await (const chunk of req) chunks.push(chunk);
    const body = Buffer.concat(chunks).toString();
    seen.push(`${req.method} ${req.url.replace(/.*\/edits/, 'edits')}`);
    assert.equal(req.headers.authorization, 'Bearer t');
    let code = 200;
    let reply = { id: 'e1' };
    if (req.url.includes('/bundles')) {
      assert.ok(req.url.startsWith('/upload/androidpublisher/v3/'));
      assert.equal(body, 'aab');
      reply = { versionCode: 81 };
    } else if (req.url.endsWith('/tracks/internal')) {
      const [release] = JSON.parse(body).releases;
      assert.deepEqual(release.versionCodes, ['81']);
      status = release.status;
    } else if (req.url.endsWith(':commit') && commitError && status === 'completed') {
      code = 400;
      reply = { error: { message: commitError } };
    }
    res.writeHead(code, { 'content-type': 'application/json' }).end(JSON.stringify(reply));
  });
  await new Promise((done) => server.listen(0, '127.0.0.1', done));
  try {
    await run(`http://127.0.0.1:${server.address().port}`, seen);
  } finally {
    server.closeAllConnections();
    server.close();
  }
}

const options = (base) => ({ bundle: Buffer.from('aab'), name: '1.0.81', token: 't', base });

test('rolls the bundle out to internal testing', () => withPlay(null, async (base, seen) => {
  assert.deepEqual(await publishOrDraft(options(base)), { versionCode: 81, status: 'completed' });
  assert.deepEqual(seen, [
    'POST edits', 'POST edits/e1/bundles?uploadType=media', 'PUT edits/e1/tracks/internal', 'POST edits/e1:commit',
  ]);
}));

test('leaves a draft release while Play still calls the app a draft', () =>
  withPlay('Only releases with status draft may be created on draft app.', async (base) => {
    assert.deepEqual(await publishOrDraft(options(base)), { versionCode: 81, status: 'draft' });
  }));

test('reports any other refusal', () => withPlay('The caller does not have permission', async (base, seen) => {
  await assert.rejects(publishOrDraft(options(base)), /does not have permission/);
  assert.equal(seen.length, 4);
}));
