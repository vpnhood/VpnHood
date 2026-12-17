# Connection Options: Where the App Shows Premium

A location can offer a person several ways to connect: free, free for a rewarded ad, a premium trial, premium for a
rewarded ad, or premium bought or with a code. What each one is, and the settings that offer it, are explained once,
for the people who set them: [Policies](https://www.vpnhood.com/vpnhood-manager/docs/policies/) in VpnHood MANAGER's
docs. A UI of your own offers them as [Offer the location's options](use-the-app-logic.md#offer-the-locations-options)
shows.

This page keeps the rule for VpnHood's own screens: where an app shows premium.

## Where the app shows premium

An app either **sells premium**, with a premium plan of its own, as VpnHood! CONNECT does, or **sells none**, as
VpnHood! CLIENT does, where people add access keys they got from anyone.

- **An app that sells premium** marks it wherever it applies: the crown on a premium session's countdown (a free
  session's countdown has none, whether an ad gave its time or not), the gold connection circle, "You are premium",
  "Go premium", and the crown on premium settings and premium locations. Premium there is the app's own plan.
- **An app that sells none shows no premium mark**, with one exception below. Its keys come from different companies
  and people, and the app must not make them compete: any key's owner can mark the key premium, even all of it, and a
  premium mark on the home screen would tell the person it is a better connection when it may be a poor server.
- **The exception: a key's own location list.** When a key has both free and premium locations, the list shows them
  apart, with the crown on the premium ones. There the mark compares one owner's locations with each other, which is
  meaningful. It also warns ahead: a free public key's premium location needs a rewarded ad to connect, which such an
  app does not show, so the connect would fail.
