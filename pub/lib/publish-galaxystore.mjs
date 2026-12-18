// Sends a release to Galaxy Store as the app's update, through the Galaxy Store Developer API (Content Publish API):
// the APK, and the listing as Play has it - each language's title, description, What's new and phone screenshots,
// from the store repo's compiled fastlane tree - then submits it for Samsung's review. Samsung reviews every change,
// text or binary, as one update, so the listing rides with the release rather than with publish_listing.yml.
// It leaves the app alone while a submission is in review, and when the live app already has this version.
//
//   node publish-galaxystore.mjs --apk <file> --content-id <id> --version-code <n> --gms <Y|N>
//        --metadata <fastlane/metadata/android dir> [--check] [--upload-only] [--no-binary] [--no-submit]
//   env: GALAXYSTORE_SERVICE_ACCOUNT_ID, GALAXYSTORE_PRIVATE_KEY (the service account's PEM, scope "publishing")
//
// --check reads and reports what would change, sending nothing. --upload-only also uploads the APK to Samsung's file
// store, attaching it nowhere. --no-binary and --no-submit stop before those steps (for tests on a draft).
// Docs: https://developer.samsung.com/galaxy-store/galaxy-store-developer-api/content-publish-api.html
import crypto from 'node:crypto';
import fs from 'node:fs';
import path from 'node:path';

const BASE = 'https://devapi.samsungapps.com';
// Play's locale folder for each listing language Samsung has; Samsung's default language is ENG. Samsung has one
// Portuguese and no Hindi for a listing, so Play's pt-PT and hi-IN have no Galaxy Store counterpart.
const LOCALES = {
  ENG: 'en-US', ARA: 'ar', DEU: 'de-DE', FAS: 'fa', FRA: 'fr-FR', ITA: 'it-IT', POR: 'pt-BR', RUS: 'ru-RU',
  SPA: 'es-ES', TUR: 'tr-TR', ZHO: 'zh-CN', JPN: 'ja-JP', KOR: 'ko-KR', HEB: 'iw-IL', IND: 'id', THA: 'th',
  VIE: 'vi', NLD: 'nl-NL', POL: 'pl-PL', UKR: 'uk',
};
// states where the app can take an update: on sale (contentUpdate opens the draft), or a draft being edited
const EDITABLE = new Set(['FOR_SALE', 'REGISTERING', 'UPDATING', 'RE_REGISTERING']);
// Samsung's limits, which it counts in characters although its guide says bytes (CLIENT's live Arabic description is
// over 4,000 bytes); it takes 4 to 8 screenshots and shows the first 8
const MAX_TITLE = 100, MAX_TEXT = 4000, MIN_SHOTS = 4, MAX_SHOTS = 8;
// Samsung's review refuses a listing that names another store (its rule 1.3.7)
const OTHER_STORE = /google play|play store|app store|microsoft store|amazon appstore/i;

const args = process.argv.slice(2);
const opt = name => { const i = args.indexOf('--' + name); return i >= 0 ? args[i + 1] : undefined; };
const flag = name => args.includes('--' + name);
const warn = m => console.log(`::warning title=Galaxy Store::${m}`);

const contentId = opt('content-id');
const versionCode = Number(opt('version-code'));
const gms = (opt('gms') || '').toUpperCase();
const metadata = opt('metadata');
if (!contentId || !versionCode || !['Y', 'N'].includes(gms) || !metadata)
  throw new Error('usage: --apk <file> --content-id <id> --version-code <n> --gms <Y|N> --metadata <dir> [--check]');

let accessToken = null;
async function token() {
  if (accessToken) return accessToken;
  const id = process.env.GALAXYSTORE_SERVICE_ACCOUNT_ID, key = process.env.GALAXYSTORE_PRIVATE_KEY;
  if (!id || !key) throw new Error('GALAXYSTORE_SERVICE_ACCOUNT_ID and GALAXYSTORE_PRIVATE_KEY are required.');
  const b64 = o => Buffer.from(JSON.stringify(o)).toString('base64url');
  const now = Math.floor(Date.now() / 1000);
  const unsigned = `${b64({ alg: 'RS256', typ: 'JWT' })}.${b64({ iss: id, scopes: ['publishing'], iat: now, exp: now + 1200 })}`;
  const jwt = `${unsigned}.${crypto.sign('RSA-SHA256', Buffer.from(unsigned), key).toString('base64url')}`;
  const res = await fetch(`${BASE}/auth/accessToken`, { method: 'POST', headers: { Authorization: `Bearer ${jwt}`, 'Content-Type': 'application/json' } });
  const json = await res.json().catch(() => ({}));
  accessToken = json?.createdItem?.accessToken;
  if (!res.ok || !accessToken) throw new Error(`Samsung refused the access token (${res.status}): ${json.code || ''} ${json.message || ''}`);
  return accessToken;
}

