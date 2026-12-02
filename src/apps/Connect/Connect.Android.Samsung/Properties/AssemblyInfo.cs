// Firebase Analytics leaves the advertising ID alone in this build: on Play it tells which of our Google Ads campaigns
// brought an install, and none of them brings a Galaxy Store install (the privacy policy names the ID for Play alone).
// AdMob's own use of it is AdMob's, under the consent form's answer (App.cs).
[assembly: MetaData("google_analytics_adid_collection_enabled", Value = "false")]
