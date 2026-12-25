# Publishing 3rad for Android

The Android release APK is built by GitHub Actions and published with a SHA-256 checksum on the project's Releases page:

https://github.com/zmlsaggg/3rad/releases

When uploading to another catalogue, use the same release APK and preserve the original signing certificate across updates. Do not rebuild or re-sign a published APK with a different key: Android will reject it as an update to an existing installation.

## Free self-service publishing

The following services let the developer submit an app or create a page for their own APK. Store acceptance and review are separate from the absence of an upload fee.

| Platform | Cost to submit | Notes |
| --- | --- | --- |
| [Uptodown Developers Console](https://www.uptodown.dev/) | Free | Accepts independent developers; upload the APK and complete app metadata/screenshots in the console. Provides download statistics. |
| [Samsung Galaxy Store Seller Portal](https://seller.samsungapps.com/) | No registration or annual fee | Register a Samsung account, create a Seller Portal account, apply for commercial seller status, and submit for review. Primarily useful to Galaxy users. |
| [Huawei AppGallery Connect](https://developer.huawei.com/consumer/en/appgallery/) | Developer accounts are free | Individual accounts are supported. Identity verification and application review are required. |
| [itch.io](https://itch.io/) | Free to create a page and host files | Useful as an independent project page with screenshots, description, release notes and an Android APK download. It is not a native Android app store and does not provide Play-style automatic updates. |

## Services not currently recommended as free submissions

- **Aptoide Connect:** distribution can be free when it automatically fetches an eligible free Google Play app with no in-app purchases. Manual app submissions require an active paid subscription, so it is not a reliable free self-service option.
- **F-Droid main repository:** the main repository requires a fully free/open-source app and free/open-source dependencies. 3rad currently uses Google Play services for Android OAuth, which is proprietary and excluded by F-Droid's main-repository policy. A separate FOSS build without that dependency would be needed before applying.

## Before publishing

1. Use the APK from the official GitHub release.
2. Upload the checksum file alongside the APK wherever the platform allows it.
3. Include screenshots, a short description, a support contact, the privacy-policy URL and the source-code/release link.
4. Never publish your keystore, signing passwords, OAuth client secret, or other GitHub Actions secrets.
5. Keep the release signing keystore private and backed up. Every future Android update must use the same signing key.
6. Link the policy from the app listing: https://zmlsaggg.github.io/privacy.html
