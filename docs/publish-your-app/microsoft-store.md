# Microsoft Store — the steps only you can do

Everything on this page happens in a browser, by hand, in **your** Microsoft Partner Center account,
except building the package. The Store edition of the Windows app is an MSIX package with a VPN
plug-in; this page takes it from an account to a first submission. After the first release, the
pipeline builds and submits each release's package (step 9).

Work through it in order. Come back to [start here](README.md) when you are done.

---

## 1. Open the developer account

Register at **Microsoft Partner Center** for apps and games, as a **company**. Microsoft verifies the
company — its legal name, address and usually a D‑U‑N‑S number — before you can publish. The name you
register is the publisher name the Store shows under your app.

---

## 2. Reserve the app's name

**Apps and games → New product → MSIX or PWA app**, then reserve your app's name exactly as the app
shows it (`VhAppName`): the Store refuses a package whose display name is not one of the product's
reserved names.

- **Submit within three months.** A reservation with no submission by then is released.
- **Not "EXE or MSI app".** That type is for an installer the Store links to; the Store edition is an
  MSIX, which only an "MSIX or PWA app" product takes.

---

## 3. Put the product's identity into your project

**Product management → Product identity** lists three values Microsoft assigned when you reserved the
name. Copy them into your app's `Directory.Build.props` (`src/apps/<your app>/`):

| Partner Center | Property |
| --- | --- |
| `Package/Identity/Name` | `VhAppMsixIdentityName` |
| `Package/Identity/Publisher` | `VhAppMsixPublisher` |
| `Package/Properties/PublisherDisplayName` | `VhAppMsixPublisherDisplayName` |

You cannot choose them, and the Store rejects a package under any other identity. They do not replace
your app's own identifier (`VhAppIdBase`), which stays what it is on every platform.

---

## 4. Build the upload package

The first package is yours to build; the pipeline builds the later ones (step 9). On Windows, with the
.NET SDK and the Windows SDK, run the Store head's script from your committed code (for the Connect app,
`src/apps/Connect/Connect.Windows.Microsoft`):

    ./_publish.ps1 -store

It writes `bin/Publish-microsoft-store/<name>.msix`: the Release build, under the Store's identity,
with a version ending in `.0` (the Store keeps the last part for itself), and **unsigned** — Partner
Center signs it. Its logos are drawn from the app's icon, `app.ico`, whose 256-pixel picture must be
a PNG; each logo from the icon's smallest PNG picture at least its size, so the small ones show the
icon's small pictures, as Windows does.

**Try it as the testers will** before you submit. The same script without `-store` writes
`bin/Publish-microsoft/<name>.msix`, signed with a development certificate, `dev-certificate.cer`,
beside it. On a clean Windows 11 PC or virtual machine, trust that certificate (Local Machine ›
Trusted People), install the package, and walk your notes for certification (step 5) against your
production servers, the code included. Remove it afterwards.

---

## 5. Fill in the submission

**Start submission** on the product's page opens a draft; nothing reaches Microsoft's review until
**Submit for certification**.

1. **Pricing and availability:** a base price of 0, and **Restrict to specific markets** with every
   market ticked but those a VPN must not be sold in — the reasoning is the same as for Apple:
   [territories](../legal/developer/APP_STORE_TERRITORIES.md). The market list is a dialog: tick,
   then **OK**, then **Save draft**.
2. **Properties:**
   - **Category:** Security → Personal security.
   - **Personal information:** **Yes** — the app sends your server the person's Client ID, the server
     sees their IP address, and analytics run where they are on — with your privacy policy's URL.
   - **Support info:** your account's contact details, which the listing shows as the EU Digital
     Services Act requires. They must work. Because the app asks for `networkingVpnProvider`, also
     choose **Use different details for this app** and enter your support email and website there,
     even if they are the account's. That is the field Microsoft's certification team named when it
     refused this project's CLIENT app for lacking "a valid support contact or a developer website
     URL", while the account's details already held both (step 7).
   - **Product declarations:** untick **"Windows can include this product's data in automatic backups
     to OneDrive"**, on by default: the app's data holds its access keys. **"This product allows users to make
     purchases, but does not use the Microsoft Store commerce system"** follows how the app sells (step 6):
     ticked for your portal's checkout, unticked for the Store's add-ons.
3. **Age ratings:** if the app already has an IARC certificate — Google Play shows its ID under **App
   content → Content ratings** — Partner Center requires it: **I have already completed the
   questionnaire for this app elsewhere**, the ID, **Search**, then **Save**. Otherwise, answer the
   questionnaire honestly.
