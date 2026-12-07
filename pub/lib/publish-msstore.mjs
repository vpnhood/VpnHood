// Sends a stable release to the Microsoft Store as the app's new submission, through Partner Center's submission API:
// the new package in place of the old, and the listing - each language's short description, description, product
// features, search terms and screenshots, from the store repo's compiled fastlane tree and its store/microsoft
// screenshots - with the publish mode the caller names, then commits it to certification. Microsoft takes a package
// and its listing in one submission, made from the last published one, so the listing rides with the release, as
// Galaxy Store's does. It leaves the app alone while a submission is pending: a draft (someone's work in Partner
// Center, or a run that failed) fails the run, a submission in certification is skipped with a warning.
//
//   node publish-msstore.mjs --app-id <Store ID> --package <msix> [--metadata <fastlane/metadata/microsoft>]
//        [--screenshots <store/microsoft>] [--publish-mode Immediate|Manual] [--check] [--no-commit]
//   env: MSSTORE_TENANT_ID, MSSTORE_CLIENT_ID, MSSTORE_CLIENT_SECRET (an Entra app with Partner Center's Manager role)
//
// Without --metadata or --screenshots (an app whose store repo has no Microsoft listing), the listing stays as Partner
// Center has it. The title, the URLs, the copyright and the notes for certification always do: they are the
// product's. --check reads and reports what would change, sending nothing. --no-commit leaves the filled draft in
// Partner Center (for a test: delete it there, or by DELETE on the submission, after).
// Docs: https://learn.microsoft.com/windows/uwp/monetize/create-and-manage-submissions-using-windows-store-services
import fs from 'node:fs';
import path from 'node:path';

const BASE = 'https://manage.devcenter.microsoft.com/v1.0/my';
// The Store's limits, also enforced where the texts are compiled (tools/StoreListing/store-metadata.mjs)
const MAX_SHOTS = 10;
const LIST_FILES = { short_description: 'short_description.txt', description: 'description.txt', features: 'features.txt', keywords: 'keywords.txt' };
// a submission's states while Microsoft works on it; a draft is PendingCommit
const PENDING_DRAFT = 'PendingCommit';

const args = process.argv.slice(2);
const opt = name => { const i = args.indexOf('--' + name); return i >= 0 ? args[i + 1] : undefined; };
const flag = name => args.includes('--' + name);
const warn = m => console.log(`::warning title=Microsoft Store::${m}`);

const appId = opt('app-id');
const packagePath = opt('package');
const metadata = opt('metadata');
const screenshots = opt('screenshots');
const publishMode = opt('publish-mode') || '';
const check = flag('check'), noCommit = flag('no-commit');
if (!appId || !packagePath)
  throw new Error('usage: --app-id <Store ID> --package <msix> [--metadata <dir>] [--screenshots <dir>] [--publish-mode Immediate|Manual] [--check] [--no-commit]');
if (publishMode && !['Immediate', 'Manual'].includes(publishMode))
  throw new Error(`--publish-mode is "${publishMode}"; it takes Immediate or Manual.`);
if (!check && !fs.existsSync(packagePath)) throw new Error(`No package at ${packagePath}.`);

let accessToken = null;
async function token() {
  if (accessToken) return accessToken;
  const { MSSTORE_TENANT_ID: tenant, MSSTORE_CLIENT_ID: client, MSSTORE_CLIENT_SECRET: secret } = process.env;
  if (!tenant || !client || !secret) throw new Error('MSSTORE_TENANT_ID, MSSTORE_CLIENT_ID and MSSTORE_CLIENT_SECRET are required.');
  const res = await fetch(`https://login.microsoftonline.com/${encodeURIComponent(tenant)}/oauth2/token`, {
    method: 'POST', headers: { 'Content-Type': 'application/x-www-form-urlencoded' },
    body: new URLSearchParams({ grant_type: 'client_credentials', client_id: client, client_secret: secret, resource: 'https://manage.devcenter.microsoft.com' }),
  });
  const json = await res.json().catch(() => ({}));
  if (!res.ok || !json.access_token) throw new Error(`Entra refused the token (${res.status}): ${json.error || ''} ${json.error_description || ''}`.trim());
  accessToken = json.access_token;
  return accessToken;
}

