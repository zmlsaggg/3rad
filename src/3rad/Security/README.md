# 3rad security primitives

- **Local app-owned settings:** JSON is serialized, encrypted with AES-256-GCM, and authenticated with a 128-bit tag. The random AES-256 key is protected with Windows DPAPI for the current user.
- **Web profile:** cookies, cache, history, and other Chromium profile data remain managed by WebView2. 3rad does not claim that its AES settings store encrypts the WebView2 profile.
- **Transport:** WebView2/Chromium performs TLS negotiation and certificate validation. 3rad's HTTPS-only option upgrades top-level HTTP navigations to HTTPS. It does not silently ignore certificate errors.
- **File integrity:** BLAKE3 is available for fast streaming file hashes; SHA-256 remains available for compatibility with standard checksums and distribution.
- **Password derivation:** Argon2id helper uses a random salt and parameters stored with the hash. It is intended for a future 3rad-owned password/secret feature; it is not applied to WebView2 website passwords.

Hashes are not encryption. A hash cannot be reversed to recover the original data. DPAPI CurrentUser protects the key from other Windows accounts, but malware running as the same user can generally access data while 3rad is unlocked.