async function call(method, apiPath, body, url = BASE + apiPath) {
  const r = await send(method, url, body);
  if (r.status !== 401) return r;
  // a new token ends the service account's earlier one, and a release sends CLIENT and CONNECT at the same time
  accessToken = null;
  return await send(method, url, body);
}

async function send(method, url, body) {
  const headers = { Authorization: `Bearer ${await token()}`, 'service-account-id': process.env.GALAXYSTORE_SERVICE_ACCOUNT_ID };
  if (!(body instanceof FormData)) headers['Content-Type'] = 'application/json';
  const res = await fetch(url, { method, headers, body: body === undefined || body instanceof FormData ? body : JSON.stringify(body) });
  const text = await res.text();
  let json = null;
  try { json = text ? JSON.parse(text) : null; } catch { json = { raw: text.slice(0, 300) }; }
  const code = json && json.resultCode !== undefined ? String(json.resultCode) : null;
  return { status: res.status, ok: res.ok && (code === null || code === '0000'), json };
}

async function must(method, apiPath, body, what) {
  const r = await call(method, apiPath, body);
  if (!r.ok) throw new Error(`${what} failed (HTTP ${r.status}): ${JSON.stringify(r.json).slice(0, 400)}`);
  return r.json;
}

async function contentInfo() {
  const json = await must('GET', `/seller/contentInfo?contentId=${contentId}`, undefined, 'Reading the app');
  const info = Array.isArray(json) ? json[0] : json;
  if (!info?.contentStatus) throw new Error(`Samsung returned no app for ${contentId}.`);
  return info;
}

// a file of Samsung's file store, for a binary or a screenshot; an upload session takes one file ("The sessionId does
// not exist" for a second one). Each file needs a name of its own: an update stored every language's 1.png to 8.png
// as the last language's, although each upload had its own key
async function upload(file, name = path.basename(file)) {
  const session = await must('POST', '/seller/createUploadSessionId', undefined, 'Opening an upload session');
  const form = new FormData();
  form.append('sessionId', session.sessionId);
  form.append('file', await fs.openAsBlob(file), name);
  const up = await call('POST', null, form, session.url);
  if (!up.ok || !up.json?.fileKey) throw new Error(`Uploading ${file} failed (HTTP ${up.status}): ${JSON.stringify(up.json).slice(0, 300)}`);
  return up.json.fileKey;
}

// Samsung's text fields refuse emoji outside the Basic Multilingual Plane (seen at CONNECT's first upload), so those
// go, with the space after them; a BMP symbol drawn as an emoji (U+FE0F after it, as in ⚙️) goes too, for one look
const galaxyText = s => s
  .replace(/[\u{10000}-\u{10FFFF}][\u{10000}-\u{10FFFF}️‍]*[ \t]*/gu, '')
  .replace(/\p{Extended_Pictographic}️[ \t]*/gu, '')
  .replace(/[️‍]/g, '');

// a language's text file from Play's compiled tree, as Galaxy Store takes it; null when Play has none
function text(locale, file, max) {
  const f = path.join(metadata, locale, file);
  if (!fs.existsSync(f)) return null;
  const value = galaxyText(fs.readFileSync(f, 'utf8').replace(/\r\n/g, '\n')).trim();
  if (!value) return null;
  if (value.length > max) throw new Error(`${locale}/${file} has ${value.length} characters; Galaxy Store takes ${max}.`);
  if (OTHER_STORE.test(value)) throw new Error(`${locale}/${file} names another store ("${value.match(OTHER_STORE)[0]}"), which Samsung's review refuses (rule 1.3.7).`);
  return value;
}

// a language's What's new: Play's changelog for this release, which the store tools write as default.txt
const notesFor = locale => text(locale, path.join('changelogs', 'default.txt'), MAX_TEXT);

