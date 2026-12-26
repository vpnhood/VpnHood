# Google Play — the steps only you can do

Everything on this page happens in a browser, by hand, in **your** Google accounts. The pipeline can
upload builds and update the listing text and screenshots, but only after the app exists, its first
build has been uploaded by hand and the paperwork below is done.

Work through it in order. Come back to [start here](README.md) when you are done.

---

## 1. Open the developer account

Register at the **Google Play Console** (one-off fee, currently about 25 USD). Google then verifies
your identity: your legal name or company details, address and phone number. For a company account
this includes a **D‑U‑N‑S number**, the same one Apple asks for.

Register as an **organization**, not an individual. Google
[requires an organization account](https://support.google.com/googleplay/android-developer/answer/13634885)
for an app that uses Android's VPN service, as Apple does for a VPN app. It also spares you the
closed testing with a minimum number of real testers that Google asks of a new personal account
before production access.

If you plan to sell subscriptions, also set up a **payments profile** with your bank and tax
details. Until that exists, you cannot create products.

---

## 2. Create the app

In Play Console → **All apps → Create app**. You choose:

- the app **name** shown on the store,
- default language, app-or-game, and free-or-paid — a **free app can never be switched to paid
  later**, so if in doubt choose free (an app with in-app subscriptions is still "free"),
- the declarations Google asks for up front.

Then decide the **package name** (for example `com.yourcompany.yourapp`). Like Apple's identifier,
it is permanent and must match what the pipeline builds. If you also want a version distributed
outside Play as a downloadable file, that build uses a **different** package name so that both can
be installed side by side.

---

## 3. Let Google hold your signing key

Turn on **Play App Signing** (the default for new apps). Google keeps the key that ultimately signs
what users install; the key our pipeline uses becomes your **upload key**.

This matters more than it sounds:

- If the upload key is ever lost or stolen, Google can issue you a new one — recoverable.
- Without Play App Signing, losing your key means you can **never update your app again**. Users
  would have to uninstall and reinstall a differently-signed app.

The pipeline generates and uses that upload key from what you paste into your project's settings —
see [deployment](../cicd/deployment.md). Keep a backup of it somewhere safe and private.

Play asks once, when you create the app, which key it holds: one Google makes (the default), or one of
yours that you upload. The choice cannot be changed later. With Google's key, no APK you sign can ever
match what Play installs, so a Galaxy Store build needs a package of its own, as CONNECT's has. Upload
your own key if your app is to be one app in both stores, each updating the other's install, as CLIENT
is: Play signs it with our key ([Galaxy Store, step 2](galaxy-store.md#2-choose-the-package-name-and-the-key)).

---

## 4. Create the robot account the pipeline uses

Google does not accept your password for automation. Instead you create a **service account** — a
robot with its own credentials — and give it permission to publish your app:

1. In Play Console → **Setup → API access**, create (or link) a Google Cloud project.
2. Create a **service account** and download its **JSON key file**.
3. Back in Play Console, **grant that service account access** to your app, with permission to
   release to the tracks you use and to edit the store listing.

That JSON file is what you paste into your project's settings. Nothing else about Google Cloud
matters for this.

---

## 5. Fill in the store paperwork

Play blocks release until every one of these is complete. All are in the console, under **Policy**
and **Grow → Store presence**:

1. **Store listing** — name, short and full description, graphics. Text and screenshots are
   generated for you and uploaded by the listing publish once your first build is in (section 7);
   the **feature graphic** and **app icon** are yours to supply.
2. **Privacy policy URL** — a working page on your own domain.
3. **App content declarations**, each a short questionnaire:
   - **Data safety** — what you collect and share. Answer from your own app's behaviour, not from
     someone else's form. A build with Firebase Analytics also sends the device's advertising ID
     unless its manifest turns that off (`google_analytics_adid_collection_enabled` set to false):
     while it is on, declare Device or other IDs as collected for analytics.
   - **Content rating** — honest answers for a VPN put it in a mature category.
   - **Target audience** — a VPN is not for children; saying otherwise triggers extra rules.
   - **Ads** — declare whether your app shows ads. A build with AdMob asks people in the EEA, the
     UK and Switzerland for their consent before its first ad, with Google's own form, and its
     Privacy page offers the way back to the answer. The form is yours to create and publish: in
     AdMob → **Privacy & messaging → European regulations**, for your app. Until one is published,
     nothing is asked and AdMob serves only limited, unpersonalised ads there; once it is, apps get
     it within the hour. Its styling colours only the title, the buttons and the links: Google's own
     text stays dark gray, so keep the background light (AdMob also refuses colours too faint to read).
   - **Permissions** — a VPN app uses Android's VPN service, and Google asks you to justify it
     ([VpnService policy](https://support.google.com/googleplay/android-developer/answer/12564964)).
     Answer plainly: the app is a VPN and routes the user's traffic on request. The form takes a link
     to a video, 90 seconds at most, of the app being opened and the VPN in use, and your store
     listing must say that the app uses Android's VpnService. If the app collects personal data, it
     must also say so itself, before it collects any, on a screen with a button to accept, and a
     second video shows that screen. The app's first-run summary is that screen
     (`IsLicenseAgreementRequired`, on unless you turn it off): put your text in it. The app also asks
     for Android 17's local network permission (Nearby devices), which Google may ask you to declare
     too: the app reaches the user's own devices on their request alone - a phone or computer that
     pairs with it to set it up, as a TV needs, and a server or proxy the user runs on their own
     network.
4. **Countries and regions** — choose where the app is available. Several countries restrict or ban
   VPN apps; the reasoning we use for Apple applies equally here:
   [territories](../legal/developer/APP_STORE_TERRITORIES.md).

---

## 6. Subscriptions

Skip if your first release is free.

In Play Console → **Monetize → Products → Subscriptions**, create one product per plan. Each needs a
**product id that exactly matches** what your billing portal expects — the app carries no fallback
list, so a mismatch means the plan simply cannot be sold. Give each a base plan, a price, and a
description.

To receive renewals, cancellations and refunds, set up **real-time developer notifications** so
Google can call your billing portal. Add **license testers** (Play Console → Setup → License
testing) so you can buy your own subscriptions without being charged.

The Play build sells through Play and never shows your access key's own shop link (`pur_url`), as
Play's payments policy forbids sending a buyer out of the app. Where Play allows it, as for users in
Russia, add a client policy for those countries that lists the store too: `"sts": ["googleplay"]`. The
Play build takes that policy there, before one for any store, and shows its shop in those countries
alone.

---

## 7. The first release

Google's publishing API works only on an app that already has a build, so the first one goes in by
hand, and the pipeline takes over from the second:

1. **Build it in the pipeline, upload it by hand.** Publish the app as a **pre-release** with the
   Google Play upload turned off (`publish_play` off), then download the Google build (the
   `…-android-google-aab` file of that run) and upload it in Play Console → **Test and release →
   Testing → Internal testing → Create new release**. Keep it a test release: install it on a real
   phone before anything reaches the public.
2. **Publish the listing.** With a build in, the listing publish can fill in every language's text
   and screenshots. Play sends no release to review while the listing is incomplete.
3. **Send it for review** in Play Console → **Publishing overview**. First reviews of a VPN app take
   longer than average and can come back with policy questions rather than technical ones.
4. **From then on, the pipeline uploads.** A pre-release goes to a **testing** track, a normal release
   straight to **production**. Roll out gradually: the publish step accepts a percentage, and a bad
   release caught at 5% is a much smaller problem than one at 100%.

---

## 8. Register the website build

Skip if you only publish on Play.

If you also hand out the app as a downloadable file (the website build from step 2), Android needs to
know it is yours. Google calls this **Android developer verification**: certified Android phones
refuse to install an app whose package name is not registered to a verified developer. Google is
[switching it on in stages](https://developer.android.com/blog/posts/android-developer-verification-2027):
since September 30, 2026 for what seven app stores install in four countries, and from January 2027,
over several months, in every country and for every source, your website too. People can still install
an app that is not registered, but only after turning on
[a setting that takes 24 hours](https://support.google.com/android/answer/17588095), and without it
the app can no longer update either.

Your Play apps are registered for you. The website build is not, because its package name is
different. In Play Console → **Android developer verification → Register package name**:

1. Enter the website build's package name and a friendly name.
2. **Select key.** If the website build is already out there, Google lists the signing key it has
   seen on it — pick that one. It must be the key your pipeline signs the website build with.
3. **Sign and upload an APK** to prove you hold that key. Google asks for it only when phones have an app
   of that name already: [register the name before you hand the build out](https://support.google.com/android-developer-console/answer/16640821),
   and the key's SHA-256 fingerprint is enough. Google shows a short snippet for your account. Put it in a file named `adi-registration.properties` in the `assets` folder of any app
   with the same package name — an empty app is fine — build it in release mode, sign it with that
   key, and upload it. Only the public half of the key reaches Google, and this APK is never
   published.

The status moves from *In review* to *Registered*, usually within minutes. It is a one-off: you
register again only for a new package name or a new signing key, never per release.

**Its updates.** The website build downloads and installs its own update. It reads the feed for its
phone's processor under `UpdateInfoBaseUrl` in your private appsettings: `<title>-android-web.json`,
or on an arm64 phone `<title>-android-web-arm64.json`. The release publishes both with their APKs,
and refuses to publish one without the other.

---

## 9. See the in-app update before a release

Optional. The app asks Google Play whether there is an update and shows Play's own update screen.
To watch it happen before a real release, use Play's **internal app sharing**, Google's own way to
test it. Nothing reaches a track or a user.

1. In Play Console → your app → **Test and release → Internal app sharing**, under *Manage
   testers*, choose who may download. "Restrict access to email lists" with no list selected lets
   nobody in, and the phone then says only *Item not found*.
2. Upload two builds of the app at
   [play.google.com/console/internal-app-sharing](https://play.google.com/console/internal-app-sharing),
   the second with a higher version code. Any signing key will do, a debug build too: Google signs
   both with a key of its own for sharing.
3. On the test phone, the Google account must have installed your app from Play once; Play offers
   in-app updates only to an account that owns the app. In the Play Store, Settings → About → tap
   *Play Store version* seven times, then General → Developer options → turn on **Internal app
   sharing**.
4. Install the first build from its link. Open the second build's link but **do not** tap Update
   there. Open your app: Play now offers the second build, and the app shows Play's update screen.

---

## 10. Android TV

Skip if your app is for phones only.

The app runs on an Android TV as it is built: a TV's launcher shows it with its banner, and it needs
no touchscreen. Google reviews it for TVs on its own, against its TV quality guidelines, and TVs can
install it only once that review passes. Have what the reviewer sees ready first:

1. **TV screenshots** in your listing, of the app as it is now: Google refuses pictures of an older
   version.
2. **App content → App access:** the reviewer holds a remote and nothing else. Say how to use the
   app with it, and how an access key reaches the TV without being typed there: through the app's
   Remote Access page, from a phone or computer on the same network. The instructions take 500
   characters, fewer than an access key, so link the key from a page the reviewer can open, and
   confirm that the instructions give full access, which Play requires.
3. **Advanced settings → Form factors:** add Android TV and opt in. The opt-in waits in the console
   for your Submit, but the pipeline's next upload or listing run can send it to review along with
   whatever else waits there, so opt in once steps 1 and 2 are done.

---

## 11. Afterwards

Later releases are one button: the pipeline builds and uploads them, and never the listing. Google
reviews a listing change together with a release, as one submission, and a listing change can hold
the release in review for days. So publish the listing by hand, once the release is live (its new
version shows on your store page), and never while a release is in review. You return to the console
only when Google asks you to re-confirm a declaration, or when you change something that needs review.

**Send nothing while a version is in review.** An upload takes the place of the version under review and
starts its wait again.

One recurring chore: Google raises the minimum Android version it accepts every year. When that
happens the pipeline needs a settings change — not something you can fix in the console.
