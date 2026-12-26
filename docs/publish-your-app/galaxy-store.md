# Galaxy Store — the steps only you can do

Samsung's Galaxy Store is the store preinstalled on Samsung phones and tablets. The steps on this page
happen in a browser, by hand, in **your** Samsung account, once. After that, each stable release sends
its Galaxy Store APK to Seller Portal by itself (section 5); it is never on your GitHub release.

The Galaxy Store build is its own head, `<Product>.Android.Samsung`: CLIENT's
`src/apps/Client/Client.Android.Samsung` and CONNECT's `src/apps/Connect/Connect.Android.Samsung`. A
fork copies its product's. Galaxy Store reaches Samsung's Android devices only: Samsung TVs run Tizen,
not Android.

Work through it in order. Come back to [start here](README.md) when you are done.

---

## 1. Open the seller account

1. **A Samsung account.** It is your only way into Seller Portal, so open it under an address your
   company keeps, not a person's. Use your company's own mail domain: Samsung asks why when you apply
   with a public one such as Gmail. *Sign in with Google* makes the account from a Google account's name and
   address, with no password of its own; give it one, as Samsung's checks ask for it. Open *Security* at
   `account.samsung.com`: Samsung mails a verification link, and the same mail carries *Register password*.
   Keep it to 15 characters: Samsung warns that older devices refuse a longer one. Its **country** becomes
   your Seller Portal country, and cannot be changed later without deleting the seller account and starting
   again.
2. **Seller Portal** (`seller.samsungapps.com`) → *Sign Up Now*, signed in with that account. Choose
   **Corporate Seller**, to sell under your company's name. The form asks for the company's name, address
   and phone, its **representative**, and a **primary contact**: the person who runs the account, whom
   Samsung writes to. The address fields reject `#`: write a mailbox or suite number as `PMB` or `Ste`.
   Samsung then emails a link that completes the sign-up. The name you enter must match the government
   ID you submit exactly. The profile starts subscribed to *News, Benefits, Newsletter*: untick it under
   *Profile* → *Edit*, which first asks Samsung to confirm it is you (the password, or a one-time email
   code).
3. **Get your D‑U‑N‑S record ready first.** A corporate seller with an Android app must verify a
   **D‑U‑N‑S number**, the same one Apple asks for, and Samsung's review reads Dun & Bradstreet's
   record of your company. It rejects the request unless that record:
   - has an **industry**, not D&B's default "nonclassifiable establishment";
   - lists your **company website**;
   - and that website shows an email address on the same domain as your Samsung account's.

   Look your company up on D&B's public Business Directory, and fix the record in D&B's free
   **D‑U‑N‑S Profile Manager** (`my.dnb.com`). Before it lets you edit, accept its terms, then one of
   the company's principals verifies: a live photo-ID check on a phone, and two official documents
   naming them at the company's address, such as a tax-agency letter and the state's annual statement.
   D&B allows itself eight business days; it can take one. The industry is a search by SIC code there
   (software publishers: 7372, *Prepackaged software*). The website is locked there: the info icon
   beside *Company Website* opens D&B's update form, *Open Web Form*. D&B refuses a website that does
   not belong to the company, so have the site name your company, as your terms and privacy policy
   do. Each change takes D&B up to seven business days, and a pending one blocks further edits.
   D&B may call the number in the record to check a change, and closes the request when nobody answers. For
   the website it also wants an outside source that ties it to your company: name your app's pages in other
   stores in the form. A change that hangs past its promised date does not move by itself: open a case with
   D&B's customer service that day. Let the person Samsung will show as your representative do the verifying: D&B may record whoever
   verifies on its file of your company.
4. **Commercial seller status**: *Request Commercial Seller* on your profile. It is required for
   free apps too, and until it is approved, *Add New App* refuses Android apps. Samsung copies the
   company's name, representative and address from the D‑U‑N‑S record, read-only. In *Comments to
   the Person in Charge*, describe your plan: the type of app, its audience and its markets; Samsung
   asks for it. Once you send the request, nothing on it changes except through Samsung's Support,
   so check it whole first. Samsung answers by email in about four business days; a rejection lists
   its reasons, and the request can be sent again once they are fixed.
