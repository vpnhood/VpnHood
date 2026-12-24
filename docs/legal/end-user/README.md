# End-user legal documents

The privacy policies and terms of use VpnHood's own apps show their users: **binding, user-facing
legal texts**, not developer guidance (that lives in [../developer/](../developer/)). They describe
VpnHood's apps, servers and analytics, under VpnHood's name.

**Forkers:** these are not yours to ship. Your app needs its own privacy policy and terms of use, on
your own website, describing what your build sends and to whom; the app links to them from its
settings (`Links.PrivacyPolicy` and `Links.TermsOfUse` in its appsettings).
[../developer/APP_STORE_PRIVACY.md](../developer/APP_STORE_PRIVACY.md) walks through the store
questionnaires.

Whoever keeps a policy, VpnHood or a fork, keeps two places true together, the website and the app:

- **The policy follows the code.** When a change alters what the app collects or sends, the policy
  changes with it, and so does its `Effective:` date: stores and regulators care about *when* a
  policy changed. [../developer/APP_STORE_PRIVACY.md](../developer/APP_STORE_PRIVACY.md) analyses
  what the app actually collects; the two must never disagree.
- **The app's own words follow the policy.** The app describes its data in its own words too, and a
  fork shows VpnHood's until it replaces them: the Privacy page's notice and the settings'
  descriptions (`ANONYMOUS_TRACKER_NOTICE`, `ALLOW_ANONYMOUS_TRACKER_DESC`, `PRIVACY_DESC`,
  `AD_PRIVACY_OPTIONS_DESC`), the
  account-deletion words (`DELETE_MY_ACCOUNT_DESC`, `CONFIRM_DELETE_ACCOUNT_DESC`, the
  `DELETE_ACCOUNT_*` notes) and the first-run summary the app names by `PrivacyConsentAssetName`
  (`privacy-consent-client.md`, `privacy-consent-connect.md`). A zip of the fork's own ahead of the
  UI's (`AppOptions.UiZipAssets`) replaces them, file by file. A summary may leave things out; it
  never says otherwise.

Currently here:

- [vpnhood-client-privacy-policy.md](vpnhood-client-privacy-policy.md) — VpnHood! CLIENT (the app only; CLIENT is bring-your-own-key, so server behaviour is out of its scope)
- [vpnhood-client-terms-of-use.md](vpnhood-client-terms-of-use.md) — VpnHood! CLIENT licence and acceptable-use terms
- [vpnhood-connect-privacy-policy.md](vpnhood-connect-privacy-policy.md) — VpnHood! CONNECT (app **and** our servers, since CONNECT only uses ours)
- [vpnhood-connect-terms-of-use.md](vpnhood-connect-terms-of-use.md) — VpnHood! CONNECT licence, service, billing, and acceptable-use terms
- [vpnhood-manager-privacy-policy.md](vpnhood-manager-privacy-policy.md) — VpnHood! MANAGER
- [vpnhood-manager-terms-of-use.md](vpnhood-manager-terms-of-use.md) — VpnHood! MANAGER terms of use
- [vpnhood-manager-rented-servers-terms.md](vpnhood-manager-rented-servers-terms.md) — VpnHood! CLOUD terms of use, for the servers we host for a project in MANAGER (the file keeps its first name)
- [vpnhood-id-privacy-policy.md](vpnhood-id-privacy-policy.md) — the VpnHood ID, the account people sign in to VpnHood's services with (id.vpnhood.com); its sign-in pages link to it
- [vpnhood-id-terms-of-use.md](vpnhood-id-terms-of-use.md) — VpnHood ID account and acceptable-use terms
- [vpnhood-seller-privacy-policy.md](vpnhood-seller-privacy-policy.md) — VpnHood! SELLER, the hosted service for running a project that sells (seller.vpnhood.com), for the people who own a project or work in one; a seller's own customers are under that seller's policy. Until 2026-11-24 it was VpnHood! STORE's, in `vpnhood-store-privacy-policy.md`
- [vpnhood-seller-terms-of-use.md](vpnhood-seller-terms-of-use.md) — VpnHood! SELLER terms for a project's owner and team, with the data-processing terms for what a project holds about its customers. Until 2026-11-24 they were VpnHood! STORE's, in `vpnhood-store-terms-of-use.md`
- [vpnhood-builder-privacy-policy.md](vpnhood-builder-privacy-policy.md) — VpnHood! BUILDER, the hosted service for designing and building a VPN app of one's own brand (builder.vpnhood.com), for the people who make an app there; the people who use that app are under its publisher's policy
- [vpnhood-builder-terms-of-use.md](vpnhood-builder-terms-of-use.md) — VpnHood! BUILDER terms for an app's publisher, with the data-processing terms for the updates we hand out to installed apps
- [website-privacy-policy.md](website-privacy-policy.md) — the VpnHood website, www.vpnhood.com (analytics, delivery, email)
