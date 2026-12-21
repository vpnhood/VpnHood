# VpnHood! CONNECT - Privacy Policy

*Effective: 2026-12-21.*

**OmegaHood LLC** ("we", "us", or "our") is the controller of the data described in this policy. This policy applies to the official **VpnHood! CONNECT** app and to the VPN servers we operate. Unlike VpnHood! CLIENT, CONNECT comes with its own built-in access and does not let you add another provider's server, so the servers you use are ours and this policy covers them.

This policy describes what the app collects, what it never collects, and what our servers record. We do not use or share your information except as described here.

We never sell your data on any platform. In the App Store build, none of it reaches a third party at all, except where a legal obligation described below requires it.

## What VpnHood! CONNECT Collects

Except on Apple devices, the app can collect **pseudonymous usage and diagnostic data** and send it to Google Analytics, through Firebase on the Google Play and Galaxy Store builds. It is linked to the Client ID described below and, on the Google Play build, to your device's advertising ID, not to your name or contact details. Examples are how often the app is launched, which screens are used, the operating system version, connection results, and the technical text of error messages. While analytics is on, our VPN servers also report the usage of your connections to Google Analytics, linked to the same Client ID. The App Store build, for iPhone, iPad and Apple TV, does not load Google Analytics or Firebase, and its connections are not reported.

Some data depends on **where you installed the app from**, because those builds contain different components:

| | App&nbsp;Store (iPhone, iPad, Apple&nbsp;TV) | Windows, Linux | Google&nbsp;Play (Android) | Galaxy&nbsp;Store (Android) | Our&nbsp;website (Android) |
| --- | --- | --- | --- | --- | --- |
| Pseudonymous analytics | no | yes | yes | yes | yes |
| Crash reports | no | no | yes | yes | no |
| Advertisements | no | no | yes | yes | no |
| Optional sign-in and purchases | yes | yes | yes | yes | yes |

### Your Client ID

The app identifies itself with a **Client ID**. It is never your device's serial number, phone number, or advertising ID, and it is never sent in its raw form — what leaves your device is a one-way hash that also mixes in the app's identity, so two VpnHood apps on the same device have unrelated Client IDs, and we never receive or store the value it was built from.

What that underlying value is depends on your platform:

- **Android** — derived from the Android ID, a value Android gives the app, so it **stays the same if you reinstall the app** and changes when the device is factory reset.
- **Apple devices, Windows, and Linux** — a random value created inside the app when it first runs. On Apple devices, deleting and reinstalling the app produces a brand-new Client ID; on Windows and Linux it is kept with the app's data, so updating or reinstalling the app keeps it. A Windows installation updated from an earlier version keeps the Client ID it had, which was derived from your Windows user account.

The Client ID labels analytics on builds that support analytics and is sent to our VPN servers for session management, quotas, and abuse prevention.

### You can turn analytics off

On builds that support analytics, it is controlled by **Settings → Privacy → "Share anonymous usage data"** in the app. It is on by default, except in the European Economic Area, the United Kingdom and Switzerland, as your device's region setting or your connection tells: there it stays off until you agree, and the app asks you once, with a box you tick yourself. The Microsoft Store edition asks so everywhere. Turning it off stops analytics events **and crash reports** from being sent, takes effect immediately, and is remembered for later launches; what our VPN servers report stops from your next connection. Turning it off also keeps the ratings you give in the app out of the analytics; your last rating, without any text you added, still reaches our servers with your next connection, so the app stops asking for one (see [Log Data](#log-data-our-vpn-servers)). The App Store build has no analytics collection to turn on.

### Technical information

On builds with analytics, when analytics is on, the following is collected:

- Client ID (the identifier described above)
- Your device's advertising ID, on the Google Play build, so Google can tell which of our ad campaigns an install came from; you can reset or delete it in your device's ads settings
- Where the app was installed from, on the Google Play build: the store listing or link that led to the install
- VpnHood version
- Country, from your device's region setting or your connection — never a precise location
- Language
- OS name and version
- Device model (if applicable)
- Device architecture and browser engine
- Session start time and duration, how long the app takes to open, and the app screens you visit
- Connection results — the server location you chose, whether the connection succeeded, and the server address used
- Usage totals: the amount of VPN traffic and the number of connections, never what they carried; our VPN servers report them too, with the server used and the access key's identifier and name
- Ad results, on the Google Play and Galaxy Store builds: which ad network served an ad, and whether it was shown, clicked, closed, or failed
- A rating you give in the app, with any text you add
- Error messages shown by the app (their English technical text)