5. **Financial information**, on the same request: PayPal or a bank account in your company's name,
   in the same country as the seller account. Samsung pays by international wire, so a bank account
   takes its SWIFT code and account number, not a US routing number. With D‑U‑N‑S, the request needs
   no document uploads.

Samsung charges no registration fee.

**What becomes public.** Every app page shows its seller's name, company name, **representative's
name**, phone number, address, privacy policy URL and support email. The representative is the
company's legal contact, and with a D‑U‑N‑S number Samsung takes it from that record's Key Principal:
choose that person, and that phone number and address, knowing they will be published. The primary
contact is a different field, and is not in that list.

---

## 2. Choose the package name and the key

Before the first upload, decide whether the Galaxy Store build is the **same app** as your Google Play
build or a separate one. It cannot be changed after the first release.

| | Same package name as Play | Its own package name |
| --- | --- | --- |
| What a user sees | one app: either store's update installs over the other's | two apps, side by side |
| Needs | the Galaxy Store APK signed with the **same certificate** Play installs carry | nothing more |

The same package name works only when Play signs your app with **your own** key: an app created with
your key before Play App Signing, or one whose key you gave Google when you created it
([Google Play, step 3](google-play.md#3-let-google-hold-your-signing-key)). With Google's key, a Galaxy
Store APK signed with your upload key fails every cross-store update with an error, so it needs its own
package. Samsung recommends its own package
([cross-store updates](https://developer.samsung.com/galaxy-store/cross-store-updates.html)) where
the builds' features differ, as with its in-app purchase, so that neither store overwrites the other's
install with a build unlike its own.

- **CLIENT's** head takes Play's package. Play signs CLIENT with our own key, and CLIENT sells nothing
  and shows no ads in either store, so it is one app: either store updates the install the other made.
  From Android 14, Android asks the person before another store updates an app.
- **CONNECT's** head takes its own: Play signs CONNECT with Google's key. Its project's
  `<VhAppIdChannel>samsung</VhAppIdChannel>` makes the id `<base>.android.samsung`.

The publish script signs the Galaxy Store APK with the Google Play build's key. Where Play's app key is
Google's, that is your **upload key**: keep it for Galaxy Store for good, even if you ever reset the upload
key at Play, as every Galaxy Store update must carry the key of the app's first binary. For the same
reason the publish refuses to sign the Galaxy Store APK with CI's throwaway key, which a run whose Play
keystore secret is missing makes.

---

## 3. Register the app

Seller Portal → *Apps* → *Add New App* → *Android*, with *English (Recommended)* as the default
language. The app's form opens as a draft: its *Save* keeps it, and only *Submit* sends it to review.

On its **Binary** page, choose *Upload APK binary* as the signing key: your APK is already signed with
the Play build's key ([§2](#2-choose-the-package-name-and-the-key)), and Samsung's own signing would
break cross-store updates. *Add Binary* takes the APK from a publish run
([every release](#5-every-release)), `<title>-android-samsung.apk`. It holds arm64 and 32-bit arm, for
old phones; it leaves out x64, since every Samsung phone and tablet is ARM. It targets a recent Android,
well above Samsung's minimum (target API 34 for every country but mainland China). Samsung then asks
whether the app uses *Google MobileService*: answer from what your build carries. A Client-shaped build has
no Firebase and no Google Play services, so *No*. A Connect-shaped one shows AdMob's ads and sends its crash
reports and usage data through Firebase, Google services both, so *Yes*: its Firebase app is one of its own, for
the Galaxy Store package, with its `google-services.json` in the head. That answer only keeps the app out of countries that ban Google services, mainland China among them,
and the app still runs on phones without them: AdMob's library works without Google Play services, and
where it shows no ad, the app shows its own ([ads](../ads.md#the-apps-own-ad)). Once read, the binary shows
its version, package, signing certificate and the number of Samsung devices it supports.

**Android developer verification.** Since September 2026, Seller Portal refuses a new app or an update whose
package Google's developer verification does not know: the binary's row shows *Not installable*, and the
app *ADV verification required*. Certified Android phones install only apps whose package and key a
verified developer has registered. Play registers your Play apps, so a build with Play's package passes.
A package of its own does not: in Play Console → *Android developer verification* → *Register package
name*, give the package and a friendly name, then *Add key* with the APK's SHA-256 certificate
fingerprint (`apksigner verify --print-certs`). Where that key already signs one of your Play apps, as
the upload key does, Google registers it in about a minute with no proof APK; a new key asks for one
([Google Play, §8](google-play.md#8-register-the-website-build)). Samsung's row then reads *Install available*.

A Connect-shaped app, which shows ads and sells, needs three more things before that first upload:

- **Its consent message in AdMob.** *Privacy & messaging* → *European regulations*: open your message,
  *edit* beside *Your apps*, tick the Galaxy Store AdMob app, give it your privacy policy's URL (*Add
  URL*), then *Publish changes*. A message covers only the apps it names, so until it names this one, the
  Galaxy Store build shows no consent form in Europe.
- **Its package in the portal**, as a `galaxystore` app with the three keys of section 7: the portal
  refuses sign-in, plans and purchase to a package it does not know (`unknown_app`), and Samsung's
  reviewer tries them. Never under `web` as well: a package is one app in the portal, and `web` is for
  the build people download from your website.
- **Its own Android OAuth client, for Google sign-in.** Google knows an Android app by its package and
  signing key, so Play's clients do not serve this build. In Firebase, the Galaxy Store app → *Add
  fingerprint* → the SHA-1 of the key that signs this APK (Play's upload key, `keytool -list -v`): that makes
  the client, in the project of the web client your app asks its tokens for. The portal's row for this
  package takes that same web client in *OAuth client ids*, as the Play row does. Without both, Google's
  sheet fails, and only the portal's password signs in.

---

## 4. Fill in the listing and the review notes

Samsung's [distribution guide](https://developer.samsung.com/galaxy/distribute/distribution-guide)
is what the review checks. The rules a VPN app meets most often:

- **A privacy policy** (3.1.2): its URL in Seller Portal, and shown in the app, which the first
  run's agreement screen does. That is why the Galaxy Store build keeps it on, unlike the Play build.
- **A way in for the reviewer** (1.1.5): an app that needs an account or a key to work needs test
  credentials in the review notes. Give the reviewer an access key to a server of yours.
- **English** (1.3.2): the default language when the app is offered in more than one country.
- **No other stores** (1.3.7): the description and screenshots name no other app store. That includes
  the app's own lists: the release sends your Play phone screenshots (section 5), so no app in a
  split-tunnel screenshot's list is a store; ours shows a *Bank* (`installedApps` in
  `store/screenshots.json`).
- **Local law** (3.4.1): Samsung removes an app from a country whose law forbids it; VPN apps have
  been removed this way.

The form's other pages, and what each asks:

- **App Information**: title, description (up to 12,000 bytes), short description, up to five search
  keywords (no hyphen: Samsung refuses `-` there), icon, screenshots, category, an age
  restriction from Samsung's own scale (0+ for a VPN client whose content is rated *Everyone* on Play),
  **supported languages** (required: the languages of your app's interface), the privacy policy URL,
  the support email and URL. A box that lets Samsung use the app's content to promote it starts ticked.
  - **The icon** is 512 × 512, and Galaxy Store shows it as uploaded, square corners and all, where Play
    rounds its own. Give it rounded corners and a transparent outside: ours is the website's logo, rounded
    as the website shows it, in the brand repo's `store/galaxy-store/icon.png`.
  - **The description** takes no emoji beyond Unicode's basic plane: *Save* answers "The statement
    contains the invalid text" for 🛡 or 📧, while ★ and ✔ pass. Take them out of the Play text.
  - **Each listing language** has its own title, description and short description in the form; the
    release (section 5) gives each its own screenshots too, Play's for that language.
- **Country/Region & Price**: free or paid, and the countries, all ticked at first. Untick any your app
  must not be offered in; mainland China's Galaxy Store has its own licensing.
- **Data Safety**: a five-step questionnaire, Play's in all but its form: the data collected and its
  purposes, the data shared, encryption in transit, accounts and deletion. Give the same answers as
  your Play form. It also asks where the server that stores the data is, picked from Samsung's list of
  countries (the United States is *USA* there). An app that signs in to an account answers that it
  supports account creation, also where the account is made on a web page the app opens, as a
  Connect-shaped app's checkout does, and gives the page where people ask to delete it.
- **Review**: the notes for Samsung's reviewer, in English, up to 4,000 bytes: room for an access key
  inline.
- **Publication**: when the approved app goes live. *Publish Manually* holds it until you press
  *Publish*, so you can check its store page first. The page ends with a required acknowledgment that
  the app may be subject to US export law; an app with encryption needs its export classification in
  order before you tick it.
- **Minor Regulations Management**: whether the app qualifies for an exception to the US states'
  parental-consent laws for minors (Texas, Utah, Louisiana). An app not meant for minors answers
  *Not applicable*. The page has a *Save* of its own, below the answer: the form's *Save* at the top keeps
  nothing there, and *Submit* then refuses an app offered in the United States.

*Submit* checks two more things before the review starts:

- **A Russian listing**, for an app offered in Russia: add languages beside *English (Default)* on
  *App Information* and give each its title, description and short description, the translations of
  your Play listing.
- **Your business registration number**, for the EU's Digital Services Act: *Profile* → *Edit* →
  *Business Registration Number*. A US company can give its D‑U‑N‑S number. Saving the profile asks
  Samsung to confirm it is you, with the account's password or a one-time email code.

To change an app that is waiting for review, *Cancel* beside it on the *Apps* list: it goes back to
*Registering*, with everything you entered, and *Submit* sends it again.

---

## 5. Every release

The Galaxy Store APK goes to Galaxy Store alone, so your GitHub release does not carry it. On a stable
release, the publish run's *publish-galaxystore* job sends it to Seller Portal as the app's update, with
the listing your Play listing has, from your app repository's `fastlane/metadata/android/<locale>/`: each
language's title, description, What's new (`changelogs/default.txt`) and phone screenshots, with the
English short description. It adds a language Play has and your Galaxy listing lacks, and leaves a
language Play doesn't have as it is. Then it submits the update for Samsung's review, which takes from
hours to days. It leaves Galaxy Store alone while a submission there is still in review, and when the live
app already has that version. A prerelease never goes to Galaxy Store.

Samsung reviews every change to an app, text or APK, as one update, so your Galaxy listing follows Play's
with each release, not with a listing publish. Two things differ from Play's listing:

- Samsung refuses emoji outside the basic set (🛡️, 🌍, 📧), so the job leaves them out.
- Samsung refuses a listing that names another store (1.3.7). The job stops when a text does, before it
  sends anything; keep store names out of your texts, changelogs and screenshots.

Once, in your app repository's *Settings* → *Secrets and variables* → *Actions*:

| Name | Kind | Value |
| --- | --- | --- |
| `GALAXYSTORE_SERVICE_ACCOUNT_ID` | Secret | the Service Account ID from *Assistance* → *API Service* (section 7) |
| `GALAXYSTORE_PRIVATE_KEY` | Secret | that account's private key, the whole PEM file |
| `GALAXYSTORE_CONTENT_ID` | Variable | your app's Content ID, the 12 digits Seller Portal shows beside its name |
| `GALAXYSTORE_GMS` | Variable | `Y` when the APK uses Google services (AdMob, Firebase, Google sign-in), else `N`, as your binary's *Google Mobile Service* answer |

Without the variable the job doesn't run; without the key it only warns. The run also keeps the APK as
the artifact `<app>-android-samsung-apk`, for as long as your repository keeps artifacts: to upload one
by hand, download it from the run's *Artifacts* list and add it in Seller Portal as the app's new binary.

Opening the app's **Update** in Seller Portal starts an update draft, even when you save nothing; the app
stays on sale, and the next release's job takes that draft over.

---

## 6. What the Galaxy Store build does differently

Galaxy Store allows no update from outside the store (1.1.8) and no download of other APKs (3.2.2):

- Its **update check asks Galaxy Store** which version it has for sale and, when that one is newer, opens
  the app's Galaxy Store page, where the person updates; it reads no feed and downloads nothing. It keeps
  the Play build's timing: three days for the store's own update first, then the page, and at most once a
  week after that. Only the screen differs, as Samsung has no update screen to show inside the app.
  Samsung documents no update API, so the check reads the store website's own data: should that
  change, the app simply offers no update. That data lists one version for every device, so give the
  app **one binary** in Seller Portal and release each update to everyone at once: a device the listed
  binary does not fit would be sent to a page with no update for it.
- Its **review prompt is Galaxy Store's**: Samsung's review broadcast asks the store whether the person
  may review, and opens its review screen.
- Both come from `VpnHood.AppLogic.Stores.GalaxyStore`, which also names Galaxy Store in the app's
  manifest, as Android 11 and later hide an app no manifest names.
- Its first run shows **the agreement screen**, as the website build's does: Galaxy Store's install
  takes no acceptance of your terms.
- A Connect-shaped app **shows ads as its Play build does**, through an AdMob app of its own, which
  AdMob links to the Galaxy Store listing by its package: its id in the head's project
  (`VhAdMobApplicationId`), its units in the settings (`AdMobSamsung…`). Its ads are not personalized
  unless the person has answered Google's consent form (`personalizationRequiresConsent`), as Galaxy Store
  allows no ads based on user data without the person's yes (3.1.7). It **sells as its Play build
  does**: the store's own checkout, Samsung In-App Purchase (`VpnHood.AppLogic.Stores.GalaxyStore.Billing`),
  beside a typed code, and its account signs in with Google as on Play
  (`VpnHood.AppLogic.Accounts.Google.Android`), or with the portal's password. Samsung recommends its
  in-app purchase (1.1.10); the listing says that the app shows ads and how it sells (1.3.4). Section 7
  sets it up.

---

## 7. Sell with Samsung In-App Purchase

Your portal checks each purchase with Samsung, as it checks Play's with Google. What only you can do,
once Samsung has made you a commercial seller (section 1):

1. **Seller Portal → Assistance → API Service:** accept the API terms, **Create Service Account** with
   *Publishing & ITEM* (Samsung shows its private key once: download it), and **Create an IAP Key** (its
   public key verifies Samsung's notifications; making another voids it). The portal needs all three:
   the account's ID, its private key and the IAP public key. Your WHMCS's `vpnhoodiap` addon takes them
   as a `galaxystore` app; its guide, `docs/IAP-GALAXY-STORE.md` in
   [VpnHood.WHMCS.Iap](https://github.com/vpnhood/VpnHood.WHMCS.Iap), has every field.
2. **A binary with Samsung IAP in it, first:** Seller Portal takes in-app products only for an app whose
   binary has Samsung IAP. Upload your next release's APK as an update (*Updating*) before you add them.
3. **The subscriptions:** the app's *In App Purchase* tab, one item per plan, with the product IDs your
   Google Play subscriptions have, so your portal maps both stores' purchases to the same plans. For
   each item, its more menu → *Instant Server Notification Url (ISN)* → your portal's webhook URL for
   the `galaxystore` app. Samsung posts only to ports 443 and 80.
4. **License testers:** *Profile → License Test*. While the app is *Registering* or *Updating*, a Debug
   build buys in Samsung's test mode, which charges them nothing; a release build never does.

Samsung IAP needs Galaxy Store on the phone and a Samsung account signed in to it, which every Galaxy
phone has. The person manages the subscription in Galaxy Store (*Menu → Subscriptions*); the app's
*Manage* opens its page there.
