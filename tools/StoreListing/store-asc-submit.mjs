#!/usr/bin/env node
/**
 * Sends a stable release's App Store versions to App Review: the last step of the App Store leg, after
 * publish_app.yml uploaded the builds (which makes or renames each platform's version) and
 * publish_listing.yml pushed the listing to the new version.
 *
 * For each platform asked for (the iPhone's IOS, the Apple TV's TV_OS; the release uploaded each, so each must have its
 * version), in order:
 *   1. leaves the platform alone while a submission of it is waiting for or in review, or has unresolved
 *      issues: anything sent now would replace it, and its review starts again at the back of the queue
 *      (the owner's rule); a version already sent is left as it is;
 *   2. waits until this release's build (build number = the version's last part, as the heads set CFBundleVersion)
 *      has been processed (VALID), bounded by --wait-minutes;
 *   3. sets each localization's What's New from the store repo's compiled notes,
 *      fastlane/metadata/ios/<locale>/release_notes.txt (the folder names are App Store Connect's locale
 *      codes): a new version copies the last one's text, and the Apple TV's listing push has no notes;
 *   4. attaches the build;
 *   5. sends it in a review submission of its own, as App Store Connect makes one per platform; a draft submission
 *      a stopped run left (READY_FOR_REVIEW) is taken up rather than a second one made.
 *
 * Auth: the same as store-asc-screenshots.mjs: APPSTORE_CONNECT_API_KEY / _API_KEY_ID / _ISSUER_ID, or
 * --keys-dir <dir> with appstore_connect_api_key*.p8, appstore_connect_api_key_id.txt and
 * appstore_connect_issuer_id.txt. Prints ids and states only: never review notes, contacts or keys.
 *
 * Usage:
 *   node store-asc-submit.mjs --bundle-id <id> --root <store repo> --version 9.1.885 [--platforms IOS,TV_OS]
 *        [--wait-minutes 90] [--check] [--keys-dir <dir>]
 * --check reads and reports, writing nothing. Exit codes: 0 done (or nothing to do), 1 an error.
 */
import { promises as fs } from 'fs';
import { createSign } from 'crypto';
import path from 'path';

const args = process.argv.slice(2);
const argValue = (name, fallback) => {
  const i = args.indexOf(name);
  return i >= 0 && args[i + 1] ? args[i + 1] : fallback;
};
const required = (name) => argValue(name, null) ?? (() => { throw new Error(`${name} is required.`); })();
const bundleId = required('--bundle-id');
const root = path.resolve(required('--root'));
const version = required('--version');
if (!/^\d+\.\d+\.\d+$/.test(version)) throw new Error(`--version must be like 9.1.885, not "${version}".`);
const platforms = argValue('--platforms', 'IOS').split(',').map((p) => p.trim()).filter(Boolean);
for (const p of platforms) if (!['IOS', 'TV_OS'].includes(p)) throw new Error(`--platforms takes IOS and TV_OS, not "${p}".`);
const waitMinutes = Number(argValue('--wait-minutes', '90'));
const buildNumber = version.split('.')[2];
const checkOnly = args.includes('--check');
const keysDir = argValue('--keys-dir', null);

// A submission in these states holds the platform: sending anything replaces it or restarts its review.
const HELD = ['WAITING_FOR_REVIEW', 'IN_REVIEW', 'UNRESOLVED_ISSUES'];
// A version in these states can still take a build, its notes and a submission.
const EDITABLE = ['PREPARE_FOR_SUBMISSION', 'DEVELOPER_REJECTED', 'REJECTED', 'METADATA_REJECTED', 'INVALID_BINARY'];

// ---------- App Store Connect client (no dependencies; Node's crypto signs the JWT) ----------

async function credentials() {
  if (keysDir) {
    const dir = path.resolve(keysDir);
    const p8 = (await fs.readdir(dir)).find((f) => /^appstore_connect_api_key.*\.p8$/.test(f));
    if (!p8) throw new Error(`no appstore_connect_api_key*.p8 in ${dir}`);
    return {
      key: await fs.readFile(path.join(dir, p8), 'utf8'),
      kid: (await fs.readFile(path.join(dir, 'appstore_connect_api_key_id.txt'), 'utf8')).trim(),
      iss: (await fs.readFile(path.join(dir, 'appstore_connect_issuer_id.txt'), 'utf8')).trim(),
    };
  }
  const { APPSTORE_CONNECT_API_KEY: key, APPSTORE_CONNECT_API_KEY_ID: kid, APPSTORE_CONNECT_ISSUER_ID: iss } = process.env;
  if (!key || !kid || !iss)
    throw new Error('APPSTORE_CONNECT_API_KEY / _API_KEY_ID / _ISSUER_ID must be set (or pass --keys-dir).');
  return { key, kid, iss };
}