### Crash reports (Google Play and Galaxy Store builds)

The Google Play and Galaxy Store builds send automatic crash reports through Google Firebase Crashlytics. A crash report contains the technical details of the failure and device information; it never includes your browsing activity or the content of your traffic.

Crash reports follow the same switch as analytics, though turning it off takes effect for them the next time the app starts. Your choice is remembered from one launch to the next.

### Advertisements (Google Play and Galaxy Store builds)

The Google Play and Galaxy Store builds show advertisements, including rewarded ads you may choose to watch to extend a session. Ads are delivered by **Google AdMob**, which collects its own data under Google's policies to select and measure ads. Through AdMob, other advertising companies may bid to show an ad: to bid, they receive data about the ad request, such as the device's model, an approximate location and, where you allow it, its advertising ID, and they use it under their own policies. Neither AdMob's data collection nor theirs is controlled by the analytics switch; the ad results our analytics record (above) are. Ads are not shown in every country. You can limit ad personalisation in your Google account settings and in your device's ads settings.

In the European Economic Area, the United Kingdom and Switzerland, the app first asks you, in Google's own form, whether AdMob and the companies bidding through it, which the form names, may use your data for ads, such as to personalise them. If you say no, you still see ads, but they are not personalised. You can change your answer at any time in **Settings → Privacy → Ad privacy choices**.

On the Galaxy Store build, ads are personalised only if you say yes in that form; everywhere else, it shows only ads that are not personalised.

### Optional sign-in and purchases

You can use the app without an account. Signing in is only ever needed to buy or restore a subscription. Every build can sign in with an email address and a password on our account website, and the App Store, Google Play and Galaxy Store builds also offer Sign in with Apple or Google:

- **App Store build (iPhone, iPad and Apple TV)** — **Sign in with Apple**. We receive your **email address**, which may be a private relay address that Apple generates for you (`…@privaterelay.appleid.com`) if you choose to hide your real one; a relay address works exactly as well for us. Payments are processed by **Apple**; we never see your card details.
- **Google Play build (Android)** — **Sign in with Google**. We receive your **email address and basic public profile information** from Google. Payments are processed by **Google Play**; we never see your card details.
- **Galaxy Store build (Android)** — **Sign in with Google**. We receive your **email address and basic public profile information** from Google. Payments are processed by **Samsung**, through Galaxy Store; we never see your card details.
- **Windows, Linux, and our website's Android build** — the email address and password of your account on our website. The app lists the plans and you buy on our website, where payments are processed by our payment providers; we never see your card details.