4. **Packages:** drag in the `.msix`, then **Save**. Validation warns that `networkingVpnProvider`
   needs approval: expected, as the app's tunnel is a Windows VPN plug-in, which needs it.
   - **A new package of the same version:** remove the old one and **Save** before you upload it. A
     draft takes no two packages of one version with different contents ("must be uniquely identified
     by their full names"), and one marked for removal counts until the page is saved.
5. **Store listings:** one listing per language the package declares (the Store head declares
   English); **Manage additional languages** adds others. Microsoft wants the description in every
   language the package declares (Store Policies 10.7). Each needs a description and at least one
   **Desktop** screenshot (PNG, 1366×768 or larger); a short description and up to 7 keywords help
   search — no prices or other publishers' product names among them (10.1.3). Describe the Windows
   edition: it has no per-app split tunneling. An app that works only with something it does not
   include, such as a VPN server and its access key, says so at the start of its description (10.2.4).
   - **Show the edition's own offer.** The Store head connects with the key it embeds
     (`access_key_premium.txt` in your private settings folder) and shows no ads, so locations that
     need an ad are not free here. With a key whose locations are all premium, as this project's
     Connect's, the Store edition is premium-only: neither the description nor a screenshot may
     promise free locations (10.1). Draw its screenshots from a premium-only location list, as the
     App Store's are: a platform's `patchFile` in the
     [store screenshots](../../tools/StoreScreenshots/README.md) tool.
   - **A screenshot is kept once uploaded**, before **Save** and through a reload: remove a stray one
     with its tile's delete icon.
6. **Submission options:** **Don't publish this submission until I select Publish now**, so a
   submission that passes certification waits for you. The page also asks, required, why the app
   needs `networkingVpnProvider`, in at most 500 characters: who publishes it, with your website and
   support email; what the plug-in does with it; and that in an AppContainer it is the app's only way
   to provide a VPN.
   - **No GitHub link.** The reviewers want a working support contact or a developer website in the
     reason itself, and a GitHub link counts as neither. This project's own CLIENT app was refused
     under Store Policies 10.6.3 for a reason whose only link was its GitHub repository, with a
     listing that already showed the account's website and support email. The reason alone is not
     enough either: rewritten to name the company, the website and the support email, it was
     refused again in the same words. Set the app's own support info too (step 2).
   - **Asked once per account.** After Microsoft approved the capability for this project's CLIENT,
     its Connect showed neither the Packages page's warning nor this box. Explain the capability in
     the notes for certification all the same (step 7).
7. **Additional Testing Information** (under **Supplemental info**): the notes for certification —
   how a tester gets premium and connects: **Go Premium**, **I have a Premium Code**, the code,
   **Activate** — and a premium code from your billing portal under **Credentials**, never in the
   notes, which Partner Center asks to hold none. A stored credential shows masked from then on. If
   your access policy grants a trial, say so: a tester who skips the code sees it.
   Open the notes with who publishes the app (the company, its address, website and support email,
   the privacy policy and terms, the app's pages on other stores) and why it needs
   `networkingVpnProvider`. With that and the app's own support info (step 2), this project's CLIENT
   passed on its third try, the same package that was refused twice.

Then **Submit for certification** on the product's page.

---

## 6. Purchases

Skip if your app sells nothing.

The Store edition sells in one of two ways, its head's billing provider:

- **Your portal's checkout**, as the website edition: the app opens your billing portal's checkout
  in the browser (`PortalWebBillingProvider`, with `isPurchaseUrlSupported: true`). Microsoft lets a
  non-game app on PCs sell through its own payment system, with no Store Fee (Store Policies 10.8.1 and
  10.8.6, App Developer Agreement 5(e)). It needs no add-ons and no payout and tax setup in Partner
  Center. VpnHood! CONNECT's Store edition sells this way.
- **The Store's subscription add-ons**, as the Google Play head sells through Play
  (`MicrosoftStoreBillingProvider`, with `isPurchaseUrlSupported: false`), paid with the Store's own
  payment; the rest of this step is about them.

With the add-ons, your billing portal's IAP module turns each purchase into an order. Microsoft gives
the app no receipt: before the purchase the app asks your portal for a service ticket, and after it the
app makes a Store ID key with that ticket and the signed-in account's id, which the portal reads the
buyer's subscriptions with. The first account a subscription is redeemed into keeps it. The portal's
side is the IAP module's
[Microsoft Store setup](https://github.com/vpnhood/VpnHood.WHMCS.Iap/blob/main/docs/IAP-MICROSOFT-STORE.md).

- **The add-ons:** **Add-ons** › **Create a new add-on** › **Subscription**, one per plan, with its
  period, price, markets and listing; they go through certification as the app does. Map each one's
  Store ID on the IAP module's Catalog tab. Have them published, and the portal ready, before the
  first package that sells through them goes live: until then that package sells nothing.
- **The app that reads purchases:** an Entra app in your tenant, its client ID under the product's
  **Services** › **Product collections and purchases**, its secret in the IAP module.
- **Microsoft's fee:** these purchases carry the Store Fee, 15% for an app (App Developer Agreement
  6(b)), and Microsoft pays you the rest monthly once **Account settings** › **Payout and tax** is
  set up (6(c)). Set it up first: until then Partner Center refuses to submit a paid add-on ("You
  need to update your tax and payout information before you can charge money"). If the profiles
  can't be made there ("not enrolled in any incentive programs"), only Microsoft's support can fix the
  account: sell through your portal's checkout meanwhile.

Either way:

- **A premium code** your portal issued still works: **I have a Premium Code**. It is also what the
  testers get (step 5).
- **No sandbox:** Microsoft has none. Try a purchase on a copy installed from the Store, with a
  Microsoft account of your own.
- **The trial** your access policy grants shows here as in the other editions
  ([Policies](https://www.vpnhood.com/vpnhood-manager/docs/policies/)); there is no ad-paid free tier, as the Windows
  edition shows no ads (step 5, Store listings).

---

## 7. The first release

1. **Certification** usually takes a few hours and at most three business days; the restricted
   capability's reason is read then, and a refusal names the policy it failed. Its report is on the
   product's page (**View report**). The draft stays: fix what the report names and **Resubmit for
   certification**; a fix outside the package needs no new build. A refused capability is reconsidered
   only on new or expanded information in its reason: the same text is refused again.
   A resubmission with a restricted capability can sit in certification well past the three days:
   VpnHood! CLIENT's did. Partner Center sends no mail about it, so check the product's page. To ask,
   open a support request: the product page's **Contact Support** goes to Microsoft's support site.
   There, choose **Windows Developer Center** › **App Management**, and in the request name the product
   and its Store ID, say when it was resubmitted, and give the earlier report's id. The free
   **Professional No Charge** plan is enough. It offers only the lowest severity and answers by email
   during business hours.
   For a refusal, write to `reportapp@microsoft.com`, the address the product's page gives for
   certification questions, and name the app's Store ID and your Seller ID (**Account settings** ›
   **Legal info**), or the first reply only asks for them. CLIENT's answer came three business days
   later and named the field the reviewers check (step 2, Support info). Its support request was
   answered after two weeks, when the app had already passed.
2. **The publish waits for you** (step 5, Submission options): once certified, **Publish now** on the
   product's page releases it.
3. **Usage data asks first.** Microsoft wants the person's opt-in, in the app, before personal
   information reaches a third party (Store Policies 10.5.2), which the analytics' data is: the Store
   heads ask on the first-run page, box unticked, in every region (`IsAnonymousTrackerOptInRequired`).

---

## 8. See the Store's update and rating dialog before a release

Optional. The app asks the Microsoft Store whether it has an update, and shows the Store's own update
and rating screens. The Store answers only an app it installed: a package you sideload, as
`_install.ps1` does, gets "the Store does not know this app" (0x803F6107) from every call, which the
app takes as no update. To watch them:

1. Release a version hidden from customers: in **Pricing and availability**, **Visibility**, make the
   product discoverable only by its direct link, and **Publish now** once it is certified.
2. Install it from the Store through that link, signed in with your Microsoft account, and run it
   once.
3. Release a second submission with a higher version. Open the app: the Store offers the second
   version, and the app shows the Store's update screen. A top rating in the app's own rating dialog
   then brings up the Store's.

---

## 9. Afterwards

Each release is a new submission with a higher version, its last part still 0 (step 4); a submission
that changes only the package keeps the rest. Once the first release is live, the pipeline does this
for you:

1. **Give the pipeline its own sign-in.** In Partner Center, **Account settings** › **User
   management** › **Microsoft Entra applications** › **Add Microsoft Entra application**: create one, or
   add an app registration of the account's tenant, with the **Manager** role. Note its tenant ID and
   client ID, and make it a client secret (in the Entra admin center, the app's **Certificates & secrets**).
2. **Hand them to your app's repository:** the secrets `MSSTORE_TENANT_ID`, `MSSTORE_CLIENT_ID` and
   `MSSTORE_CLIENT_SECRET`, and the variable `MSSTORE_PRODUCT_ID`, the app's
   Store ID (**Product identity**). The variable turns the Store's part of the pipeline on; remove it to
   turn it off. For an app that sells through the Store's add-ons, set it only once they are published
   and your portal is ready (step 6): from then on, each stable release goes to certification.
3. **Choose when a certified update goes live:** the variable `MSSTORE_PUBLISH_MODE`. `Immediate`
   publishes each one as soon as it passes certification; `Manual` keeps it waiting for your
   **Publish now**. Without the variable, each submission keeps
   the mode of the last one (step 5).

4. **Keep the listing in your app's repository** (optional): the `microsoft.*` texts of `store-i18n` —
   the short description, the description, the product features one per line and up to 7 search terms
   — beside the Android and iOS ones, and the Windows screenshots in `store/microsoft/<language>/`,
   which the screenshot tool draws. The listing workflow compiles the texts into
   `fastlane/metadata/microsoft/`, every language your other listings have.

Then each publish builds the Store package, and each stable release sends it to certification: a new
submission made from the last published one, with the new package in place of the old and, when your
repository has the compiled listing, every language's texts and screenshots in place of the old ones,
languages the listing lacks added. A prerelease only builds it. The title, the website and support
details and the notes for the testers stay as Partner Center has them: they belong to the product
(**Supplemental info**), not to one submission. While a submission is in certification, a release leaves
the Store alone; a draft left in Partner Center stops it until you finish or delete it there.
[Deployment](../cicd/deployment.md) lists what each secret does.