// Partner Center answers a quick run of calls with 429, and now and then with a 500 that a retry passes
async function call(method, apiPath, body) {
  for (let attempt = 1; ; attempt++) {
    const res = await fetch(BASE + apiPath, {
      method, headers: { Authorization: `Bearer ${await token()}`, 'Content-Type': 'application/json' },
      body: body === undefined ? undefined : JSON.stringify(body),
    });
    const text = await res.text();
    let json = null;
    try { json = text ? JSON.parse(text) : null; } catch { json = { raw: text.slice(0, 300) }; }
    if ((res.status === 429 || res.status >= 500) && attempt < 6) {
      await new Promise(r => setTimeout(r, attempt * 5000));
      continue;
    }
    if (!res.ok) throw new Error(`${method} ${apiPath} failed (HTTP ${res.status}): ${JSON.stringify(json).slice(0, 600)}`);
    return json;
  }
}

// --- the listing on disk --------------------------------------------------------------------------------------------

// a locale folder's texts, or null when it has none; each file as the compiler wrote it
function textsFor(locale) {
  const dir = path.join(metadata, locale);
  if (!fs.existsSync(dir)) return null;
  const read = f => {
    const p = path.join(dir, f);
    if (!fs.existsSync(p)) throw new Error(`${p} is missing: the compiler writes every field of a listing.`);
    return fs.readFileSync(p, 'utf8').replace(/\r\n/g, '\n').replace(/\n$/, '');
  };
  const items = (s, sep) => s.split(sep).map(x => x.trim()).filter(Boolean);
  return {
    shortDescription: read(LIST_FILES.short_description),
    description: read(LIST_FILES.description),
    features: items(read(LIST_FILES.features), '\n'),
    keywords: items(read(LIST_FILES.keywords), ','),
  };
}

// a locale's screenshots in their order (1.png, 2.png, ...), or null when it has none
function shotsFor(locale) {
  const dir = path.join(screenshots, locale, 'screenshots');
  if (!fs.existsSync(dir)) return null;
  const files = fs.readdirSync(dir).filter(f => /\.png$/i.test(f))
    .sort((a, b) => (parseInt(a, 10) - parseInt(b, 10)) || a.localeCompare(b));
  if (files.length > MAX_SHOTS) throw new Error(`${dir} has ${files.length} screenshots; the Store takes ${MAX_SHOTS}.`);
  return files.length ? files.map(f => path.join(dir, f)) : null;
}

// the store repo's locale folders: fastlane's tags (en-US, fa, zh-CN); Partner Center's language is the tag in lower case
const locales = metadata && fs.existsSync(metadata)
  ? fs.readdirSync(metadata, { withFileTypes: true }).filter(d => d.isDirectory()).map(d => d.name).sort()
  : [];
if (metadata && !locales.length) warn(`No listing under ${metadata}: the listing stays as Partner Center has it.`);
if (locales.length && !screenshots) throw new Error('--metadata needs --screenshots: a language added to the listing needs its pictures.');

// --- a zip of the files the submission names, stored (MSIX and PNG are compressed already) ---------------------------