// Play's phone screenshots of a language, in the store's order; null when Play has none
function shotsFor(locale) {
  const dir = path.join(metadata, locale, 'images', 'phoneScreenshots');
  if (!fs.existsSync(dir)) return null;
  const files = fs.readdirSync(dir).filter(f => /\.(png|jpe?g)$/i.test(f))
    .sort((a, b) => parseInt(a, 10) - parseInt(b, 10) || a.localeCompare(b)).map(f => path.join(dir, f));
  if (!files.length) return null;
  if (files.length < MIN_SHOTS) throw new Error(`${locale} has ${files.length} screenshots; Galaxy Store needs ${MIN_SHOTS} to ${MAX_SHOTS}.`);
  return files.slice(0, MAX_SHOTS);
}

const md5 = buffer => crypto.createHash('md5').update(buffer).digest('hex');
// Samsung keeps an uploaded screenshot byte for byte, so a live set equals Play's when their files' hashes match in order
async function sameShots(live, files) {
  if ((live || []).length !== files.length) return false;
  for (let i = 0; i < files.length; i++) {
    const res = await fetch(live[i].screenshotPath);
    if (!res.ok) throw new Error(`Reading the live screenshot ${live[i].screenshotPath} failed (HTTP ${res.status}).`);
    if (md5(Buffer.from(await res.arrayBuffer())) !== md5(fs.readFileSync(files[i]))) return false;
  }
  return true;
}
// keeps a live set as it is: Samsung drops a screenshot an update leaves out
// (JSON null keeps a list as it is; Samsung's own examples send the string "null", which its parser refuses for lists)
const keepShots = list => (list?.length ? list.map(s => ({ screenshotPath: s.screenshotPath, screenshotKey: null, reuseYn: true })) : null);

