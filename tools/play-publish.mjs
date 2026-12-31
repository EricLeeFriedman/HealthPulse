// Uploads an app bundle to a Google Play testing track with the Play Developer API.
// Usage: ACCESS_TOKEN=... node tools/play-publish.mjs <bundle.aab> <release name>
import { readFile } from 'node:fs/promises';
import { pathToFileURL } from 'node:url';

const PACKAGE = 'com.ericfriedman.healthpulse';
const TRACK = 'internal';

export async function publish({ bundle, name, token, status, base = 'https://androidpublisher.googleapis.com' }) {
  const app = `androidpublisher/v3/applications/${PACKAGE}/edits`;
  const call = async (step, method, path, body, type = 'application/json') => {
    const res = await fetch(`${base}/${path}`, {
      method,
      headers: { authorization: `Bearer ${token}`, ...(body ? { 'content-type': type } : {}) },
      body,
    });
    const text = await res.text();
    if (!res.ok) {
      let message = text;
      try { message = JSON.parse(text).error.message; } catch { /* not JSON */ }
      throw Object.assign(new Error(`${step} failed (${res.status}): ${message}`), { step });
    }
    return text ? JSON.parse(text) : {};
  };

  const { id } = await call('Opening an edit', 'POST', app, '{}');
  const { versionCode } = await call('Uploading the bundle', 'POST',
    `upload/${app}/${id}/bundles?uploadType=media`, bundle, 'application/octet-stream');
  await call('Updating the track', 'PUT', `${app}/${id}/tracks/${TRACK}`, JSON.stringify({
    track: TRACK,
    releases: [{ name, status, versionCodes: [String(versionCode)] }],
  }));
  // Nothing changes on Play until this commit. After a rejected review, Play only takes
  // commits that leave the app's pending changes unsent, and refuses that flag otherwise.
  const commit = (query = '') => call('Committing the release', 'POST', `${app}/${id}:commit${query}`);
  try {
    await commit('?changesNotSentForReview=true');
  } catch (error) {
    if (!/changesNotSentForReview must not be set/i.test(error.message)) throw error;
    await commit();
  }
  return versionCode;
}

// Until an app passes its first Play review it is a "draft app", and the API only
// accepts draft releases for it. Play reports that at commit, sometimes only as
// an internal error.
export async function publishOrDraft(options) {
  try {
    return { versionCode: await publish({ ...options, status: 'completed' }), status: 'completed' };
  } catch (error) {
    if (error.step !== 'Committing the release' || !/draft app|internal error/i.test(error.message)) throw error;
    console.log(`${error.message}\nTrying again as a draft release.`);
    return { versionCode: await publish({ ...options, status: 'draft' }), status: 'draft' };
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const [file, name] = process.argv.slice(2);
  try {
    const { versionCode, status } = await publishOrDraft({
      bundle: await readFile(file), name, token: process.env.ACCESS_TOKEN,
    });
    console.log(status === 'completed'
      ? `::notice::Build ${versionCode} is live on the ${TRACK} testing track.`
      : `::warning::Build ${versionCode} is on Play as a draft, because Health Pulse hasn't passed its first Play review. Open Internal testing in Play Console and roll it out there.`);
  } catch (error) {
    console.log(`::error::${error.message}`);
    process.exit(1);
  }
}
