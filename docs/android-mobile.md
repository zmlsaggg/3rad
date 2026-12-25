# 3rad on Android

## Mobile browser controls

The Android build uses the Android System WebView. The mobile toolbar provides navigation, address entry, tab switching, page history, downloads, the application directory, browser data transfer, Google Drive sync, and settings. The UI is built with native MAUI controls and custom dark rounded surfaces.

## Downloads

WebView download events are handed to Android DownloadManager. On current Android versions (Android 10 and later), files are saved in the public Downloads directory. The 3rad downloads page displays downloads started by 3rad, their status, and file size. Clearing the in-app list clears only 3rad's tracking list; it does not delete downloaded files.

## Import and export

Android isolates the private data directories of installed applications. 3rad cannot directly read another browser's private Chrome, Edge, or Firefox database.

Use the mobile **Data Transfer** page instead:

- Bookmarks: import or export standard Netscape/HTML bookmarks files.
- Passwords: import browser password-manager CSV exports containing URL, username, and password columns. The import screen warns that CSV files contain plaintext passwords. Delete the export file after successful import.

Imported passwords are stored in the local encrypted 3rad password vault. Bookmarks are stored in an AES-GCM encrypted file, with the key held by Android Keystore-backed MAUI SecureStorage.

## Password autofill

The mobile WebView detects visible password fields and shows a key icon in the address row when 3rad has a saved credential for the current host. Tapping the icon opens the matching saved credentials. A website never receives a saved password unless the user chooses the autofill action.

## Bookmarks

The star button in the address row adds/removes the current page. The bookmarks manager supports opening, renaming, deleting, and adding the current page. Bookmark additions, updates, and deletion markers are included in the encrypted cloud sync package.

## Sync

On Android, the sync control uses Google Play services to request the Google Drive `drive.appdata` scope. The sync package is encrypted on-device with AES-256-GCM using a key derived from the user's sync master password. It can contain history, saved credentials, bookmarks, and cookies exposed by the WebView API. Android cookie metadata is limited, so cookie transfer is best-effort.

Browser settings and downloaded files are not included in the cloud package. See [the privacy policy](https://zmlsaggg.github.io/privacy.html).

## Features not exposed on Android

The following desktop-only features are not presented as working mobile functions:

- Chrome/Edge extension installation and CRX management;
- Tor routing and onion services;
- Incognito/private tabs with a separate cookie profile.

Android System WebView shares cookie/site-data storage across WebView instances in this app. A true isolated private profile needs a separate WebView data directory and lifecycle; clearing the shared cookie store on exit would also sign out normal tabs, so the mobile UI does not pretend that this is a safe incognito mode.