const info = await contentInfo();
const status = info.contentStatus;
const binaries = info.binaryList || [];
console.log(`${info.appTitle} (${contentId}): ${status}; binaries ${binaries.map(b => `${b.versionCode}#${b.binarySeq}`).join(', ') || 'none'}`);
if (!EDITABLE.has(status) && !status.endsWith('_REJECTED')) {
  warn(`${info.appTitle} is ${status}, so this release leaves Galaxy Store alone; send ${versionCode} after Samsung is done.`);
  process.exit(0);
}
if (status === 'FOR_SALE' && binaries.some(b => Number(b.versionCode) === versionCode)) {
  console.log(`Galaxy Store already sells ${versionCode}: nothing to do.`);
  process.exit(0);
}

// the listing, language by language: the default (ENG) and the others the listing has, then Play's languages it lacks
const defaultCode = info.defaultLanguageCode || 'ENG';
if (!LOCALES[defaultCode]) throw new Error(`No Play locale for Galaxy Store's default language ${defaultCode}.`);
const live = [{ code: defaultCode, appTitle: info.appTitle, description: info.longDescription, newFeature: info.newFeature, screenshots: info.screenshots },
  ...(info.addLanguage || []).map(l => ({ code: l.languagecode, appTitle: l.appTitle, description: l.description, newFeature: l.newFeature, screenshots: l.screenshots }))];
const added = Object.entries(LOCALES).filter(([code, locale]) => !live.some(l => l.code === code) && text(locale, 'full_description.txt', MAX_TEXT))
  .map(([code]) => ({ code, added: true }));
const languages = [];
for (const l of [...live, ...added]) {
  const locale = LOCALES[l.code];
  const appTitle = locale && text(locale, 'title.txt', MAX_TITLE);
  const description = locale && text(locale, 'full_description.txt', MAX_TEXT);
  const files = locale && shotsFor(locale);
  const same = (a, b) => (a || '').replace(/\r\n/g, '\n').trim() === (b || '').trim();
  languages.push({
    ...l, locale,
    title: appTitle ?? l.appTitle, desc: description ?? l.description, notes: (locale && notesFor(locale)) ?? l.newFeature,
    files, shotsSame: !files || (!l.added && await sameShots(l.screenshots, files)),
    textSame: !l.added && (!appTitle || same(l.appTitle, appTitle)) && (!description || same(l.description, description)),
  });
}
const main = languages[0];
if (!notesFor(main.locale)) throw new Error(`No What's new for ${defaultCode}: ${metadata}/${main.locale}/changelogs/default.txt`);
const shortDescription = text(main.locale, 'short_description.txt', MAX_TEXT) ?? info.shortDescription;
const unmatched = fs.readdirSync(metadata).filter(d => fs.existsSync(path.join(metadata, d, 'full_description.txt')) && !Object.values(LOCALES).includes(d));
for (const l of languages) {
  const what = [l.added ? 'new language' : l.textSame ? 'texts as they are' : 'texts changed',
    !l.files ? 'no screenshots of Play\'s' : l.shotsSame ? 'screenshots as they are' : `${l.files.length} new screenshots`];
  console.log(`${l.code} (${l.locale || 'no Play locale: kept'}): ${what.join(', ')}`);
}
if (unmatched.length) console.log(`Play's ${unmatched.join(', ')}: no Galaxy Store listing language.`);
if (flag('check')) process.exit(0);

// 1. the APK to Samsung's file store
let fileKey = null;
if (!flag('no-binary')) {
  // under a name of this version: Samsung's file store goes by the name within an update, so the release's usual
  // name gave the old binary's file ("5021 This binary is already in use", CLIENT's 9.1.885)
  fileKey = await upload(opt('apk'), `${path.basename(opt('apk'), '.apk')}-${versionCode}.apk`);
  console.log(`APK uploaded (${(fs.statSync(opt('apk')).size / 1048576).toFixed(1)} MB).`);
  if (flag('upload-only')) process.exit(0);
}

// 2. the listing: each language's texts and What's new, and its screenshots where Play's differ from the live ones
async function shotsOf(l) {
  if (l.shotsSame) return keepShots(l.screenshots);
  const shots = [];
  for (const f of l.files) shots.push({ screenshotPath: null, screenshotKey: await upload(f, `${l.code}-${path.basename(f)}`), reuseYn: false });
  console.log(`${l.code}: ${shots.length} screenshots uploaded.`);
  return shots;
}
const update = {
  contentId, defaultLanguageCode: defaultCode, paid: info.paid, publicationType: info.publicationType,
  privatePolicyURLYN: info.privatePolicyURLYN, appTitle: main.title, longDescription: main.desc, shortDescription,
  newFeature: main.notes, screenshots: main.shotsSame ? null : await shotsOf(main), sellCountryList: null,
  addLanguage: [],
};
for (const l of languages.slice(1))
  update.addLanguage.push({ languagecode: l.code, appTitle: l.title, description: l.desc, newFeature: l.notes, screenshots: await shotsOf(l) });
const updated = await must('POST', '/seller/contentUpdate', update, 'Updating the listing');
console.log(`Listing updated; the app is ${updated.contentStatus || 'being edited'}.`);

// 3. the new binary, on the old one's devices, then the old ones out
if (!flag('no-binary')) {
  const draft = await contentInfo();
  const old = (draft.binaryList || []).filter(b => Number(b.versionCode) !== versionCode);
  const add = { contentId, filekey: fileKey, gms, ...(old[0] ? { binarySeqForDeviceInfo: String(old[0].binarySeq) } : {}) };
  // Samsung reads the JSON body (a field it misses answers "[<field>] : may not be blank"); its answer is the one to
  // report: the 9.1.885 release reported only the query form's, which reads no body and so missed every field
  // a run stopped after the add (a removal failed) finds it there and goes on with the removals
  if ((draft.binaryList || []).some(b => Number(b.versionCode) === versionCode)) console.log(`Binary ${versionCode} is in the draft already.`);
  else {
    const r = await call('POST', '/seller/v2/content/binary', add);
    if (!r.ok) throw new Error(`Adding the binary failed (HTTP ${r.status}): ${JSON.stringify(r.json).slice(0, 400)}`);
    console.log(`Binary ${versionCode} added.`);
  }
  for (const b of old) {
    const del = { contentId, binarySeq: String(b.binarySeq) };
    const d = await call('DELETE', '/seller/v2/content/binary', del);
    // a DELETE's body may go unread on the way, so the query form too; both answers are reported
    const q = d.ok ? d : await call('DELETE', `/seller/v2/content/binary?${new URLSearchParams(del)}`);
    if (!q.ok) throw new Error(`Removing binary ${b.versionCode} failed (HTTP ${d.status}): ${JSON.stringify(d.json).slice(0, 300)}; ` +
      `as a query (HTTP ${q.status}): ${JSON.stringify(q.json).slice(0, 300)}`);
    console.log(`Binary ${b.versionCode} removed.`);
  }
}

// 4. Samsung's review
if (flag('no-submit') || flag('no-binary')) { console.log('Not submitted (test run).'); process.exit(0); }
const sub = await call('POST', '/seller/contentSubmit', { contentId });
if (!sub.ok) throw new Error(`Submitting failed (HTTP ${sub.status}): ${JSON.stringify(sub.json).slice(0, 300)}`);
console.log(`Submitted for review: ${(await contentInfo()).contentStatus}.`);