const creds = await credentials();
let cachedToken = null, cachedExp = 0;
/** Apple caps a token at 20 minutes; the wait for processing outlasts several. */
function token() {
  const now = Math.floor(Date.now() / 1000);
  if (cachedToken && cachedExp - now > 60) return cachedToken;
  const b64 = (o) => Buffer.from(JSON.stringify(o)).toString('base64url');
  const unsigned = `${b64({ alg: 'ES256', kid: creds.kid, typ: 'JWT' })}.${b64({ iss: creds.iss, iat: now, exp: now + 900, aud: 'appstoreconnect-v1' })}`;
  const sig = createSign('SHA256').update(unsigned).end().sign({ key: creds.key, dsaEncoding: 'ieee-p1363' }).toString('base64url');
  cachedExp = now + 900;
  return (cachedToken = `${unsigned}.${sig}`);
}

/** 5xx are retried with backoff (Apple's transient waves); 4xx are real and fail at once. A POST is sent once: Apple
 * may have made what a 5xx answered, and a second one would make it twice. */
async function api(pathname, method = 'GET', body) {
  const delays = method === 'POST' ? [0] : [0, 5000, 15000, 30000, 60000];
  let last;
  for (const delay of delays) {
    if (delay) await new Promise((r) => setTimeout(r, delay));
    const res = await fetch(`https://api.appstoreconnect.apple.com${pathname}`, {
      method,
      headers: { Authorization: `Bearer ${token()}`, ...(body ? { 'Content-Type': 'application/json' } : {}) },
      body: body ? JSON.stringify(body) : undefined,
    });
    if (res.ok) return res.status === 204 ? null : res.json();
    last = `${res.status} ${method} ${pathname} :: ${(await res.text()).slice(0, 400)}`;
    if (res.status < 500) break;
    console.log(`  retryable ${res.status} on ${method} ${pathname}`);
  }
  throw new Error(last);
}

const sleep = (ms) => new Promise((r) => setTimeout(r, ms));
const q = (s) => encodeURIComponent(s);

// ---------- the release's records ----------

async function appId() {
  const apps = await api(`/v1/apps?filter[bundleId]=${q(bundleId)}&fields[apps]=bundleId`);
  const app = apps.data.find((a) => a.attributes.bundleId === bundleId);
  if (!app) throw new Error(`no App Store Connect app has the bundle id ${bundleId}.`);
  return app.id;
}

async function heldSubmissions(app, platform) {
  const s = await api(`/v1/reviewSubmissions?filter[app]=${app}&filter[platform]=${platform}` +
    `&filter[state]=${HELD.join(',')}&fields[reviewSubmissions]=platform,state,submittedDate`);
  return s.data;
}

/** The version of this release; `build` in the fields list, or the read hides the relationship. */
async function releaseVersion(app, platform) {
  const v = await api(`/v1/apps/${app}/appStoreVersions?filter[platform]=${platform}&filter[versionString]=${q(version)}` +
    '&fields[appStoreVersions]=versionString,platform,appStoreState,build');
  const found = v.data[0];
  return found ? { id: found.id, state: found.attributes.appStoreState, buildId: found.relationships?.build?.data?.id ?? null } : null;
}

async function releaseBuilds(app, platform) {
  const b = await api(`/v1/builds?filter[app]=${app}&filter[preReleaseVersion.version]=${q(version)}` +
    `&filter[preReleaseVersion.platform]=${platform}&fields[builds]=version,processingState,uploadedDate,expired&sort=-uploadedDate&limit=10`);
  return b.data.filter((x) => !x.attributes.expired);
}

/** This release's build once processed; INVALID stops the release, as Apple refused the binary. */
async function waitForBuild(app, platform) {
  const deadline = Date.now() + waitMinutes * 60_000;
  for (;;) {
    const builds = await releaseBuilds(app, platform);
    const newest = builds.find((b) => b.attributes.version === buildNumber);
    if (newest?.attributes.processingState === 'VALID') return newest;
    if (newest && ['INVALID', 'FAILED'].includes(newest.attributes.processingState))
      throw new Error(`${platform}: build #${newest.attributes.version} of ${version} is ${newest.attributes.processingState}: App Store Connect refused it (its mail says why).`);
    if (checkOnly) return newest ?? null;
    if (Date.now() > deadline)
      throw new Error(`${platform}: build #${buildNumber} of ${version} not processed after ${waitMinutes} minutes (${newest ? newest.attributes.processingState : 'not listed'}).`);
    console.log(`${platform}: waiting for build #${buildNumber} of ${version} (${newest ? newest.attributes.processingState : 'not listed yet'})`);
    await sleep(60_000);
  }
}