const CRC_TABLE = Array.from({ length: 256 }, (_, n) => {
  let c = n;
  for (let k = 0; k < 8; k++) c = c & 1 ? 0xedb88320 ^ (c >>> 1) : c >>> 1;
  return c >>> 0;
});
function crc32(buf) {
  let c = 0xffffffff;
  for (let i = 0; i < buf.length; i++) c = CRC_TABLE[(c ^ buf[i]) & 0xff] ^ (c >>> 8);
  return (c ^ 0xffffffff) >>> 0;
}
function zip(entries) {
  const parts = [], central = [];
  let offset = 0;
  for (const { name, data } of entries) {
    const nameBuf = Buffer.from(name, 'utf8');
    const crc = crc32(data);
    const local = Buffer.alloc(30);
    local.writeUInt32LE(0x04034b50, 0); local.writeUInt16LE(20, 4); local.writeUInt16LE(0x0800, 6);
    local.writeUInt16LE(0, 8); local.writeUInt16LE(0, 10); local.writeUInt16LE(0x21, 12);
    local.writeUInt32LE(crc, 14); local.writeUInt32LE(data.length, 18); local.writeUInt32LE(data.length, 22);
    local.writeUInt16LE(nameBuf.length, 26); local.writeUInt16LE(0, 28);
    const entry = Buffer.alloc(46);
    entry.writeUInt32LE(0x02014b50, 0); entry.writeUInt16LE(20, 4); entry.writeUInt16LE(20, 6); entry.writeUInt16LE(0x0800, 8);
    entry.writeUInt16LE(0, 10); entry.writeUInt16LE(0, 12); entry.writeUInt16LE(0x21, 14);
    entry.writeUInt32LE(crc, 16); entry.writeUInt32LE(data.length, 20); entry.writeUInt32LE(data.length, 24);
    entry.writeUInt16LE(nameBuf.length, 28); entry.writeUInt32LE(offset, 42);
    central.push(entry, nameBuf);
    parts.push(local, nameBuf, data);
    offset += 30 + nameBuf.length + data.length;
  }
  const centralBuf = Buffer.concat(central);
  if (offset + centralBuf.length > 0xffffffff) throw new Error('The upload is over 4 GB, which this zip writer cannot hold.');
  const end = Buffer.alloc(22);
  end.writeUInt32LE(0x06054b50, 0); end.writeUInt16LE(entries.length, 8); end.writeUInt16LE(entries.length, 10);
  end.writeUInt32LE(centralBuf.length, 12); end.writeUInt32LE(offset, 16);
  return Buffer.concat([...parts, centralBuf, end]);
}

// --- the submission ---------------------------------------------------------------------------------------------------

const app = await call('GET', `/applications/${appId}`);
console.log(`${appId}: last published submission ${app.lastPublishedApplicationSubmission?.id ?? 'none'}`);
if (app.pendingApplicationSubmission) {
  const pending = await call('GET', `/applications/${appId}/submissions/${app.pendingApplicationSubmission.id}`);
  if (pending.status === PENDING_DRAFT)
    throw new Error(`Partner Center holds a draft submission (${pending.id}) of ${appId}: finish or delete it there, then run again.`);
  warn(`${appId} has submission ${pending.id} in ${pending.status}, so this release leaves the Microsoft Store alone; send it after Microsoft is done.`);
  process.exit(0);
}
if (!app.lastPublishedApplicationSubmission)
  throw new Error(`${appId} has no published submission: the first one is made by hand in Partner Center.`);

// what the release would change, against the live listing
const live = await call('GET', `/applications/${appId}/submissions/${app.lastPublishedApplicationSubmission.id}`);
const plan = locales.map(locale => {
  const lang = locale.toLowerCase();
  const texts = textsFor(locale), shots = shotsFor(locale);
  if (!texts) throw new Error(`${path.join(metadata, locale)} has no texts.`);
  if (!shots) throw new Error(`${path.join(screenshots, locale, 'screenshots')} has no screenshots: a listing language needs them.`);
  const now = live.listings?.[lang]?.baseListing;
  const same = now && now.shortDescription === texts.shortDescription && now.description.replace(/\r\n/g, '\n') === texts.description
    && JSON.stringify(now.features) === JSON.stringify(texts.features) && JSON.stringify(now.keywords) === JSON.stringify(texts.keywords);
  console.log(`${lang.padEnd(6)} ${now ? (same ? 'texts as they are' : 'texts changed') : 'new language'}, ${shots.length} screenshots`);
  return { locale, lang, texts, shots };
});
console.log(`package: ${path.basename(packagePath)} in place of ${(live.applicationPackages || []).map(p => p.fileName).join(', ') || 'none'}` +
  `; publish mode ${publishMode || `${live.targetPublishMode} (as the last)`}`);