In every case we store that email address with your account so your subscription follows you across your devices, and you can delete it at any time — see [Delete Your Account](#delete-your-account).

When the app talks to our account website, the website logs each request with its time and your IP address, and keeps that log for **30 days** to protect sign-in against abuse and to look into faults. The website also keeps your account's history — your sign-ins and the changes made to the account, each with its time and IP address — for as long as the account exists; deleting the account erases it.

When you write to our support, we keep your messages, with your email address and the IP address you wrote from, to answer you and to look back on earlier requests. Deleting your account deletes them, including those you sent from its email address without signing in.

## Log Data (our VPN servers)

When you connect, our servers record what any VPN server must see to run the service:

- Your Client ID and the access your app uses to connect
- Your app ID and version, operating system and browser engine, the server location you chose, and the country we look up from your IP address
- The rating you last gave in the app, if any, without its text, so the app stops asking for one
- The amount of traffic (bytes sent and received), used for accounting and quotas
- Your IP address and connection activity — the time, your client endpoint (IP address & port), and the port each connection goes to — kept in server log files for **30 days** from the moment each entry is written, then deleted. These log files are never backed up. If our hosting provider forwards a "Notice of Claimed Infringement," we use them to trace the connection back to whoever made it, so we can notify or suspend them. Free use has no account behind it to suspend, so there the address itself is the only thing that lets us stop the abuse — which is why we keep it.

**One exception to the 30 days.** If we receive a legal preservation request, or a claim we have to defend, the records it covers stop expiring until the matter is resolved. That is the only thing that keeps an entry past its 30 days, and it applies whether or not the account behind it still exists — destroying records after being formally put on notice is not something we are permitted to do.

**Important!** We do not record your browsing. Our servers never inspect your traffic for the domains or URLs you visit, and we do not record the addresses your connections go to: the connection records above keep a connection's port and, in place of its address, a token that cannot be turned back into it, like those in the diagnostic logs below. Our code is open source, so you can verify this for yourself.

**BitTorrent.** Some of our servers refuse BitTorrent traffic, as it gets their addresses reported and blocked. They recognise it by how its messages begin, never by the sites you visit or what is shared. The connection records above mark a connection refused this way.

**Diagnostic logs.** Apart from the connection records above, our servers keep technical logs used to find faults — failed connections, protocol errors, and the like. These are kept for **30 days** from the moment each entry is written, then deleted, and they are never backed up. They also note each session you start, with your IP address, as the connection records do.

Other network addresses in them are replaced by tokens that nobody, including us, can turn back into addresses. Local network addresses stay readable, as they identify nobody.

When you use the **Split Domain** feature, the app reads domain names on your device to decide which traffic to send through the VPN. That happens inside the app, on your device, and is never sent to us.

Connection activity stays only in server log files; it never enters our database. Our database keeps the rest of what is listed at the start of this section, linked to your Client ID. We also count these records together to see how the service is used, on every platform, Apple devices included; that stays with us and is shared with no one.

## Delete Your Account

If you have signed in, you can permanently delete your account at any time:

- **In the app**: Account page → **Delete my account**.
- **Without the app**: follow the steps on our [account deletion page](https://www.vpnhood.com/user-account-deletion-request/).
- **By email**: if you can do neither — you only ever signed in in the app, so our website has no
  password for you — write to **[legal@vpnhood.com](mailto:legal@vpnhood.com)** from the address you
  sign in with, and we delete the account for you.

Deletion applies everywhere at once: you are signed out on all devices, your sign-in identity and
email address are erased, and there is no way to restore the account — signing in again later
creates a new, empty one. Premium granted by the account ends with it on every device; a device
that is offline or not in use at the time notices the next time it reaches our account website. A premium
code you bought is still yours — it keeps working until the period you paid for ends, and anyone
you shared it with is unaffected — but a code the account had applied for you leaves your devices
together with the account: enter it again, or import it into a new account, to keep using it. A
code you typed in on a device that is not signed in stays on that device untouched.

**Nothing blocks a deletion.** If you bought services on our website, their billing is cancelled at
the end of the period already paid for, so no further invoice is generated and nothing you paid for
is cut short; unpaid invoices are cancelled and your stored payment method is removed.

**Save your codes before you delete.** The confirmation screen lists nothing and nothing is
emailed to you on the way out: after deletion we can no longer look your codes up for you. A copy
you already hold — the order email that delivered a code you bought, or one saved from the client
area — is the way back that always works, on any platform, years later.

What deletion does **not** do:

- It does not cancel an app-store subscription. Subscriptions are billed by the store where you
  purchased them, and only you can cancel one, in that store — before or after deleting. A
  subscription that is still running remains yours: create a new account and use
  **Restore purchase** to attach it again.
- **A subscription whose payment has failed is still open.** It looks finished, but the store can
  revive it and start charging again once the payment method works. Deleting the account does not
  change that — cancel the subscription in the store if you do not want it back.
- It does not erase invoices, and does not strip the name off them. We are legally required to
  keep financial records, and a financial record has to say who bought — so invoices keep the name
  they were issued with. They are kept because tax law requires it, for
  as long as that law requires, and are used for nothing else: not for support, not for marketing,
  only to satisfy that legal obligation. The notices our payment processors send us about a
  payment are kept with its invoice, for the same reason and as long.
- **It does not erase everything the same instant.** Connection records already written to our
  server log files run out their own 30 days, and residual copies may remain in our backups and
  system logs for a limited period. Records held under a legal preservation request are kept until
  the matter is resolved.

Companies that processed your data in their own right — your sign-in provider, the app store that
billed you, and payment processors — retain their own records under their own published policies.

Separately from deletion: if we refund a purchase made **on our website** in full, we keep a
pseudonymous one-way hash of the refunded account's email address for up to **24 months**, used only
to evaluate future refund requests (fraud prevention). It is a one-way hash: it cannot be turned back
into your address, but checked against a given address it shows whether that address was refunded
before. It survives account deletion. Partial refunds
are not recorded, and refunds of app-store purchases are decided by the store and leave no such
record with us.

## Service Providers

These companies process data on our behalf or in their own right, and only for the purposes described above:

- **Google LLC** — Google Analytics, through Firebase on the Google Play and Galaxy Store builds (pseudonymous analytics and ratings, builds other than the App Store's, and the advertising ID, Google Play build), Firebase Crashlytics (crash reports, Google Play and Galaxy Store builds), Google Forms (feedback you choose to send), AdMob (advertising, Google Play and Galaxy Store builds), Google Sign-In (optional accounts, Google Play and Galaxy Store builds), and Google Play billing (purchases, Google Play build)
- **Apple Inc.** — Sign in with Apple and App Store billing (optional accounts and purchases, App Store build)
- **Samsung Electronics Co., Ltd.** — Galaxy Store billing (purchases, Galaxy Store build)
- **Advertising companies bidding through AdMob** — data about each ad request, to bid for and measure ads (Google Play and Galaxy Store builds); Google's consent form names them
- **Hosting and payment providers** — infrastructure needed to run the VPN and account services, and payment processing for website purchases

They are obliged not to use the data for any purpose other than the one we assign them, except where they act as independent controllers under their own published policies (advertising and payments).

## Why We Process Data

Where data-protection law requires a legal basis, we rely on:

- **performance of a contract** to provide VPN sessions, accounts, subscriptions, support, and purchases you request;
- **consent**, where the law requires it, for analytics and crash reports, and for the use of your data for ads by AdMob and the companies bidding through it; you may withdraw it at any time by turning analytics off, or under Ad privacy choices. Where the law permits opt-out analytics instead, we rely on the legitimate interests below;
- **legitimate interests** in securing the Service, enforcing quotas, preventing fraud and abuse, diagnosing faults, improving reliability, and counting from our servers' own records how the Service is used; and
- **legal obligations and legal claims** for tax and accounting records, lawful requests, preservation duties, and establishing, exercising, or defending claims.

## How Long We Keep Data

Connection logs, diagnostic server logs and the account website's request log are kept for 30 days, subject to the legal-preservation exception described above. Account information is kept while the account exists and is deleted as described under "Delete Your Account". Invoices are kept for the period required by tax law, and the refund-prevention hash described above is kept for up to 24 months. Analytics is kept under the retention setting configured for our Google Analytics property and is then deleted or aggregated. Feedback, a message, or a log you send us is kept until the issue is resolved and then only as long as reasonably needed for support, security, or a legal claim.

## International Transfers

We are based in the United States, and our providers may process data in the United States and other countries. Where required, transfers from the European Economic Area, United Kingdom, or Switzerland use a recognized safeguard, such as an adequacy decision or approved standard contractual clauses.

## Your Privacy Rights

Depending on where you live, you may ask to access, correct, delete, restrict, or receive a copy of your personal data, or object to certain processing. You may withdraw consent without affecting earlier lawful processing. You may also complain to your local data-protection authority. We do not sell personal information, and outside advertising we do not share it for cross-context behavioural advertising. In the Google Play and Galaxy Store builds, ad delivery by Google AdMob may count as "sharing" under some laws, including California's; you can limit ad personalisation in your Google account settings and in your device's ads settings, and no other build contains advertising. To exercise a right, contact us below; we may need to verify your request.

## Android Permissions

The `QUERY_ALL_PACKAGES` permission is used to allow the user to select which apps are allowed/disallowed to use the VPN.

## Children's Privacy

Our services are not directed to anyone under the age of 18. We do not knowingly collect personal information from anyone under 18. If we discover that a minor has provided us with personal information, we immediately delete it from our servers. If you are a parent or guardian and you are aware that your child has provided us with personal information, please contact us so that we can take the necessary actions.

## Client Feedback & the App's Log

Sending feedback opens our feedback form, on Google Forms, in your browser. The app keeps a diagnostic log file on your device and sends it nowhere: you can read it in the app and share it yourself, for example with our support, to help solve a technical issue.

The log file contains basic technical information and never the content of your traffic. Network addresses in it — yours, and those of the servers your device connected to — are replaced by tokens that nobody, including us, can turn back into addresses. Local network addresses stay readable, as they identify nobody. If you switch on verbose diagnostics yourself while reproducing a problem, the file can additionally contain host names in a shortened form. If you turn the tokens off yourself, with the `/log:show-ips` debug command, for example when our support asks you to, the file keeps network addresses, host names and IDs in full, from your next connection until you remove the command.

## Changes to This Privacy Policy

We may update this policy from time to time; the current version is always available on this page, and changes take effect when posted here. Every revision is recorded in our open-source repository — see the [change history of this policy](https://github.com/vpnhood/VpnHood/commits/develop/docs/legal/end-user/vpnhood-connect-privacy-policy.md).

## Contact Us

Questions or privacy requests:

- Mailing address: 8605 Santa Monica Blvd #281050, West Hollywood, CA 90069, USA
- Email: **[legal@vpnhood.com](mailto:legal@vpnhood.com)**