async function releaseNotes() {
  const dir = path.join(root, 'fastlane', 'metadata', 'ios');
  const notes = {};
  for (const locale of await fs.readdir(dir).catch(() => [])) {
    const text = await fs.readFile(path.join(dir, locale, 'release_notes.txt'), 'utf8').catch(() => null);
    if (text?.trim()) notes[locale] = text.replace(/\r\n/g, '\n').trim();
  }
  if (!Object.keys(notes).length) throw new Error(`no release_notes.txt under ${dir}: compile the release notes first.`);
  return notes;
}

/** Each localization's What's New as the notes say; a localization without a notes file is an error, as App Review asks for every one. */
async function setWhatsNew(platform, versionId, notes) {
  const loc = await api(`/v1/appStoreVersions/${versionId}/appStoreVersionLocalizations?fields[appStoreVersionLocalizations]=locale,whatsNew&limit=50`);
  let changed = 0;
  for (const l of loc.data) {
    const want = notes[l.attributes.locale];
    if (!want) throw new Error(`${platform}: the ${l.attributes.locale} listing has no fastlane/metadata/ios/${l.attributes.locale}/release_notes.txt.`);
    if ((l.attributes.whatsNew ?? '').replace(/\r\n/g, '\n').trim() === want) continue;
    changed++;
    if (!checkOnly)
      await api(`/v1/appStoreVersionLocalizations/${l.id}`, 'PATCH',
        { data: { type: 'appStoreVersionLocalizations', id: l.id, attributes: { whatsNew: want } } });
  }
  console.log(`${platform}: What's New ${checkOnly ? 'differs in' : 'set in'} ${changed} of ${loc.data.length} languages`);
}

/** The version in a review submission, sent. A draft submission of the platform (a stopped run's) is taken up; its
 * items cannot be read (Apple answers 403), so the version is added and an "already added" refusal is fine. */
async function submit(app, platform, versionId) {
  const drafts = await api(`/v1/reviewSubmissions?filter[app]=${app}&filter[platform]=${platform}` +
    '&filter[state]=READY_FOR_REVIEW&fields[reviewSubmissions]=state');
  const id = drafts.data[0]?.id ?? (await api('/v1/reviewSubmissions', 'POST', {
    data: { type: 'reviewSubmissions', attributes: { platform }, relationships: { app: { data: { type: 'apps', id: app } } } },
  })).data.id;
  try {
    await api('/v1/reviewSubmissionItems', 'POST', {
      data: { type: 'reviewSubmissionItems', relationships: {
        reviewSubmission: { data: { type: 'reviewSubmissions', id } },
        appStoreVersion: { data: { type: 'appStoreVersions', id: versionId } } } },
    });
  } catch (e) {
    if (!drafts.data.length || !/^409 /.test(e.message)) throw e;
    console.log(`${platform}: the draft submission ${id} already holds the version`);
  }
  const sent = await api(`/v1/reviewSubmissions/${id}`, 'PATCH',
    { data: { type: 'reviewSubmissions', id, attributes: { submitted: true } } });
  console.log(`${platform}: submission ${id} ${sent.data.attributes.state}`);
}

// ---------- main ----------

const app = await appId();
const notes = await releaseNotes();
console.log(`${bundleId} (${app}) ${version}${checkOnly ? ' — check only, nothing is written' : ''}`);
for (const platform of platforms) {
  const held = await heldSubmissions(app, platform);
  const v = await releaseVersion(app, platform);
  if (held.length) {
    const what = held.map((h) => `${h.id} ${h.attributes.state} since ${h.attributes.submittedDate?.slice(0, 10) ?? '?'}`).join(', ');
    if (v && !EDITABLE.includes(v.state)) { console.log(`${platform}: ${version} is already sent (${v.state}; ${what})`); continue; }
    console.log(`::warning title=App Store ${platform} left alone::a submission is in review (${what}); sending ${version} would replace it. Send it once that review ends.`);
    continue;
  }
  if (!v) {
    if (checkOnly) { console.log(`${platform}: no ${version} version yet`); continue; }
    throw new Error(`${platform}: the release uploaded ${version}, but App Store Connect has no ${version} version for it.`);
  }
  if (!EDITABLE.includes(v.state)) { console.log(`${platform}: ${version} is ${v.state}: nothing to send`); continue; }

  const build = await waitForBuild(app, platform);
  console.log(`${platform}: version ${v.id} ${v.state}, build ${build ? `#${build.attributes.version} ${build.attributes.processingState}` : 'none yet'}, attached ${v.buildId ?? 'none'}`);
  await setWhatsNew(platform, v.id, notes);
  if (checkOnly) continue;
  if (v.buildId !== build.id)
    await api(`/v1/appStoreVersions/${v.id}/relationships/build`, 'PATCH', { data: { type: 'builds', id: build.id } });
  await submit(app, platform, v.id);
}