if (check) process.exit(0);

const sub = await call('POST', `/applications/${appId}/submissions`);
console.log(`Draft submission ${sub.id} made from the last published one.`);

// the package: the old ones go, the new one comes in the upload
const packageName = path.basename(packagePath);
sub.applicationPackages = [
  ...(sub.applicationPackages || []).map(p => ({ ...p, fileStatus: 'PendingDelete' })),
  { fileName: packageName, fileStatus: 'PendingUpload', minimumDirectXVersion: 'None', minimumSystemRam: 'None' },
];
const files = [{ name: packageName, data: fs.readFileSync(packagePath) }];

// the listing, language by language: a new language starts from the default language's listing, so it keeps the
// product's title, copyright and terms; its screenshots replace the old ones, which go, as the Store keeps no checksum
sub.listings ||= {};
const base = sub.listings['en-us'] || Object.values(sub.listings)[0];
for (const { locale, lang, texts, shots } of plan) {
  const listing = sub.listings[lang] ? structuredClone(sub.listings[lang]) : { baseListing: { ...structuredClone(base.baseListing), images: [] }, platformOverrides: {} };
  const b = listing.baseListing;
  Object.assign(b, texts);
  b.images = [
    ...(b.images || []).filter(i => i.fileStatus !== 'PendingUpload').map(i => (i.imageType === 'Screenshot' ? { ...i, fileStatus: 'PendingDelete' } : i)),
    ...shots.map((file, n) => {
      // a name unique across the upload, at its root: every language's pictures are 1.png ... 7.png
      const name = `${locale}-${n + 1}.png`;
      files.push({ name, data: fs.readFileSync(file) });
      return { fileName: name, fileStatus: 'PendingUpload', imageType: 'Screenshot', description: '' };
    }),
  ];
  sub.listings[lang] = listing;
}
if (publishMode) sub.targetPublishMode = publishMode;

await call('PUT', `/applications/${appId}/submissions/${sub.id}`, sub);
console.log(`Draft filled: ${plan.length ? `${plan.length} languages` : 'the listing as it is'}, ${files.length - 1} screenshots, publish mode ${sub.targetPublishMode}.`);

// the files, in one zip, to the submission's own blob
const body = zip(files);
const upload = await fetch(sub.fileUploadUrl.replace(/\+/g, '%2B'), {
  method: 'PUT', headers: { 'x-ms-blob-type': 'BlockBlob', 'x-ms-version': '2021-08-06' }, body,
});
if (!upload.ok) throw new Error(`The upload of ${(body.length / 1048576).toFixed(1)} MB failed (HTTP ${upload.status}): ${(await upload.text()).slice(0, 300)}`);
console.log(`Uploaded ${(body.length / 1048576).toFixed(1)} MB: the package and ${files.length - 1} screenshots.`);
if (noCommit) {
  console.log(`--no-commit: draft ${sub.id} stays in Partner Center.`);
  process.exit(0);
}

await call('POST', `/applications/${appId}/submissions/${sub.id}/commit`);
// Partner Center takes the commit in (CommitStarted), then hands it on to certification, or names what it refused
const deadline = Date.now() + 45 * 60 * 1000;
for (;;) {
  const s = await call('GET', `/applications/${appId}/submissions/${sub.id}/status`);
  if (s.status === 'CommitFailed') {
    const errors = (s.statusDetails?.errors || []).map(e => `${e.code}: ${e.details}`).join('; ');
    throw new Error(`Partner Center refused submission ${sub.id}: ${errors || 'no reason given'}`);
  }
  if (s.status !== 'CommitStarted') {
    console.log(`Submission ${sub.id}: ${s.status}${(s.statusDetails?.warnings || []).length ? `; warnings: ${s.statusDetails.warnings.map(w => w.details).join('; ')}` : ''}.`);
    break;
  }
  if (Date.now() > deadline) throw new Error(`Submission ${sub.id} still says CommitStarted after 45 minutes.`);
  await new Promise(r => setTimeout(r, 30000));
}
